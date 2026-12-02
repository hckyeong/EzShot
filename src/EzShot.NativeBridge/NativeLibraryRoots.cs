using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

public sealed unsafe partial class NativeLibraryRoots : SafeHandleZeroOrMinusOneIsInvalid
{
    // 루트 검증의 기존 예외 종류와 사용자 안내를 보존합니다.
    private static void Check(int status, uint error = 0, string path = "")
    {
        switch (status)
        {
            case 230: throw new IOException("원본 보관소에는 파일 시스템 연결 경로를 사용할 수 없습니다.");
            case 251: throw new InvalidDataException("영상 저장 폴더 경로가 올바르지 않습니다.");
            case 252: throw new InvalidDataException("사용자 폴더 전체를 앱 소유 저장소로 지정할 수 없습니다.");
            case 253: throw new DirectoryNotFoundException("영상 저장 디스크 또는 폴더에 접근할 수 없습니다. 원본은 보존됩니다.");
            case 254: throw new InvalidDataException("등록되지 않은 저장 폴더의 파일은 관리 원본으로 사용할 수 없습니다.");
            case 255: throw new InvalidDataException("보관소 외부 파일은 관리 원본으로 사용할 수 없습니다.");
            case 256: throw new InvalidDataException("영상 저장 폴더의 앱 소유 정보가 일치하지 않습니다.");
            case 257: throw new InvalidDataException("현재 저장 위치가 등록된 관리 폴더에 없습니다.");
            case 258: throw new IOException("선택한 앱 전용 하위폴더에 소유를 확인할 수 없는 파일이 있습니다.");
            case 259: throw new InvalidDataException("저장 폴더 등록 기록의 카탈로그가 일치하지 않습니다.");
            default: NativeStorageError.Check(status, error, path, default); break;
        }
    }

    // 경로 정규화만 플랫폼에 맡기고 관리 루트 상태는 Rust에 생성합니다.
    public NativeLibraryRoots(string defaultRoot) : base(true)
    {
        NativeBackend.EnsureCompatible();
        var path = Normalize(defaultRoot);
        fixed (char* text = path)
        {
            Check(CreateNative(new(text, path.Length), out var handle));
            SetHandle(handle);
        }
    }

    // 기존 .NET의 전체 경로·끝 구분자 처리 규칙을 호출 경계에서 유지합니다.
    private static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) Check(251);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private sealed class TextHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        // 결과 길이 변환 전에 네이티브 메모리의 소유권을 받습니다.
        internal TextHandle(nint value) : base(true) => SetHandle(value);
        // 변환 실패와 정상 반환 모두에서 결과 메모리를 해제합니다.
        protected override bool ReleaseHandle() => TextDestroyNative(handle) == 0;
    }

    // 작은 제어 명령과 빌린 경로만 전달하고 독립 결과를 관리 문자열로 변환합니다.
    private (string[] Paths, bool Value) Run(uint mode, string first = "", string second = "", Guid id = default, bool flag = false, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var cancellation = token.CanBeCanceled ? GCHandle.Alloc(token) : default;
        try
        {
            fixed (char* a = first, b = second)
            {
                var status = CommandNative(this, mode, id, flag ? 1u : 0u, new(a, first.Length), new(b, second.Length),
                    cancellation.IsAllocated ? &IsCancelled : null, cancellation.IsAllocated ? (nuint)GCHandle.ToIntPtr(cancellation) : 0,
                    out var result, out var length, out var value, out var error);
                if (status == 1) token.ThrowIfCancellationRequested();
                Check(status, error, first);
                if (result == 0) return ([], value != 0);
                using var owner = new TextHandle(result);
                var text = new char[checked((int)length)];
                fixed (char* target = text) Check(TextCopyNative(owner, target, length));
                return (new string(text).Split('\0', StringSplitOptions.RemoveEmptyEntries), value != 0);
            }
        }
        finally { if (cancellation.IsAllocated) cancellation.Free(); }
    }

    // 열거 중 취소 상태만 조회하며 관리 예외를 네이티브 경계 밖으로 보내지 않습니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) => ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    // 읽은 카탈로그 식별자로 루트 상태를 새로 시작합니다.
    public void Reset(Guid libraryId) => Run(0, id: libraryId);
    // 검증한 관리 루트를 중복 없이 등록합니다.
    public void Register(string root) => Run(1, Normalize(root));
    // 카탈로그 전용 하위 영역인지 Rust에서 확인합니다.
    public void ValidateRegistered(string root) => Run(2, Normalize(root));
    // 저장된 원래 경로를 그대로 비교하여 현재 위치 설정의 계약을 보존합니다.
    public bool Contains(string root) => Run(3, root).Value;
    // 이미 등록된 루트를 재사용하거나 카탈로그 전용 경로를 계산합니다.
    public string ResolveTarget(string selected) => Run(4, Normalize(selected)).Paths[0];
    // 연결 지점·존재를 검사하고 별도 소유 표시가 필요한 루트인지 반환합니다.
    public bool RequiresOwner(string root, bool requireExists) => Run(5, Normalize(root), flag: requireExists).Value;
    // 원본 식별자와 등록 루트의 직접 자식 파일만 허용합니다.
    public void ValidateAsset(Guid id, string video, string? audio) =>
        Run(6, Path.GetFullPath(video), audio is null ? "" : Path.GetFullPath(audio), id);
    // 소유 표시에 기록된 원래 경로와 카탈로그 식별자를 비교합니다.
    public void ValidateOwner(Guid libraryId, string actualRoot, string expectedRoot) => Run(7, actualRoot, expectedRoot, libraryId);
    // 등록 순서의 독립 루트 목록을 반환합니다.
    public string[] GetPaths() => Run(8).Paths;
    // 설정 저장 전에는 등록 상태를 바꾸지 않고 추가 예정 루트 목록만 준비합니다.
    public string[] WithRoot(string root) => Run(9, Normalize(root)).Paths;
    // 현재 설정 경로의 유효성과 등록 여부를 함께 검사합니다.
    public void ValidateCurrent(string root) => Run(10, root, Normalize(root));
    // Rust 파일 시스템에서 필요한 저장 폴더를 생성합니다.
    public void CreateDirectory(string path) => Run(11, path);
    // 기존 File.Exists와 같은 파일 존재 판정을 Rust에서 수행합니다.
    public bool FileExists(string? path) => path is not null && Run(12, path).Value;
    // 저장 폴더의 실제 존재를 Rust에서 확인합니다.
    public bool DirectoryExists(string path) => Run(13, path).Value;
    // 검증한 백업을 기존 덮어쓰기 순서로 복원합니다.
    public void RestoreBackup(string source, string target) => Run(14, source, target);
    // 관리 루트의 직접 자식 폴더를 Rust에서 열거합니다.
    public string[] GetDirectories(string path, CancellationToken token = default) => Run(15, path, token: token).Paths;
    // 누적 등록 기록의 JSON 파일을 Rust에서 열거합니다.
    public string[] GetRegistryFiles(string path, CancellationToken token = default) => Run(16, path, token: token).Paths;
    // 신규 저장 위치에 소유 불명의 파일이 있는지 검사합니다.
    public void ValidateTarget(string path) => Run(17, path);
    // 누적 등록 기록의 카탈로그 식별자를 현재 상태와 비교합니다.
    public void ValidateRegistryOwner(Guid id, string root) => Run(18, root, id: id);
    // 마지막 소유자가 루트 상태를 반환합니다.
    protected override bool ReleaseHandle() => DestroyNative(handle) == 0;

    // 루트 상태를 생성합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_roots_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(NativeTimelineRange root, out nint handle);
    // 경로 명령과 결과 소유권을 전달합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_roots_command")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CommandNative(NativeLibraryRoots handle, uint mode, Guid id, uint flags,
        NativeTimelineRange first, NativeTimelineRange second, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context,
        out nint result, out nuint length, out uint value, out uint error);
    // 네이티브 결과를 복사합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_roots_text_copy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int TextCopyNative(TextHandle handle, char* output, nuint length);
    // 경로 결과를 해제합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_roots_text_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int TextDestroyNative(nint handle);
    // 루트 상태를 해제합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_roots_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint handle);
}
