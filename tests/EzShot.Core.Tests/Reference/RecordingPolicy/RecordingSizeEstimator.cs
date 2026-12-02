// Rust 이전 전 계산을 보존한 비교 전용 기준이며 제품에는 포함하지 않습니다.
using EzShot.Core.Recording;
namespace EzShot.Core.Tests.Reference.RecordingPolicy;

public static class RecordingSizeEstimator
{
    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    public static long EstimateMp4Bytes(Mp4Quality quality, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return 0;
        }

        var videoBitrate = Math.Max(0, (long)quality.VideoBitrateBitsPerSecond);
        var audioBitrate = quality.IncludeSystemAudio
            ? Math.Max(0, (long)quality.AudioBitrateBitsPerSecond)
            : 0;
        var totalBitrate = videoBitrate + audioBitrate;

        if (totalBitrate <= 0)
        {
            return 0;
        }

        var estimatedBytes = (decimal)totalBitrate * (decimal)duration.TotalSeconds / 8m;
        return ToByteCount(estimatedBytes);
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    public static EstimatedByteRange EstimateGifBytesRange(GifQuality quality, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero
            || quality.Width <= 0
            || quality.Height <= 0
            || quality.Fps <= 0
            || quality.PaletteColorCount <= 0)
        {
            return new EstimatedByteRange(0, 0);
        }

        var (minBytesPerPixelFrame, maxBytesPerPixelFrame) = GetGifBytesPerPixelFrame(quality.PaletteQuality);
        var paletteColorFactor = GetGifPaletteColorFactor(quality.PaletteColorCount);
        var pixelFrames = (double)quality.Width * quality.Height * quality.Fps * duration.TotalSeconds;
        var minBytes = ToByteCount(pixelFrames * minBytesPerPixelFrame * paletteColorFactor);
        var maxBytes = ToByteCount(pixelFrames * maxBytesPerPixelFrame * paletteColorFactor);

        return new EstimatedByteRange(minBytes, Math.Max(minBytes, maxBytes));
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    private static (double Min, double Max) GetGifBytesPerPixelFrame(GifPaletteQuality paletteQuality)
    {
        return paletteQuality switch
        {
            GifPaletteQuality.SmallSize => (0.03d, 0.08d),
            GifPaletteQuality.HighQuality => (0.14d, 0.32d),
            _ => (0.08d, 0.18d)
        };
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    private static double GetGifPaletteColorFactor(int paletteColorCount)
    {
        var normalizedPaletteSize = Math.Clamp(paletteColorCount, 2, GifQuality.DefaultPaletteColorCount)
            / (double)GifQuality.DefaultPaletteColorCount;

        return Math.Sqrt(normalizedPaletteSize);
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    private static long ToByteCount(decimal value)
    {
        if (value <= 0)
        {
            return 0;
        }

        if (value >= long.MaxValue)
        {
            return long.MaxValue;
        }

        return (long)value;
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    private static long ToByteCount(double value)
    {
        if (double.IsNaN(value) || value <= 0)
        {
            return 0;
        }

        if (double.IsInfinity(value) || value >= long.MaxValue)
        {
            return long.MaxValue;
        }

        return (long)value;
    }
}
