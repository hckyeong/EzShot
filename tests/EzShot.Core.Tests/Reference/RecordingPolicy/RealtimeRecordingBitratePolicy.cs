// Rust 이전 전 계산을 보존한 비교 전용 기준이며 제품에는 포함하지 않습니다.
using EzShot.Core.Recording;
using EzShot.Core.Capture;

namespace EzShot.Core.Tests.Reference.RecordingPolicy;

public static class RealtimeRecordingBitratePolicy
{
    private const int MinimumBitrate = 4_000_000;
    private const int MaximumBitrate = 50_000_000;

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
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
