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
    string StderrTail);
