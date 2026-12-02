// Rust 이전 전 계산을 보존한 비교 전용 기준이며 제품에는 포함하지 않습니다.
using EzShot.Core.Recording;
using EzShot.Core.Capture;

namespace EzShot.Core.Tests.Reference.RecordingPolicy;

public static class RecordingSaveQualityFactory
{
    private const int AudioBitrateBitsPerSecond = 160_000;
    private const int MinBitrateBitsPerSecond = 1_000_000;
    private const int MaxBitrateBitsPerSecond = 50_000_000;
    private const int MinGifPaletteColorCount = 2;
    private const int MaxGifPaletteColorCount = GifQuality.DefaultPaletteColorCount;

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    public static Mp4Quality CreateMp4Quality(
        ScreenRect sourceRect,
        RecordingResolutionScale scale,
        int requestedFps,
        int sourceFrameRate,
        int videoBitrateBitsPerSecond,
        bool includeSystemAudio)
    {
        ValidateSourceRect(sourceRect);
        var (width, height) = ApplyScale(sourceRect.Width, sourceRect.Height, scale);

        return new Mp4Quality(
            MakeEven(width),
            MakeEven(height),
            ClampOutputFps(requestedFps, sourceFrameRate),
            ClampBitrate(videoBitrateBitsPerSecond),
            AudioBitrateBitsPerSecond,
            includeSystemAudio);
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    public static GifQuality CreateGifQuality(
        ScreenRect sourceRect,
        RecordingResolutionScale scale,
        int requestedFps,
        int sourceFrameRate)
    {
        return CreateGifQuality(
            sourceRect,
            scale,
            requestedFps,
            sourceFrameRate,
            GifQuality.DefaultPaletteColorCount);
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    public static GifQuality CreateGifQuality(
        ScreenRect sourceRect,
        RecordingResolutionScale scale,
        int requestedFps,
        int sourceFrameRate,
        int paletteColorCount)
    {
        ValidateSourceRect(sourceRect);
        ValidateGifPaletteColorCount(paletteColorCount);
        var (width, height) = ApplyScale(sourceRect.Width, sourceRect.Height, scale);

        return new GifQuality(
            width,
            height,
            ClampOutputFps(requestedFps, sourceFrameRate),
            GifPaletteQuality.Balanced,
            paletteColorCount);
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    public static int ClampOutputFps(int requestedFps, int sourceFrameRate)
    {
        if (requestedFps <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(requestedFps),
                "저장 FPS는 0보다 커야 합니다.");
        }

        if (sourceFrameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sourceFrameRate),
                "원본 FPS는 0보다 커야 합니다.");
        }

        return Math.Min(requestedFps, sourceFrameRate);
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    public static int ClampBitrate(int videoBitrateBitsPerSecond)
    {
        if (videoBitrateBitsPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(videoBitrateBitsPerSecond),
                "비트레이트는 0보다 커야 합니다.");
        }

        return Math.Clamp(
            videoBitrateBitsPerSecond,
            MinBitrateBitsPerSecond,
            MaxBitrateBitsPerSecond);
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    public static int RecommendBitrateBitsPerSecond(int width, int height, int fps)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "출력 너비는 0보다 커야 합니다.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "출력 높이는 0보다 커야 합니다.");
        }

        if (fps <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(fps), "저장 FPS는 0보다 커야 합니다.");
        }

        var pixelsPerSecond = (double)width * height * fps;
        var recommended = Math.Round(pixelsPerSecond * 0.12d);
        var clamped = Math.Clamp(
            recommended,
            MinBitrateBitsPerSecond,
            MaxBitrateBitsPerSecond);

        return (int)clamped;
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    public static double ToScaleFactor(RecordingResolutionScale scale)
    {
        return scale switch
        {
            RecordingResolutionScale.Full => 1d,
            RecordingResolutionScale.ThreeQuarter => 0.75d,
            RecordingResolutionScale.Half => 0.5d,
            _ => throw new ArgumentOutOfRangeException(
                nameof(scale),
                "지원하지 않는 해상도 배율입니다.")
        };
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    private static (int Width, int Height) ApplyScale(
        int sourceWidth,
        int sourceHeight,
        RecordingResolutionScale scale)
    {
        var scaleFactor = ToScaleFactor(scale);

        return (
            Math.Max(1, (int)Math.Round(sourceWidth * scaleFactor, MidpointRounding.AwayFromZero)),
            Math.Max(1, (int)Math.Round(sourceHeight * scaleFactor, MidpointRounding.AwayFromZero)));
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    private static int MakeEven(int value)
    {
        if (value <= 2)
        {
            return 2;
        }

        return value % 2 == 0 ? value : value - 1;
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    private static void ValidateSourceRect(ScreenRect sourceRect)
    {
        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sourceRect),
                "녹화 영역 크기는 0보다 커야 합니다.");
        }
    }

    // 이전 C# 계산·검증을 변경 없이 보존하여 Rust 결과와 비교합니다.
    private static void ValidateGifPaletteColorCount(int paletteColorCount)
    {
        if (paletteColorCount < MinGifPaletteColorCount
            || paletteColorCount > MaxGifPaletteColorCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(paletteColorCount),
                "GIF 팔레트 색 수는 2 이상 256 이하이어야 합니다.");
        }
    }
}
