using EzShot.Core.Capture;

namespace EzShot.Core.Recording;

public static class RealtimeRecordingFfmpegArgsBuilder
{
    private const string RealtimeH264VideoFilter = "pad=ceil(iw/2)*2:ceil(ih/2)*2,format=nv12";

    // 화면 입력을 MKV로 기록하는 인자를 생성합니다.
    public static string Build(
        string outputPath,
        ScreenRect sourceRect,
        bool drawMouse,
        RealtimeRecordingEncodingOptions options)
    {
        Validate(outputPath, sourceRect, options);

        var parts = new List<string>
        {
            "-y",
            "-f gdigrab",
            $"-framerate {options.FrameRate}",
            $"-offset_x {sourceRect.X}",
            $"-offset_y {sourceRect.Y}",
            $"-video_size {sourceRect.Width}x{sourceRect.Height}",
            $"-draw_mouse {(drawMouse ? 1 : 0)}",
            "-i desktop"
        };

        parts.AddRange(BuildOutputParts(outputPath, options));
        return string.Join(' ', parts);
    }

    // 실제 녹화와 같은 출력 옵션으로 유한한 MKV 검사 영상을 생성합니다.
    public static string BuildProbe(string outputPath, ScreenRect sourceRect,
        RealtimeRecordingEncodingOptions options, int frameCount = 30)
    {
        Validate(outputPath, sourceRect, options);
        if (frameCount <= 0) throw new ArgumentOutOfRangeException(nameof(frameCount));
        var parts = new List<string>
        {
            "-hide_banner -nostdin -y -f lavfi",
            $"-i testsrc2=size={sourceRect.Width}x{sourceRect.Height}:rate={options.FrameRate},scale={sourceRect.Width}:{sourceRect.Height}",
            $"-frames:v {frameCount}"
        };
        parts.AddRange(BuildOutputParts(outputPath, options));
        return string.Join(' ', parts);
    }

    // 녹화와 검사가 필터·인코더·컨테이너 설정을 공유하도록 구성합니다.
    private static IEnumerable<string> BuildOutputParts(string outputPath, RealtimeRecordingEncodingOptions options)
    {
        yield return $"-vf {Quote(RealtimeH264VideoFilter)}";
        foreach (var part in BuildEncoderParts(options)) yield return part;
        yield return $"-r {options.FrameRate}";
        yield return $"-g {options.KeyFrameInterval}";
        yield return "-an -f matroska";
        yield return Quote(outputPath);
    }

    private static IEnumerable<string> BuildEncoderParts(RealtimeRecordingEncodingOptions options)
    {
        return options.EncoderKind switch
        {
            RealtimeRecordingEncoderKind.MediaFoundationH264 => BuildMediaFoundationParts(options),
            RealtimeRecordingEncoderKind.NvidiaH264 => BuildNvencParts(options),
            RealtimeRecordingEncoderKind.IntelQuickSyncH264 => BuildQsvParts(options),
            RealtimeRecordingEncoderKind.AmdH264 => BuildAmfParts(options),
            _ => throw new ArgumentOutOfRangeException(
                nameof(options),
                options.EncoderKind,
                "지원하지 않는 녹화 인코더입니다.")
        };
    }

    // MF 소프트웨어 또는 하드웨어 사용 여부를 명시합니다.
    private static IEnumerable<string> BuildMediaFoundationParts(RealtimeRecordingEncodingOptions options)
    {
        yield return "-c:v h264_mf";
        yield return $"-hw_encoding {(options.UseHardwareEncoding ? 1 : 0)}";

        yield return $"-rate_control {ToMediaFoundationRateControl(options.RateControlMode)}";
        if (options.RateControlMode == RealtimeRecordingRateControlMode.Quality)
        {
            yield return $"-quality {options.Quality}";
        }

        yield return $"-b:v {options.VideoBitrateBitsPerSecond}";
        yield return $"-maxrate {options.MaxVideoBitrateBitsPerSecond}";
    }

    private static IEnumerable<string> BuildNvencParts(RealtimeRecordingEncodingOptions options)
    {
        yield return "-c:v h264_nvenc";
        yield return options.Profile == RecordingQualityProfile.HighQuality ? "-preset p6" : "-preset p5";
        yield return "-tune hq";
        yield return "-rc vbr";
        yield return $"-cq {ToQuantizer(options.Quality)}";
        yield return $"-b:v {options.VideoBitrateBitsPerSecond}";
        yield return $"-maxrate {options.MaxVideoBitrateBitsPerSecond}";
        yield return "-spatial-aq 1";
        yield return "-temporal-aq 1";
    }

    private static IEnumerable<string> BuildQsvParts(RealtimeRecordingEncodingOptions options)
    {
        yield return "-c:v h264_qsv";
        yield return options.Profile == RecordingQualityProfile.HighQuality ? "-preset slow" : "-preset medium";
        yield return options.Profile == RecordingQualityProfile.Game ? "-scenario gamestreaming" : "-scenario archive";
        if (options.RateControlMode == RealtimeRecordingRateControlMode.Quality)
        {
            yield return $"-global_quality {ToQuantizer(options.Quality)}";
            yield break;
        }

        yield return $"-b:v {options.VideoBitrateBitsPerSecond}";
        yield return $"-maxrate {options.MaxVideoBitrateBitsPerSecond}";
    }

    private static IEnumerable<string> BuildAmfParts(RealtimeRecordingEncodingOptions options)
    {
        yield return "-c:v h264_amf";
        yield return options.Profile == RecordingQualityProfile.HighQuality
            ? "-usage high_quality"
            : "-usage lowlatency_high_quality";
        yield return options.RateControlMode == RealtimeRecordingRateControlMode.Quality ? "-rc qvbr" : "-rc vbr_peak";
        yield return options.RateControlMode == RealtimeRecordingRateControlMode.Quality
            ? $"-qvbr_quality_level {ToQuantizer(options.Quality)}"
            : $"-b:v {options.VideoBitrateBitsPerSecond}";
        yield return $"-maxrate {options.MaxVideoBitrateBitsPerSecond}";
    }

    private static string ToMediaFoundationRateControl(RealtimeRecordingRateControlMode mode)
    {
        return mode switch
        {
            RealtimeRecordingRateControlMode.ConstantBitrate => "cbr",
            RealtimeRecordingRateControlMode.Quality => "quality",
            RealtimeRecordingRateControlMode.PeakConstrainedVbr => "pc_vbr",
            _ => throw new ArgumentOutOfRangeException(
                nameof(mode),
                mode,
                "지원하지 않는 녹화 제어 모드입니다.")
        };
    }

    private static int ToQuantizer(int quality)
    {
        return Math.Clamp(51 - (int)Math.Round(quality * 0.4d, MidpointRounding.AwayFromZero), 16, 30);
    }

    private static void Validate(
        string outputPath,
        ScreenRect sourceRect,
        RealtimeRecordingEncodingOptions options)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("파일 경로는 비어 있을 수 없습니다.", nameof(outputPath));
        }

        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceRect), "녹화 영역 크기는 0보다 커야 합니다.");
        }

        ArgumentNullException.ThrowIfNull(options);

        if (options.FrameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "FPS는 0보다 커야 합니다.");
        }

        if (options.VideoBitrateBitsPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "비디오 비트레이트는 0보다 커야 합니다.");
        }

        if (options.MaxVideoBitrateBitsPerSecond <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "최대 비디오 비트레이트는 0보다 커야 합니다.");
        }

        if (options.MaxVideoBitrateBitsPerSecond < options.VideoBitrateBitsPerSecond)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "최대 비디오 비트레이트는 비디오 비트레이트보다 작을 수 없습니다.");
        }

        if (options.KeyFrameInterval <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "키프레임 간격은 0보다 커야 합니다.");
        }

        if (options.Quality is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "품질 값은 0 이상 100 이하이어야 합니다.");
        }
    }

    private static string Quote(string value)
    {
        return $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
    }
}
