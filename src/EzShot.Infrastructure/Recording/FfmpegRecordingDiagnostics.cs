using EzShot.Core.Recording;

namespace EzShot.Infrastructure.Recording;

public sealed record FfmpegRecordingDiagnostics(
    DateTimeOffset CreatedAtUtc,
    RecordingQualityProfile Profile,
    RealtimeRecordingEncoderKind EncoderKind,
    RealtimeRecordingRateControlMode RateControlMode,
    int FrameRate,
    int VideoBitrateBitsPerSecond,
    int MaxVideoBitrateBitsPerSecond,
    int Width,
    int Height,
    int ExitCode,
    string StderrTail)
{
    public string? Stage { get; init; }
    public bool? UseHardwareEncoding { get; init; }
    public string? Container { get; init; }
    public bool? HasOutputFrames { get; init; }
    public bool? UsedRememberedEncoder { get; init; }
    public bool? IsRetry { get; init; }
    public string? FfmpegIdentity { get; init; }
}
