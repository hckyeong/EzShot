using EzShot.Core.Capture;
using System.Globalization;

namespace EzShot.Core.Recording;

public static class FfmpegCommandBuilder
{
    // 기존 인코딩 입력의 트림 후 영상과 별도 시스템 오디오에 배속을 적용합니다.
    public static string BuildMp4FromEncodedInputArgs(
        string inputPath, string outputPath, ScreenRect sourceRect, Mp4Quality quality,
        RecordingTrimRange trimRange, double playbackSpeed, string? systemAudioPath = null,
        TimeSpan systemAudioStartOffset = default)
    {
        RecordingPlaybackSpeedPolicy.CalculateOutputDuration(trimRange.Duration, playbackSpeed, quality.Fps);
        if (playbackSpeed == 1)
        {
            return BuildMp4FromEncodedInputArgs(inputPath, outputPath, sourceRect, quality,
                trimRange, systemAudioPath, systemAudioStartOffset);
        }

        return BuildSpeedMp4Args(inputPath, outputPath, sourceRect, quality, trimRange,
            playbackSpeed, false, systemAudioPath, systemAudioStartOffset);
    }

    // 미디어 입력의 영상과 선택된 내장 오디오에 동일한 배속을 적용합니다.
    public static string BuildMp4FromMediaInputArgs(
        string inputPath, string outputPath, ScreenRect sourceRect, Mp4Quality quality,
        RecordingTrimRange trimRange, bool includeInputAudio, double playbackSpeed)
    {
        RecordingPlaybackSpeedPolicy.CalculateOutputDuration(trimRange.Duration, playbackSpeed, quality.Fps);
        if (playbackSpeed == 1)
        {
            return BuildMp4FromMediaInputArgs(inputPath, outputPath, sourceRect, quality,
                trimRange, includeInputAudio);
        }

        return BuildSpeedMp4Args(inputPath, outputPath, sourceRect, quality, trimRange,
            playbackSpeed, includeInputAudio, null, TimeSpan.Zero);
    }

    // 원본 시간 트림과 배속을 먼저 적용하고 디더링 없이 GIF를 저장합니다.
    public static string BuildGifFromEncodedInputArgs(
        string inputPath, string outputPath, ScreenRect sourceRect, GifQuality quality,
        RecordingTrimRange trimRange, double playbackSpeed)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateGifQuality(quality, nameof(quality));
        ValidateTrimRange(trimRange, nameof(trimRange));
        RecordingPlaybackSpeedPolicy.CalculateOutputDuration(trimRange.Duration, playbackSpeed, quality.Fps);
        if (playbackSpeed == 1)
        {
            return BuildGifFromEncodedInputArgs(inputPath, outputPath, sourceRect, quality, trimRange);
        }

        var filter = $"{BuildSpeedVideoPrefix(trimRange, playbackSpeed)}fps={quality.Fps}," +
            $"scale={quality.Width}:{quality.Height}:flags=lanczos,format=rgb24,split[s0][s1];" +
            $"[s0]palettegen=max_colors={quality.PaletteColorCount}:reserve_transparent=0[p];" +
            "[s1][p]paletteuse=dither=none:diff_mode=rectangle";
        return $"-y -i {Quote(inputPath)} -filter_complex {Quote(filter)} -gifflags +offsetting+transdiff {Quote(outputPath)}";
    }

    // 배속 타임스탬프를 출력 프레임률에 맞춘 MP4 필터와 필요한 오디오 매핑을 구성합니다.
    private static string BuildSpeedMp4Args(
        string inputPath, string outputPath, ScreenRect sourceRect, Mp4Quality quality,
        RecordingTrimRange trimRange, double playbackSpeed, bool includeInputAudio,
        string? systemAudioPath, TimeSpan systemAudioStartOffset)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));
        ValidateSourceRect(sourceRect, nameof(sourceRect));
        ValidateMp4Quality(quality, nameof(quality));
        ValidateTrimRange(trimRange, nameof(trimRange));
        var outputDuration = RecordingPlaybackSpeedPolicy.CalculateOutputDuration(trimRange.Duration, playbackSpeed, quality.Fps);
        var videoFilter = BuildSpeedVideoPrefix(trimRange, playbackSpeed) +
            $"fps={quality.Fps}," + BuildMp4VideoFilter(quality);
        var separateAudio = quality.IncludeSystemAudio && !string.IsNullOrWhiteSpace(systemAudioPath);
        var includeAudio = quality.IncludeSystemAudio && (includeInputAudio || separateAudio);
        var args = new List<string> { "-y", $"-i {Quote(inputPath)}" };
        if (separateAudio)
        {
            args.Add($"-i {Quote(systemAudioPath!)}");
        }

        if (includeAudio)
        {
            var audioInput = separateAudio ? "1:a" : "0:a";
            var graph = $"[0:v]{videoFilter}[v];" + BuildSpeedAudioGraph(audioInput, trimRange,
                separateAudio ? systemAudioStartOffset : TimeSpan.Zero, playbackSpeed, outputDuration);
            args.Add($"-filter_complex {Quote(graph)}");
            args.Add($"-map {Quote("[v]")} -map {Quote("[a]")}");
        }
        else
        {
            args.Add($"-vf {Quote(videoFilter)} -an");
        }

        args.Add($"-c:v h264_mf -b:v {quality.VideoBitrateBitsPerSecond} -r {quality.Fps} -pix_fmt yuv420p");
        if (includeAudio)
        {
            args.Add($"-c:a aac -b:a {quality.AudioBitrateBitsPerSecond}");
        }

        args.Add($"-t {FormatPreciseSeconds(outputDuration)}");
        args.Add(Quote(outputPath));
        return string.Join(' ', args);
    }

    // 전체 선택도 원본 시간에서 잘라낸 다음 타임스탬프를 배속으로 변환합니다.
    private static string BuildSpeedVideoPrefix(RecordingTrimRange trimRange, double playbackSpeed)
    {
        return $"trim=start={FormatPreciseSeconds(trimRange.Start)}:duration={FormatPreciseSeconds(trimRange.Duration)}," +
            $"setpts=(PTS-STARTPTS)/{RecordingPlaybackSpeedPolicy.Format(playbackSpeed)},";
    }

    // 원본 오디오 형식을 보존하며 지연과 빈 구간을 무음으로 채운 뒤 배속을 적용합니다.
    private static string BuildSpeedAudioGraph(string audioInput, RecordingTrimRange trimRange,
        TimeSpan offset, double playbackSpeed, TimeSpan outputDuration)
    {
        var sourceStart = trimRange.Start.TotalSeconds - offset.TotalSeconds;
        var delay = Math.Max(0, -sourceStart);
        var duration = trimRange.Duration.TotalSeconds;
        var inputDuration = Math.Max(0, duration - delay);
        var audio = $"[{audioInput}]atrim=start={Math.Max(0, sourceStart).ToString("R", CultureInfo.InvariantCulture)}:" +
            $"duration={inputDuration.ToString("R", CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS";
        if (delay > 0)
        {
            audio += $",adelay={(delay * 1000).ToString("R", CultureInfo.InvariantCulture)}:all=1";
        }

        return audio + $",apad,atrim=duration={FormatPreciseSeconds(trimRange.Duration)}," +
            $"{BuildTempoFilter(playbackSpeed)}," +
            $"apad,atrim=duration={FormatPreciseSeconds(outputDuration)},asetpts=PTS-STARTPTS[a]";
    }

    // 모든 양의 유한 배속을 음성 샘플을 건너뛰지 않는 필터 인수로 분해합니다.
    private static string BuildTempoFilter(double playbackSpeed)
    {
        var filters = new List<string>();
        while (playbackSpeed > 2)
        {
            filters.Add("atempo=2");
            playbackSpeed /= 2;
        }

        while (playbackSpeed < 0.5)
        {
            filters.Add("atempo=0.5");
            playbackSpeed *= 2;
        }

        filters.Add($"atempo={RecordingPlaybackSpeedPolicy.Format(playbackSpeed)}");
        return string.Join(',', filters);
    }

    // 필터 시간에 고정 자릿수 반올림을 적용하지 않습니다.
    private static string FormatPreciseSeconds(TimeSpan duration)
    {
        return duration.TotalSeconds.ToString("R", CultureInfo.InvariantCulture);
    }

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
        return RealtimeRecordingFfmpegArgsBuilder.Build(
            outputPath,
            sourceRect,
            drawMouse,
            options);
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

    // 원시 영상의 입력 프레임률을 반영하고 디더링 없는 GIF 변환 명령을 구성합니다.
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
            "[s1][p]paletteuse=dither=none:diff_mode=rectangle");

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

    // 원시 영상의 선택 구간을 디더링 없는 GIF로 변환하는 명령을 구성합니다.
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
            "[s1][p]paletteuse=dither=none:diff_mode=rectangle");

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

    // 인코딩된 영상의 선택 구간을 디더링 없는 GIF로 변환하는 명령을 구성합니다.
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
            "[s1][p]paletteuse=dither=none:diff_mode=rectangle");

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
