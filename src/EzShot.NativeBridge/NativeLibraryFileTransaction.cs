using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

public enum NativeLibraryRecovery : uint { RestoreDeletion, FinalizeDeletion, CleanupImport, ForgetImport }

public sealed partial class NativeLibraryFileTransaction : IDisposable
{
    private readonly TransactionHandle _handle;
    private readonly string _directory;
    private bool _disposed;

    [StructLayout(LayoutKind.Sequential)]
    private struct Paths { internal NativeTimelineRange Directory, Video, Audio; }

    // Rust가 준비한 파일 트랜잭션의 소유권만 전달받습니다.
    private NativeLibraryFileTransaction(nint handle, string directory) { _handle = new(handle); _directory = directory; }

    // 저장소의 정책 오류와 Windows 파일 오류를 기존 예외 종류로 전달합니다.
    private static void Check(int status, uint error, string path, CancellationToken token = default)
    {
        switch (status)
        {
            case 230: throw new IOException("원본 보관소에는 파일 시스템 연결 경로를 사용할 수 없습니다.");
            case 231: throw new InvalidDataException("보관소 외부 파일은 관리 원본으로 사용할 수 없습니다.");
            case 232: throw new IOException("동일한 원본의 보관 폴더가 이미 존재합니다.");
            case 233: throw new IOException("이전 삭제 작업을 복구하려면 영상 보관소를 다시 여세요.");
            case 234: throw new IOException("복구 대기 중인 영상 파일이 있습니다.");
            case 235: throw new InvalidDataException("영상 원본 복사 검증에 실패했습니다.");
            case 236: throw new IOException("가져오는 동안 원본 파일의 크기가 변경되었습니다.");
            default: NativeStorageError.Check(status, error, path, token); break;
        }
    }

    // 호출자와 같은 Windows 경로 정규화 뒤에만 Rust에 전달합니다.
    private static (string Directory, string Video, string Audio) Normalize(string video, string? audio)
    {
        var full = Path.GetFullPath(video);
        return (Path.GetDirectoryName(full)!, full, audio is null ? string.Empty : Path.GetFullPath(audio));
    }

    // 동기 네이티브 작업의 수명 동안만 취소 토큰을 빌려 줍니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) => ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    // 영상과 오디오 복사·두 단계 저널 기록을 UI 스레드 밖에서 수행합니다.
    public static Task<NativeLibraryFileTransaction> PrepareImportAsync(string video, string? audio, string videoSource, string? audioSource,
        long videoLength, long? audioLength, byte[] pending, byte[] ready, CancellationToken token = default) =>
        Task.Run(() => PrepareImport(video, audio, videoSource, audioSource, videoLength, audioLength, pending, ready, token), token);

    // 빌린 문자열·저널 버퍼는 네이티브 준비가 끝날 때까지 고정합니다.
    private static unsafe NativeLibraryFileTransaction PrepareImport(string video, string? audio, string videoSource, string? audioSource,
        long videoLength, long? audioLength, byte[] pending, byte[] ready, CancellationToken token)
    {
        NativeBackend.EnsureCompatible();
        var paths = Normalize(video, audio);
        videoSource = Path.GetFullPath(videoSource);
        audioSource = audioSource is null ? string.Empty : Path.GetFullPath(audioSource);
        var cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (char* d = paths.Directory, v = paths.Video, a = paths.Audio, sv = videoSource, sa = audioSource)
            fixed (byte* p = pending, r = ready)
            {
                var input = new Paths { Directory = new(d, paths.Directory.Length), Video = new(v, paths.Video.Length), Audio = new(a, paths.Audio.Length) };
                Check(ImportNative(input, new(sv, videoSource.Length), new(sa, audioSource.Length), videoLength, audioLength ?? -1,
                    new(p, pending.Length), new(r, ready.Length), &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation), out var handle, out var error), error, paths.Directory, token);
                return new(handle, paths.Directory);
            }
        }
        finally { cancellation.Free(); }
    }

    // 저널 기록과 삭제 대기 이름 이동을 작업 스레드에서 준비합니다.
    public static Task<NativeLibraryFileTransaction> PrepareDeleteAsync(string video, string? audio, byte[] journal, CancellationToken token = default) =>
        Task.Run(() => PrepareDelete(video, audio, journal, token), token);

    // 삭제할 관리 경로와 저널 바이트만 네이티브 트랜잭션에 전달합니다.
    private static unsafe NativeLibraryFileTransaction PrepareDelete(string video, string? audio, byte[] journal, CancellationToken token)
    {
        NativeBackend.EnsureCompatible();
        var paths = Normalize(video, audio);
        var cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (char* d = paths.Directory, v = paths.Video, a = paths.Audio)
            fixed (byte* j = journal)
            {
                var input = new Paths { Directory = new(d, paths.Directory.Length), Video = new(v, paths.Video.Length), Audio = new(a, paths.Audio.Length) };
                Check(DeleteNative(input, new(j, journal.Length), &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation), out var handle, out var error), error, paths.Directory, token);
                return new(handle, paths.Directory);
            }
        }
        finally { cancellation.Free(); }
    }

    // 이미 확정된 목록에 맞춰 남은 파일을 정리하며 늦은 취소는 전달하지 않습니다.
    public Task CommitAsync() => Task.Run(Commit);

    // 파일 트랜잭션을 확정한 뒤 실패 복원이 일어나지 않게 합니다.
    private void Commit()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Check(FinishNative(_handle, 1, out var error), error, _directory);
    }

    // 미확정 작업을 복원하고 마지막 네이티브 소유권을 해제합니다.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Check(FinishNative(_handle, 0, out var error), error, _directory); }
        finally { _handle.Dispose(); }
    }

    // 복구 정책이 결정한 관리 파일 작업을 동일한 Rust 실행부에 전달합니다.
    public static unsafe void Recover(string video, string? audio, NativeLibraryRecovery mode)
    {
        NativeBackend.EnsureCompatible();
        var paths = Normalize(video, audio);
        fixed (char* d = paths.Directory, v = paths.Video, a = paths.Audio)
        {
            var input = new Paths { Directory = new(d, paths.Directory.Length), Video = new(v, paths.Video.Length), Audio = new(a, paths.Audio.Length) };
            Check(RecoverNative(input, (uint)mode, out var error), error, paths.Directory);
        }
    }

    // 완료된 복사본의 크기를 Rust에서 검사합니다.
    public static unsafe bool HasExpectedFiles(string video, string? audio, long videoLength, long? audioLength)
    {
        NativeBackend.EnsureCompatible();
        var paths = Normalize(video, audio);
        fixed (char* d = paths.Directory, v = paths.Video, a = paths.Audio)
        {
            var input = new Paths { Directory = new(d, paths.Directory.Length), Video = new(v, paths.Video.Length), Audio = new(a, paths.Audio.Length) };
            Check(ExpectedNative(input, videoLength, audioLength ?? -1, out var valid, out var error), error, paths.Directory);
            return valid != 0;
        }
    }

    // 파일과 부모 폴더의 연결 지점 검사도 네이티브 규칙을 공유합니다.
    public static unsafe void EnsureNoReparsePoints(string path)
    {
        NativeBackend.EnsureCompatible();
        path = Path.GetFullPath(path);
        fixed (char* p = path) Check(NoReparseNative(new(p, path.Length), out var error), error, path);
    }

    private sealed class TransactionHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        // 성공한 네이티브 트랜잭션만 소유합니다.
        internal TransactionHandle(nint value) : base(true) => SetHandle(value);
        // 마지막 소유자 해제는 미확정 복원과 경로 메모리 정리까지 수행합니다.
        protected override bool ReleaseHandle() => DestroyNative(handle) == 0;
    }

    // 가져오기 파일 트랜잭션을 생성합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_import_begin")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe partial int ImportNative(Paths paths, NativeTimelineRange video, NativeTimelineRange audio,
        long videoLength, long audioLength, NativeTimelineRange pending, NativeTimelineRange ready,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out nint handle, out uint error);
    // 삭제 파일 트랜잭션을 생성합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_delete_begin")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe partial int DeleteNative(Paths paths, NativeTimelineRange journal,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out nint handle, out uint error);
    // 파일 트랜잭션을 확정하거나 복원합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_transaction_finish")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int FinishNative(TransactionHandle handle, uint commit, out uint error);
    // 파일 트랜잭션 메모리를 해제합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_transaction_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint handle);
    // 중단된 파일 작업을 복구합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_recover")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int RecoverNative(Paths paths, uint mode, out uint error);
    // 복사본 길이를 확인합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_expected")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ExpectedNative(Paths paths, long video, long audio, out uint valid, out uint error);
    // 저장소 연결 지점을 검사합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_no_reparse")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int NoReparseNative(NativeTimelineRange path, out uint error);
}
