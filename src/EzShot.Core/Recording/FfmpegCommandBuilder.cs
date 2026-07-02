using EzShot.Core.Capture;
using System.Globalization;

namespace EzShot.Core.Recording;

public static class FfmpegCommandBuilder
{
    private const string RealtimeH264VideoFilter = "pad=ceil(iw/2)*2:ceil(ih/2)*2,format=nv12";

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

    public static string BuildGdiGrabEncodedVideoArgs(
        string outputPath,
        ScreenRect sourceRect,
        bool drawMouse,
        RealtimeRecordingEncodingOptions options)
    {
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateRealtimeEncodingOptions(options, nameof(options));

        var parts = new List<string>
        {
            "-y",
            "-f gdigrab",
            $"-framerate {options.FrameRate}",
            $"-offset_x {sourceRect.X}",
            $"-offset_y {sourceRect.Y}",
            $"-video_size {sourceRect.Width}x{sourceRect.Height}",
            $"-draw_mouse {(drawMouse ? 1 : 0)}",
            "-i desktop",
            $"-vf {Quote(RealtimeH264VideoFilter)}",
            "-c:v h264_mf"
        };

        if (options.UseHardwareEncoding)
        {
            parts.Add("-hw_encoding 1");
        }

        parts.AddRange(new[]
        {
            "-rate_control cbr",
            $"-b:v {options.VideoBitrateBitsPerSecond}",
            $"-r {options.FrameRate}",
            $"-g {options.KeyFrameInterval}",
            "-an",
            "-f matroska",
            Quote(outputPath)
        });

        return string.Join(' ', parts);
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
            "-c:v h264_mf",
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
        RecordingTrimRange trimRange,
        string? systemAudioPath = null,
        TimeSpan systemAudioStartOffset = default)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateFrameRate(inputFrameRate, nameof(inputFrameRate));
        ValidateMp4Quality(quality, nameof(quality));
        ValidateTrimRange(trimRange, nameof(trimRange));

        var videoFilter = BuildMp4VideoFilter(quality, trimRange);
        var includeSystemAudio = quality.IncludeSystemAudio && !string.IsNullOrWhiteSpace(systemAudioPath);

        if (includeSystemAudio)
        {
            var audioFilter = BuildMp4AudioFilter(trimRange, systemAudioStartOffset);
            var filterGraph = $"[0:v]{videoFilter}[v];[1:a]{audioFilter}[a]";

            return string.Join(' ', new[]
            {
                "-y",
                "-f rawvideo",
                "-pix_fmt bgra",
                $"-s {sourceRect.Width}x{sourceRect.Height}",
                $"-r {inputFrameRate}",
                $"-i {Quote(inputPath)}",
                $"-i {Quote(systemAudioPath!)}",
                $"-filter_complex {Quote(filterGraph)}",
                $"-map {Quote("[v]")}",
                $"-map {Quote("[a]")}",
                "-c:v h264_mf",
                $"-b:v {quality.VideoBitrateBitsPerSecond}",
                $"-r {quality.Fps}",
                "-pix_fmt yuv420p",
                "-c:a aac",
                $"-b:a {quality.AudioBitrateBitsPerSecond}",
                "-shortest",
                Quote(outputPath)
            });
        }

        return string.Join(' ', new[]
        {
            "-y",
            "-f rawvideo",
            "-pix_fmt bgra",
            $"-s {sourceRect.Width}x{sourceRect.Height}",
            $"-r {inputFrameRate}",
            $"-i {Quote(inputPath)}",
            "-c:v h264_mf",
            $"-b:v {quality.VideoBitrateBitsPerSecond}",
            $"-r {quality.Fps}",
            $"-vf {Quote(videoFilter)}",
            "-pix_fmt yuv420p",
            Quote(outputPath)
        });
    }

    public static string BuildMp4FromEncodedInputArgs(
        string inputPath,
        string outputPath,
        ScreenRect sourceRect,
        Mp4Quality quality,
        RecordingTrimRange trimRange,
        string? systemAudioPath = null,
        TimeSpan systemAudioStartOffset = default)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateMp4Quality(quality, nameof(quality));
        ValidateTrimRange(trimRange, nameof(trimRange));

        var videoFilter = BuildMp4VideoFilter(quality, trimRange);
        var includeSystemAudio = quality.IncludeSystemAudio && !string.IsNullOrWhiteSpace(systemAudioPath);

        if (includeSystemAudio)
        {
            var audioFilter = BuildMp4AudioFilter(trimRange, systemAudioStartOffset);
            var filterGraph = $"[0:v]{videoFilter}[v];[1:a]{audioFilter}[a]";

            return string.Join(' ', new[]
            {
                "-y",
                $"-i {Quote(inputPath)}",
                $"-i {Quote(systemAudioPath!)}",
                $"-filter_complex {Quote(filterGraph)}",
                $"-map {Quote("[v]")}",
                $"-map {Quote("[a]")}",
                "-c:v h264_mf",
                $"-b:v {quality.VideoBitrateBitsPerSecond}",
                $"-r {quality.Fps}",
                "-pix_fmt yuv420p",
                "-c:a aac",
                $"-b:a {quality.AudioBitrateBitsPerSecond}",
                "-shortest",
                Quote(outputPath)
            });
        }

        return string.Join(' ', new[]
        {
            "-y",
            $"-i {Quote(inputPath)}",
            "-c:v h264_mf",
            $"-b:v {quality.VideoBitrateBitsPerSecond}",
            $"-r {quality.Fps}",
            $"-vf {Quote(videoFilter)}",
            "-pix_fmt yuv420p",
            Quote(outputPath)
        });
    }

    public static string BuildMp4FromMediaInputArgs(
        string inputPath,
        string outputPath,
        ScreenRect sourceRect,
        Mp4Quality quality,
        RecordingTrimRange trimRange,
        bool includeInputAudio)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateMp4Quality(quality, nameof(quality));
        ValidateTrimRange(trimRange, nameof(trimRange));

        var videoFilter = BuildMp4VideoFilter(quality, trimRange);
        var includeAudio = includeInputAudio && quality.IncludeSystemAudio;

        if (includeAudio)
        {
            var audioFilter = BuildMp4AudioFilter(trimRange, TimeSpan.Zero);
            var filterGraph = $"[0:v]{videoFilter}[v];[0:a]{audioFilter}[a]";

            return string.Join(' ', new[]
            {
                "-y",
                $"-i {Quote(inputPath)}",
                $"-filter_complex {Quote(filterGraph)}",
                $"-map {Quote("[v]")}",
                $"-map {Quote("[a]")}",
                "-c:v h264_mf",
                $"-b:v {quality.VideoBitrateBitsPerSecond}",
                $"-r {quality.Fps}",
                "-pix_fmt yuv420p",
                "-c:a aac",
                $"-b:a {quality.AudioBitrateBitsPerSecond}",
                "-shortest",
                Quote(outputPath)
            });
        }

        return string.Join(' ', new[]
        {
            "-y",
            $"-i {Quote(inputPath)}",
            "-c:v h264_mf",
            $"-b:v {quality.VideoBitrateBitsPerSecond}",
            $"-r {quality.Fps}",
            $"-vf {Quote(videoFilter)}",
            "-pix_fmt yuv420p",
            Quote(outputPath)
        });
    }

    public static string BuildMp4RemuxFromEncodedInputArgs(string inputPath, string outputPath)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));

        return string.Join(' ', new[]
        {
            "-y",
            $"-i {Quote(inputPath)}",
            "-c:v copy",
            "-an",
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

    public static string BuildGifFromEncodedInputArgs(
        string inputPath,
        string outputPath,
        ScreenRect sourceRect,
        GifQuality quality,
        RecordingTrimRange trimRange)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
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
            "-c:v h264_mf",
            "-b:v 2000000",
            $"-r {previewFrameRate}",
            $"-vf {Quote(videoFilter)}",
            "-pix_fmt yuv420p",
            "-an",
            Quote(outputPath)
        });
    }

    public static string BuildPreviewMp4FromEncodedInputArgs(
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
            $"-i {Quote(inputPath)}",
            "-c:v h264_mf",
            "-b:v 2000000",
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

    private static void ValidateRealtimeEncodingOptions(
        RealtimeRecordingEncodingOptions options,
        string parameterName)
    {
        ArgumentNullException.ThrowIfNull(options, parameterName);
        ValidateFrameRate(options.FrameRate, nameof(options.FrameRate));

        if (options.VideoBitrateBitsPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options.VideoBitrateBitsPerSecond),
                "비디오 비트레이트는 0보다 커야 합니다.");
        }

        if (options.KeyFrameInterval <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options.KeyFrameInterval),
                "키프레임 간격은 0보다 커야 합니다.");
        }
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

    private static string BuildMp4AudioFilter(RecordingTrimRange trimRange, TimeSpan systemAudioStartOffset)
    {
        var audioSourceStart = trimRange.Start - systemAudioStartOffset;
        if (audioSourceStart >= TimeSpan.Zero)
        {
            return $"atrim=start={FormatFilterSeconds(audioSourceStart)}:duration={FormatFilterSeconds(trimRange.Duration)},asetpts=PTS-STARTPTS";
        }

        var audioDelay = -audioSourceStart;
        var audioDuration = trimRange.Duration - audioDelay;
        if (audioDuration < TimeSpan.Zero)
        {
            audioDuration = TimeSpan.Zero;
        }

        var delayMilliseconds = Math.Max(0, (int)Math.Round(audioDelay.TotalMilliseconds));
        return $"atrim=start=0:duration={FormatFilterSeconds(audioDuration)},asetpts=PTS-STARTPTS,adelay={delayMilliseconds}:all=1";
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
