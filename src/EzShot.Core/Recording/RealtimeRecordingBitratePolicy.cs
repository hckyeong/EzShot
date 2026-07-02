using EzShot.Core.Capture;

namespace EzShot.Core.Recording;

public static class RealtimeRecordingBitratePolicy
{
    private const int MinimumBitrate = 4_000_000;
    private const int MaximumBitrate = 50_000_000;

    public static int RecommendVideoBitrateBitsPerSecond(ScreenRect sourceRect, int frameRate)
    {
        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceRect), "녹화 영역 크기는 0보다 커야 합니다.");
        }

        if (frameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameRate), "FPS는 0보다 커야 합니다.");
        }

        var pixelsPerSecond = (double)sourceRect.Width * sourceRect.Height * frameRate;
        var recommended = (int)Math.Round(pixelsPerSecond * 0.14d, MidpointRounding.AwayFromZero);

        return Math.Clamp(recommended, MinimumBitrate, MaximumBitrate);
    }
}
