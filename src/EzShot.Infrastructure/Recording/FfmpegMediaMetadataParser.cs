using System.Globalization;
using System.Text.RegularExpressions;

namespace EzShot.Infrastructure.Recording;

public static class FfmpegMediaMetadataParser
{
    private static readonly Regex DurationRegex = new(
        @"Duration:\s*(?<hours>\d{2}):(?<minutes>\d{2}):(?<seconds>\d{2}(?:\.\d+)?)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex VideoStreamLineRegex = new(
        @"^\s*Stream\s+#\d+:\d+.*Video:.*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex VideoSizeRegex = new(
        @"(?<width>\d{2,5})x(?<height>\d{2,5})(?:\s|\[|,)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex FrameRateRegex = new(
        @"(?<fps>\d+(?:\.\d+)?)\s*fps",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TbrRegex = new(
        @"(?<fps>\d+(?:\.\d+)?)\s*tbr",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex AudioStreamRegex = new(
        @"^\s*Stream\s+#\d+:\d+.*Audio:.*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.Multiline);

    public static FfmpegMediaMetadata Parse(string ffmpegOutput)
    {
        if (string.IsNullOrWhiteSpace(ffmpegOutput))
        {
            throw new InvalidOperationException("MP4 메타데이터를 읽을 수 없습니다. FFmpeg 출력이 비어 있습니다.");
        }

        var duration = ParseDuration(ffmpegOutput);
        var videoLine = ParseVideoLine(ffmpegOutput);
        var (width, height) = ParseVideoSize(videoLine);
        var frameRate = ParseFrameRate(videoLine);
        var hasAudio = AudioStreamRegex.IsMatch(ffmpegOutput);

        return new FfmpegMediaMetadata(duration, width, height, frameRate, hasAudio);
    }

    private static TimeSpan ParseDuration(string output)
    {
        var match = DurationRegex.Match(output);
        if (!match.Success)
        {
            throw new InvalidOperationException("MP4 메타데이터를 읽을 수 없습니다. 영상 길이를 찾지 못했습니다.");
        }

        var hours = int.Parse(match.Groups["hours"].Value, CultureInfo.InvariantCulture);
        var minutes = int.Parse(match.Groups["minutes"].Value, CultureInfo.InvariantCulture);
        var seconds = double.Parse(match.Groups["seconds"].Value, CultureInfo.InvariantCulture);

        return TimeSpan.FromHours(hours)
            + TimeSpan.FromMinutes(minutes)
            + TimeSpan.FromSeconds(seconds);
    }

    private static string ParseVideoLine(string output)
    {
        var match = VideoStreamLineRegex.Match(output);
        if (!match.Success)
        {
            throw new InvalidOperationException("MP4 메타데이터를 읽을 수 없습니다. 비디오 스트림을 찾지 못했습니다.");
        }

        return match.Value;
    }

    private static (int Width, int Height) ParseVideoSize(string videoLine)
    {
        var match = VideoSizeRegex.Match(videoLine);
        if (!match.Success)
        {
            throw new InvalidOperationException("MP4 메타데이터를 읽을 수 없습니다. 영상 해상도를 찾지 못했습니다.");
        }

        var width = int.Parse(match.Groups["width"].Value, CultureInfo.InvariantCulture);
        var height = int.Parse(match.Groups["height"].Value, CultureInfo.InvariantCulture);
        return (width, height);
    }

    private static int ParseFrameRate(string videoLine)
    {
        var match = FrameRateRegex.Match(videoLine);
        if (!match.Success)
        {
            match = TbrRegex.Match(videoLine);
        }

        if (!match.Success)
        {
            throw new InvalidOperationException("MP4 메타데이터를 읽을 수 없습니다. FPS를 찾지 못했습니다.");
        }

        var value = double.Parse(match.Groups["fps"].Value, CultureInfo.InvariantCulture);
        return Math.Max(1, (int)Math.Round(value, MidpointRounding.AwayFromZero));
    }
}
