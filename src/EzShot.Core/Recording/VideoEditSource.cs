using EzShot.Core.Capture;

namespace EzShot.Core.Recording;

public sealed record VideoEditSource(
    string VideoPath,
    TimeSpan Duration,
    ScreenRect SourceRect,
    int SourceFrameRate,
    bool IncludeAudio,
    bool DeleteVideoAfterWorkflow,
    string SuggestedFileName,
    DateTimeOffset CreatedAtLocal)
{
    public static VideoEditSource FromRecording(
        string videoPath,
        TimeSpan duration,
        ScreenRect sourceRect,
        int sourceFrameRate,
        bool includeAudio)
    {
        Validate(videoPath, duration, sourceRect.Width, sourceRect.Height, sourceFrameRate);

        var createdAtLocal = DateTimeOffset.Now;
        return new VideoEditSource(
            videoPath,
            duration,
            sourceRect,
            sourceFrameRate,
            includeAudio,
            DeleteVideoAfterWorkflow: true,
            SuggestedFileName: $"EzShot_{createdAtLocal:yyyyMMdd_HHmmss}",
            createdAtLocal);
    }

    public static VideoEditSource FromExternalFile(
        string videoPath,
        TimeSpan duration,
        int width,
        int height,
        int sourceFrameRate,
        bool includeAudio)
    {
        Validate(videoPath, duration, width, height, sourceFrameRate);

        var createdAtLocal = DateTimeOffset.Now;
        var baseName = Path.GetFileNameWithoutExtension(videoPath);
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "video";
        }

        return new VideoEditSource(
            videoPath,
            duration,
            new ScreenRect(0, 0, width, height),
            sourceFrameRate,
            includeAudio,
            DeleteVideoAfterWorkflow: false,
            SuggestedFileName: $"{baseName}_edited",
            createdAtLocal);
    }

    private static void Validate(
        string videoPath,
        TimeSpan duration,
        int width,
        int height,
        int sourceFrameRate)
    {
        if (string.IsNullOrWhiteSpace(videoPath))
        {
            throw new ArgumentException("영상 파일 경로는 비어 있을 수 없습니다.", nameof(videoPath));
        }

        if (duration < RecordingTrimRange.MinimumDuration)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), "영상 길이는 최소 100ms 이상이어야 합니다.");
        }

        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "영상 너비는 0보다 커야 합니다.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "영상 높이는 0보다 커야 합니다.");
        }

        if (sourceFrameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceFrameRate), "원본 FPS는 0보다 커야 합니다.");
        }
    }
}
