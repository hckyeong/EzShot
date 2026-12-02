using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Recording;

// 기존 공개 형식은 유지하고 실제 원본 조회는 Rust 컨테이너 읽기로 처리합니다.
public sealed class FfmpegMediaMetadataProbe
{
    private readonly Func<string, CancellationToken, Task<NativeMediaInfo>> _read;

    // 외부 실행 파일 없이 파일 전체 길이와 첫 영상 스트림을 조회합니다.
    public FfmpegMediaMetadataProbe() : this(NativeVideoReader.ReadMetadataAsync) { }

    // 기존 호출자의 생성자 계약을 보존하되 FFmpeg 경로를 실행하지 않습니다.
    public FfmpegMediaMetadataProbe(string ffmpegPath) : this()
    { ArgumentException.ThrowIfNullOrWhiteSpace(ffmpegPath); }

    // 원본 조회와 표시 메타데이터 변환을 독립적으로 검증합니다.
    internal FfmpegMediaMetadataProbe(Func<string, CancellationToken, Task<NativeMediaInfo>> read)
    { _read = read ?? throw new ArgumentNullException(nameof(read)); }

    // 가져오기에서 허용한 MP4 원본의 존재와 취소 상태를 확인합니다.
    public Task<FfmpegMediaMetadata> ReadAsync(string inputPath, CancellationToken cancellationToken) =>
        ReadAsync(inputPath, ".mp4", cancellationToken);

    // 보관소 등록 전에 녹화 MKV의 실제 길이와 스트림 정보를 확인합니다.
    public Task<FfmpegMediaMetadata> ReadRecordingAsync(string inputPath, CancellationToken cancellationToken) =>
        ReadAsync(inputPath, ".mkv", cancellationToken);

    // 픽셀 비율·회전·정수 FPS 표시와 파일 전체 길이를 기존 반환 계약에 맞춥니다.
    private async Task<FfmpegMediaMetadata> ReadAsync(string inputPath, string extension, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        if (!string.Equals(Path.GetExtension(inputPath), extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(extension == ".mp4" ? "MP4 파일만 편집할 수 있습니다." : "녹화 MKV 파일이 필요합니다.", nameof(inputPath));
        if (!File.Exists(inputPath)) throw new FileNotFoundException("영상 파일을 찾을 수 없습니다.", inputPath);
        token.ThrowIfCancellationRequested();
        var info = await _read(inputPath, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (info.Width == 0 || info.Height == 0 || info.DurationTicks < 0 ||
            info.FrameRateNumerator == 0 || info.FrameRateDenominator == 0)
            throw new InvalidDataException("영상 메타데이터가 올바르지 않습니다.");
        double displayWidth = info.Width, displayHeight = info.Height;
        if (info.PixelAspectNumerator > 0 && info.PixelAspectDenominator > 0)
            displayWidth *= (double)info.PixelAspectNumerator / info.PixelAspectDenominator;
        if (info.Rotation is 90 or 270) (displayWidth, displayHeight) = (displayHeight, displayWidth);
        var fps = Math.Max(1, checked((int)Math.Round((double)info.FrameRateNumerator / info.FrameRateDenominator, MidpointRounding.AwayFromZero)));
        return new(TimeSpan.FromTicks(info.DurationTicks), checked((int)info.Width), checked((int)info.Height), fps, info.HasAudio != 0)
        { DisplayWidth = displayWidth, DisplayHeight = displayHeight };
    }
}
