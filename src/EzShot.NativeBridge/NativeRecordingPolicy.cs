using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public struct NativeRecordingProfile
{
    public int Bitrate, KeyFrames, Encoder, RateControl, MaxBitrate, Quality;
}

[StructLayout(LayoutKind.Sequential)]
public struct NativeRecordingSaveRequest
{
    public uint Kind;
    public int Width, Height, Scale, Fps, SourceFps, Bitrate, Palette;
}

[StructLayout(LayoutKind.Sequential)]
public struct NativeRecordingSaveQuality
{
    public int Width, Height, Fps, Bitrate, AudioBitrate, PaletteQuality, Palette;
}

[StructLayout(LayoutKind.Sequential)]
public struct NativeRecordingByteRange
{
    public long Minimum, Maximum;
}

[StructLayout(LayoutKind.Sequential)]
public struct NativeRecordingTrimRange
{
    public long Start, End, Total;
}

public static unsafe partial class NativeRecordingPolicy
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CandidateResult
    {
        public int Count;
        public fixed int Values[4];
    }

    // 녹화 공개 API의 예외 종류·인수 이름·안내 문구를 유지합니다.
    private static void Check(int status)
    {
        switch (status)
        {
            case 201: throw new ArgumentOutOfRangeException("encoder");
            case 202: throw new ArgumentOutOfRangeException("sourceRect", "녹화 영역 크기는 0보다 커야 합니다.");
            case 203: throw new ArgumentOutOfRangeException("frameRate", "FPS는 0보다 커야 합니다.");
            case 204: throw new InvalidOperationException("사용 가능한 H.264 인코더를 찾을 수 없습니다.");
            case 205: throw new ArgumentOutOfRangeException("scale", "지원하지 않는 해상도 배율입니다.");
            case 206: throw new ArgumentOutOfRangeException("paletteColorCount", "GIF 팔레트 색 수는 2 이상 256 이하이어야 합니다.");
            case 207: throw new ArgumentOutOfRangeException("requestedFps", "저장 FPS는 0보다 커야 합니다.");
            case 208: throw new ArgumentOutOfRangeException("sourceFrameRate", "원본 FPS는 0보다 커야 합니다.");
            case 209: throw new ArgumentOutOfRangeException("videoBitrateBitsPerSecond", "비트레이트는 0보다 커야 합니다.");
            case 210: throw new ArgumentOutOfRangeException("width", "출력 너비는 0보다 커야 합니다.");
            case 211: throw new ArgumentOutOfRangeException("height", "출력 높이는 0보다 커야 합니다.");
            case 212: throw new ArgumentOutOfRangeException("fps", "저장 FPS는 0보다 커야 합니다.");
            case 213: throw new ArgumentOutOfRangeException("playbackSpeed", "배속은 0보다 큰 유한한 수여야 합니다.");
            case 214: throw new ArgumentOutOfRangeException("sourceDuration", "원본 길이는 0보다 커야 합니다.");
            case 215: throw new ArgumentOutOfRangeException("outputFrameRate", "출력 프레임률은 0보다 커야 합니다.");
            case 216: throw new ArgumentOutOfRangeException("playbackSpeed", "배속 적용 길이는 표현 가능한 시간 범위 안이며 최소 100ms 및 출력 한 프레임 이상이어야 합니다.");
            case 217: throw new ArgumentOutOfRangeException("totalDuration", "전체 녹화 시간은 0보다 커야 합니다.");
            case 218: throw new ArgumentOutOfRangeException("totalDuration", "전체 녹화 시간은 최소 100ms 이상이어야 합니다.");
            case 219: throw new OverflowException("TimeSpan overflowed because the duration is too long.");
            default: NativeBackend.Check(status); break;
        }
    }

    // 제외 후보 배열을 호출 동안 고정하고 Rust에서 정렬한 결과만 반환합니다.
    public static int[] Candidates(int? preferred, ReadOnlySpan<int> excluded)
    {
        NativeBackend.EnsureCompatible();
        fixed (int* data = excluded)
        {
            Check(CandidatesNative(preferred ?? -1, new(data, excluded.Length), out var output));
            return new ReadOnlySpan<int>(output.Values, output.Count).ToArray();
        }
    }

    // 녹화 프로필의 계산 결과를 받으며 선택된 인코더를 함께 전달합니다.
    public static NativeRecordingProfile Profile(int width, int height, int fps, int profile, int encoder, uint supported = 0, bool choose = false)
    {
        NativeBackend.EnsureCompatible();
        Check(ProfileNative(width, height, fps, profile, encoder, supported, choose ? 1u : 0u, out var output));
        return output;
    }

    // 저장 형식별 품질 DTO를 위한 숫자 결과를 받습니다.
    public static NativeRecordingSaveQuality SaveQuality(NativeRecordingSaveRequest request)
    {
        NativeBackend.EnsureCompatible();
        Check(SaveQualityNative(request, out var output));
        return output;
    }

    // 개별 저장 설정 API의 인수를 공통 Rust 정책에 전달합니다.
    public static double Scalar(uint kind, int a, int b = 0, int c = 0)
    {
        NativeBackend.EnsureCompatible();
        Check(ScalarNative(kind, a, b, c, out var output));
        return output;
    }

    // MP4 예상 파일 크기를 Rust 소수 연산 결과로 받습니다.
    public static long EstimateMp4(int video, int audio, bool includeAudio, long duration)
    {
        NativeBackend.EnsureCompatible();
        Check(EstimateMp4Native(video, audio, includeAudio ? 1u : 0u, duration, out var output));
        return output;
    }

    // GIF 팔레트 품질별 예상 크기 범위를 받습니다.
    public static NativeRecordingByteRange EstimateGif(int width, int height, int fps, int quality, int palette, long duration)
    {
        NativeBackend.EnsureCompatible();
        Check(EstimateGifNative(width, height, fps, quality, palette, duration, out var output));
        return output;
    }

    // UI 배속 입력의 유효성 검사를 Rust에 전달합니다.
    public static void ValidateSpeed(double speed)
    {
        NativeBackend.EnsureCompatible();
        Check(ValidateSpeedNative(speed));
    }

    // 배속 후 출력 시간을 100ns 정수 단위로 받습니다.
    public static long OutputDuration(long duration, double speed, int fps)
    {
        NativeBackend.EnsureCompatible();
        Check(OutputDurationNative(duration, speed, fps, out var output));
        return output;
    }

    // 잘라내기 구간의 보정된 시작·끝·전체 시간을 받습니다.
    public static NativeRecordingTrimRange Trim(long start, long end, long total)
    {
        NativeBackend.EnsureCompatible();
        Check(TrimNative(start, end, total, out var output));
        return output;
    }

    // 후보 순서를 C ABI로 조회합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_recording_candidates")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CandidatesNative(int preferred, NativeTimelineRange excluded, out CandidateResult output);
    // 녹화 프로필을 C ABI로 계산합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_recording_profile")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ProfileNative(int width, int height, int fps, int profile, int encoder, uint supported, uint choose, out NativeRecordingProfile output);
    // 저장 품질을 C ABI로 계산합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_recording_save_quality")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int SaveQualityNative(NativeRecordingSaveRequest input, out NativeRecordingSaveQuality output);
    // 개별 품질 값을 C ABI로 계산합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_recording_scalar")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ScalarNative(uint kind, int a, int b, int c, out double output);
    // MP4 예상 크기를 C ABI로 계산합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_recording_estimate_mp4")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int EstimateMp4Native(int video, int audio, uint includeAudio, long duration, out long output);
    // GIF 예상 범위를 C ABI로 계산합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_recording_estimate_gif")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int EstimateGifNative(int width, int height, int fps, int quality, int palette, long duration, out NativeRecordingByteRange output);
    // 배속의 유한수 조건을 C ABI로 검사합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_recording_validate_speed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ValidateSpeedNative(double speed);
    // 출력 길이를 C ABI로 계산합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_recording_output_duration")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int OutputDurationNative(long duration, double speed, int fps, out long output);
    // 구간 범위를 C ABI로 보정합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_recording_trim")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int TrimNative(long start, long end, long total, out NativeRecordingTrimRange output);
}
