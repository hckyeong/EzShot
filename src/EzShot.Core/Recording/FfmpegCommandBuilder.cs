using EzShot.Core.Capture;
using System.Globalization;

namespace EzShot.Core.Recording;

public static class FfmpegCommandBuilder
{
    public static string BuildGdiGrabRawVideoArgs(
        string outputPath,
        ScreenRect sourceRect,
        int frameRate,
        bool drawMouse)
    {
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateFrameRate(frameRate, nameof(frameRate));

        return string.Join(' ', new[]
        {
            "-y",
            "-f gdigrab",
            $"-framerate {frameRate}",
            $"-offset_x {sourceRect.X}",
            $"-offset_y {sourceRect.Y}",
            $"-video_size {sourceRect.Width}x{sourceRect.Height}",
            $"-draw_mouse {(drawMouse ? 1 : 0)}",
            "-i desktop",
            "-pix_fmt bgra",
            "-f rawvideo",
            Quote(outputPath)
        });
    }

    public static string BuildMp4Args(
        string inputPath,
        string outputPath,
        ScreenRect sourceRect,
        Mp4Quality quality)
    {
        return BuildMp4Args(inputPath, outputPath, sourceRect, quality, quality.Fps);
    }

    public static string BuildMp4Args(
        string inputPath,
        string outputPath,
        ScreenRect sourceRect,
        Mp4Quality quality,
        int inputFrameRate)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateFrameRate(inputFrameRate, nameof(inputFrameRate));
        ValidateMp4Quality(quality, nameof(quality));
        var videoFilter = BuildMp4VideoFilter(quality);

        return string.Join(' ', new[]
        {
            "-y",
            "-f rawvideo",
            "-pix_fmt bgra",
            $"-s {sourceRect.Width}x{sourceRect.Height}",
            $"-r {inputFrameRate}",
            $"-i {Quote(inputPath)}",
            "-c:v libx264",
            "-preset veryfast",
            $"-b:v {quality.VideoBitrateBitsPerSecond}",
            $"-r {quality.Fps}",
            $"-vf {Quote(videoFilter)}",
            "-pix_fmt yuv420p",
            Quote(outputPath)
        });
    }

    public static string BuildMp4Args(
        string inputPath,
        string outputPath,
        ScreenRect sourceRect,
        Mp4Quality quality,
        int inputFrameRate,
        RecordingTrimRange trimRange)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateFrameRate(inputFrameRate, nameof(inputFrameRate));
        ValidateMp4Quality(quality, nameof(quality));
        ValidateTrimRange(trimRange, nameof(trimRange));

        var videoFilter = BuildMp4VideoFilter(quality, trimRange);

        return string.Join(' ', new[]
        {
            "-y",
            "-f rawvideo",
            "-pix_fmt bgra",
            $"-s {sourceRect.Width}x{sourceRect.Height}",
            $"-r {inputFrameRate}",
            $"-i {Quote(inputPath)}",
            "-c:v libx264",
            "-preset veryfast",
            $"-b:v {quality.VideoBitrateBitsPerSecond}",
            $"-r {quality.Fps}",
            $"-vf {Quote(videoFilter)}",
            "-pix_fmt yuv420p",
            Quote(outputPath)
        });
    }

    public static string BuildGifArgs(
        string inputPath,
        string outputPath,
        ScreenRect sourceRect,
        GifQuality quality)
    {
        return BuildGifArgs(inputPath, outputPath, sourceRect, quality, quality.Fps);
    }

    public static string BuildGifArgs(
        string inputPath,
        string outputPath,
        ScreenRect sourceRect,
        GifQuality quality,
        int inputFrameRate)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateFrameRate(inputFrameRate, nameof(inputFrameRate));
        ValidateGifQuality(quality, nameof(quality));

        var scale = $"scale={quality.Width}:{quality.Height}:flags=lanczos";
        var paletteGenerator = $"palettegen=max_colors={quality.PaletteColorCount}:reserve_transparent=0";
        var filter = string.Join(
            string.Empty,
            $"{BuildTrimFilterPrefix(null)}fps={quality.Fps},{scale},format=rgb24,split[s0][s1];",
            $"[s0]{paletteGenerator}[p];",
            "[s1][p]paletteuse=dither=bayer:diff_mode=rectangle");

        return string.Join(' ', new[]
        {
            "-y",
            "-f rawvideo",
            "-pix_fmt bgra",
            $"-s {sourceRect.Width}x{sourceRect.Height}",
            $"-r {inputFrameRate}",
            $"-i {Quote(inputPath)}",
            $"-filter_complex {Quote(filter)}",
            "-gifflags +offsetting+transdiff",
            Quote(outputPath)
        });
    }

    public static string BuildGifArgs(
        string inputPath,
        string outputPath,
        ScreenRect sourceRect,
        GifQuality quality,
        int inputFrameRate,
        RecordingTrimRange trimRange)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateFrameRate(inputFrameRate, nameof(inputFrameRate));
        ValidateGifQuality(quality, nameof(quality));
        ValidateTrimRange(trimRange, nameof(trimRange));

        var scale = $"scale={quality.Width}:{quality.Height}:flags=lanczos";
        var paletteGenerator = $"palettegen=max_colors={quality.PaletteColorCount}:reserve_transparent=0";
        var filter = string.Join(
            string.Empty,
            $"{BuildTrimFilterPrefix(trimRange)}fps={quality.Fps},{scale},format=rgb24,split[s0][s1];",
            $"[s0]{paletteGenerator}[p];",
            "[s1][p]paletteuse=dither=bayer:diff_mode=rectangle");

        return string.Join(' ', new[]
        {
            "-y",
            "-f rawvideo",
            "-pix_fmt bgra",
            $"-s {sourceRect.Width}x{sourceRect.Height}",
            $"-r {inputFrameRate}",
            $"-i {Quote(inputPath)}",
            $"-filter_complex {Quote(filter)}",
            "-gifflags +offsetting+transdiff",
            Quote(outputPath)
        });
    }

    public static string BuildPreviewMp4Args(
        string inputPath,
        string outputPath,
        ScreenRect sourceRect,
        int inputFrameRate)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateFrameRate(inputFrameRate, nameof(inputFrameRate));

        var previewFrameRate = Math.Min(inputFrameRate, 15);
        var (width, height) = FitWithin(sourceRect.Width, sourceRect.Height, 1280, 720);
        var videoFilter = $"scale={width}:{height}:flags=fast_bilinear,pad=ceil(iw/2)*2:ceil(ih/2)*2";

        return string.Join(' ', new[]
        {
            "-y",
            "-f rawvideo",
            "-pix_fmt bgra",
            $"-s {sourceRect.Width}x{sourceRect.Height}",
            $"-r {inputFrameRate}",
            $"-i {Quote(inputPath)}",
            "-c:v libx264",
            "-preset ultrafast",
            "-crf 30",
            $"-r {previewFrameRate}",
            $"-vf {Quote(videoFilter)}",
            "-pix_fmt yuv420p",
            "-an",
            Quote(outputPath)
        });
    }

    private static void ValidatePath(string path, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("파일 경로는 비어 있을 수 없습니다.", parameterName);
        }
    }

    private static void ValidateSourceRect(ScreenRect sourceRect, string parameterName)
    {
        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, "녹화 영역 크기는 0보다 커야 합니다.");
        }
    }

    private static void ValidateFrameRate(int frameRate, string parameterName)
    {
        if (frameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, "FPS는 0보다 커야 합니다.");
        }
    }

    private static void ValidateMp4Quality(Mp4Quality quality, string parameterName)
    {
        if (quality.Width <= 0 || quality.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, "MP4 해상도는 0보다 커야 합니다.");
        }

        ValidateFrameRate(quality.Fps, parameterName);
    }

    private static void ValidateGifQuality(GifQuality quality, string parameterName)
    {
        if (quality.Width <= 0 || quality.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, "GIF 해상도는 0보다 커야 합니다.");
        }

        ValidateFrameRate(quality.Fps, parameterName);

        if (quality.PaletteColorCount < 2 || quality.PaletteColorCount > GifQuality.DefaultPaletteColorCount)
        {
            throw new ArgumentOutOfRangeException(parameterName, "GIF 팔레트 색 수는 2 이상 256 이하이어야 합니다.");
        }
    }

    private static string BuildMp4VideoFilter(Mp4Quality quality, RecordingTrimRange? trimRange = null)
    {
        return $"{BuildTrimFilterPrefix(trimRange)}scale={quality.Width}:{quality.Height}:flags=lanczos,pad=ceil(iw/2)*2:ceil(ih/2)*2";
    }

    private static string BuildTrimFilterPrefix(RecordingTrimRange? trimRange)
    {
        if (trimRange is null || trimRange.Value.IsFullRange)
        {
            return string.Empty;
        }

        return $"trim=start={FormatFilterSeconds(trimRange.Value.Start)}:duration={FormatFilterSeconds(trimRange.Value.Duration)},setpts=PTS-STARTPTS,";
    }

    private static string FormatFilterSeconds(TimeSpan value)
    {
        return value.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static void ValidateTrimRange(RecordingTrimRange trimRange, string parameterName)
    {
        if (trimRange.TotalDuration < RecordingTrimRange.MinimumDuration
            || trimRange.Start < TimeSpan.Zero
            || trimRange.End > trimRange.TotalDuration
            || trimRange.Duration < RecordingTrimRange.MinimumDuration)
        {
            throw new ArgumentOutOfRangeException(parameterName, "저장 구간은 최소 100ms 이상이어야 하며 전체 녹화 시간 안에 있어야 합니다.");
        }
    }

    private static (int Width, int Height) FitWithin(
        int sourceWidth,
        int sourceHeight,
        int maxWidth,
        int maxHeight)
    {
        if (sourceWidth <= maxWidth && sourceHeight <= maxHeight)
        {
            return (sourceWidth, sourceHeight);
        }

        var scale = Math.Min((double)maxWidth / sourceWidth, (double)maxHeight / sourceHeight);
        var width = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        var height = Math.Max(1, (int)Math.Round(sourceHeight * scale));

        return (width, height);
    }

    private static string Quote(string value)
    {
        return $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
    }
}
