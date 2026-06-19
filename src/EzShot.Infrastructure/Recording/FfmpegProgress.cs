namespace EzShot.Infrastructure.Recording;

public readonly record struct FfmpegProgress(
    TimeSpan ProcessedDuration,
    double Percentage);
