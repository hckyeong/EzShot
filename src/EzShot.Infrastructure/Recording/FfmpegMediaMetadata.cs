namespace EzShot.Infrastructure.Recording;

public sealed record FfmpegMediaMetadata(
    TimeSpan Duration,
    int Width,
    int Height,
    int FrameRate,
    bool HasAudio);
