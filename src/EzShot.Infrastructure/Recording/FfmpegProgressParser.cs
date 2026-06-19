using System.Globalization;
using System.Text.RegularExpressions;

namespace EzShot.Infrastructure.Recording;

public static partial class FfmpegProgressParser
{
    public static bool TryParse(string line, TimeSpan totalDuration, out FfmpegProgress progress)
    {
        progress = default;
        if (string.IsNullOrWhiteSpace(line) || totalDuration <= TimeSpan.Zero)
        {
            return false;
        }

        if (!TryParseProcessedDuration(line, out var processedDuration))
        {
            return false;
        }

        var percentage = Math.Clamp(
            processedDuration.TotalMilliseconds / totalDuration.TotalMilliseconds * 100d,
            0d,
            100d);
        progress = new FfmpegProgress(processedDuration, percentage);
        return true;
    }

    private static bool TryParseProcessedDuration(string line, out TimeSpan processedDuration)
    {
        var outTimeMsMatch = OutTimeMillisecondsPattern().Match(line);
        if (outTimeMsMatch.Success
            && long.TryParse(outTimeMsMatch.Groups["value"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var microseconds)
            && microseconds >= 0)
        {
            processedDuration = TimeSpan.FromMilliseconds(microseconds / 1000d);
            return true;
        }

        var outTimeMatch = OutTimePattern().Match(line);
        if (outTimeMatch.Success && TryParseTimestamp(outTimeMatch.Groups["value"].Value, out processedDuration))
        {
            return true;
        }

        var timeMatch = TimePattern().Match(line);
        if (timeMatch.Success && TryParseTimestamp(timeMatch.Groups["value"].Value, out processedDuration))
        {
            return true;
        }

        processedDuration = default;
        return false;
    }

    private static bool TryParseTimestamp(string value, out TimeSpan duration)
    {
        return TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out duration)
            && duration >= TimeSpan.Zero;
    }

    [GeneratedRegex(@"(?:^|\s)time=(?<value>\d{2}:\d{2}:\d{2}(?:\.\d+)?)", RegexOptions.CultureInvariant)]
    private static partial Regex TimePattern();

    [GeneratedRegex(@"^out_time=(?<value>\d{2}:\d{2}:\d{2}(?:\.\d+)?)$", RegexOptions.CultureInvariant)]
    private static partial Regex OutTimePattern();

    [GeneratedRegex(@"^out_time_ms=(?<value>\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex OutTimeMillisecondsPattern();
}
