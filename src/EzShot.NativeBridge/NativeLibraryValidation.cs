using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

public static unsafe partial class NativeLibraryValidation
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Fingerprint { public long Length, Modified; }

    // 원본의 확장자와 파일 정보는 Rust에서 검사하고 시간 표현만 공개 DTO로 변환합니다.
    public static (long Length, DateTime Modified) ReadImportFingerprint(string path)
    {
        RunFingerprint(path, 3, null, null, "");
        var fingerprint = RunFingerprint(Path.GetFullPath(path), 0, null, null, "");
        return (fingerprint.Length, new DateTime(fingerprint.Modified, DateTimeKind.Utc));
    }

    // 분석 이후 파일이 바뀌거나 없어졌으면 기존 호출별 안내 문구로 중단합니다.
    public static void EnsureUnchanged(string path, long? length, DateTime? modified, string message) =>
        RunFingerprint(path, 1, length, modified, message);

    // 고정 파일 정보 구조체를 전달하고 기존 누락·변경 예외 종류를 유지합니다.
    private static Fingerprint RunFingerprint(string path, uint mode, long? length, DateTime? modified, string message)
    {
        NativeBackend.EnsureCompatible();
        var expected = new Fingerprint { Length = length ?? 0, Modified = modified?.Ticks ?? 0 };
        fixed (char* text = path)
        {
            var status = FingerprintNative(new(text, path?.Length ?? 0), mode, in expected,
                (length.HasValue ? 1u : 0u) | (modified.HasValue ? 2u : 0u), out var result);
            if (status == 279) throw new FileNotFoundException("원본 파일을 찾을 수 없습니다.");
            if (status == 280) throw new IOException(message);
            if (status == 282) throw new InvalidOperationException("MP4 영상만 가져올 수 있습니다.");
            Check(status);
            return result;
        }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Descriptor
    {
        public Guid Id;
        public long Duration, Offset;
        public int Width, Height, Numerator, Denominator, Ownership, AudioKind;
        public uint Flags;
    }

    // Rust 검증 오류를 기존 공개 예외와 안내 문구로 변환합니다.
    private static void Check(int status, uint error = 0, string path = "", string sizeMessage = "")
    {
        switch (status)
        {
            case 270: throw new ArgumentException("영상 원본 정보가 올바르지 않습니다.");
            case 271: throw new ArgumentException("영구 삭제 기록은 목록에서 제외한 캡처 원본에만 사용할 수 있습니다.");
            case 272: throw new ArgumentException("별도 오디오 파일 경로가 올바르지 않습니다.");
            case 273: throw new ArgumentException("별도 오디오가 없는 영상에는 오디오 경로와 보정값을 지정할 수 없습니다.");
            case 274: throw new InvalidDataException("저장 폴더 소유 정보의 필수 값이 없습니다.");
            case 275: throw new InvalidDataException("저장 위치 설정의 필수 값이 없습니다.");
            case 276: throw new InvalidDataException(sizeMessage);
            case 277: throw new FileNotFoundException("영상 또는 오디오 원본이 없거나 비어 있습니다.");
            case 278: throw new InvalidDataException("영상 복구 기록의 소유 정보가 올바르지 않습니다.");
            default: NativeStorageError.Check(status, error, path, default); break;
        }
    }

    // 경로 정규화는 플랫폼 변환으로 유지하고 모든 원본 불변식은 Rust에서 검사합니다.
    public static void ValidateAsset(Guid id, long duration, int width, int height, int numerator, int denominator,
        string? name, string? video, int ownership, int audioKind, string? audio, long offset, bool removed, bool deleted)
    {
        NativeBackend.EnsureCompatible();
        var item = new Descriptor { Id = id, Duration = duration, Offset = offset, Width = width, Height = height,
            Numerator = numerator, Denominator = denominator, Ownership = ownership, AudioKind = audioKind,
            Flags = (removed ? 1u : 0u) | (deleted ? 2u : 0u) | (audio is null ? 0u : 4u) };
        fixed (char* v = video, a = audio, n = name)
        {
            var status = ValidateNative(in item, new(v, video?.Length ?? 0), new(a, audio?.Length ?? 0), new(n, name?.Length ?? 0));
            Check(status);
        }
        if (audioKind == 2)
        {
            var fullVideo = Path.GetFullPath(video!);
            var fullAudio = Path.GetFullPath(audio!);
            fixed (char* v = fullVideo, a = fullAudio, n = name)
                Check(ValidateNative(in item, new(v, fullVideo.Length), new(a, fullAudio.Length), new(n, name?.Length ?? 0)));
        }
    }

    // 메타데이터 명령에는 호출 중에만 유효한 문자열과 값만 전달합니다.
    private static long Run(uint mode, string? first, string? second = null, Guid id = default, uint flags = 0,
        long limit = -1, string sizeMessage = "", Guid expected = default)
    {
        NativeBackend.EnsureCompatible();
        fixed (char* a = first, b = second)
        {
            Check(MetadataNative(mode, id, expected, flags, new(a, first?.Length ?? 0), new(b, second?.Length ?? 0), limit,
                out var result, out var error), error, first ?? "", sizeMessage);
            return result;
        }
    }
    // 소유 표시의 필수 필드를 검사합니다.
    public static void ValidateOwner(Guid id, string? root) => Run(0, root, id: id);
    // 저장 설정과 각 등록 경로의 필수 필드를 검사합니다.
    public static void ValidateConfiguration(Guid id, string? current, string[]? roots)
    {
        Run(1, current, id: id, flags: roots is null ? 0u : 1u);
        foreach (var root in roots!) Run(6, root);
    }
    // 파일 길이 조회와 메타데이터 크기 제한을 Rust에서 검사합니다.
    public static long Length(string path, long limit = -1, string message = "") => Run(2, path, limit: limit, sizeMessage: message);
    // 영상과 선택 오디오의 존재를 Rust에서 판정합니다.
    public static bool IsAvailable(string? video, string? audio, bool sidecar, bool deleted) =>
        Run(3, video, audio, flags: (sidecar ? 1u : 0u) | (deleted ? 2u : 0u)) != 0;
    // 등록 가능한 비어 있지 않은 원본인지 Rust에서 검사합니다.
    public static void EnsureAvailable(string? video, string? audio, bool sidecar, bool deleted) =>
        Run(4, video, audio, flags: (sidecar ? 1u : 0u) | (deleted ? 2u : 0u) | (audio is null ? 0u : 4u));
    // 복구 저널과 원본의 폴더 및 식별자 일치 여부를 검사합니다.
    public static void ValidateJournal(string? video, string path, Guid actual, Guid expected, int ownership)
    {
        Run(5, video, path, id: actual, expected: expected, flags: unchecked((uint)ownership));
        Run(7, Path.GetFullPath(video!), path);
    }

    // 원본 검증의 고정 구조체를 빌려 전달합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_asset_validate")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ValidateNative(in Descriptor input, NativeTimelineRange video, NativeTimelineRange audio, NativeTimelineRange name);
    // 메타데이터 검사와 파일 길이 결과를 전달합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_metadata")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int MetadataNative(uint mode, Guid id, Guid expected, uint flags, NativeTimelineRange first, NativeTimelineRange second,
        long limit, out long output, out uint error);

    // 같은 메타데이터 스냅샷의 길이와 수정 시각을 반환합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_library_fingerprint")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int FingerprintNative(NativeTimelineRange path, uint mode, in Fingerprint expected, uint flags, out Fingerprint result);
}
