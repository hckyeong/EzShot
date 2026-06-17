using EzShot.Core.Capture;

namespace EzShot.Core.Recording;

public static class FfmpegCommandBuilder
{
    public static string BuildMp4Args(
        string inputPath,
        string outputPath,
        ScreenRect sourceRect,
        Mp4Quality quality)
    {
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));

        return string.Join(' ', new[]
        {
            "-y",
            "-f rawvideo",
            "-pix_fmt bgra",
            $"-s {sourceRect.Width}x{sourceRect.Height}",
            $"-r {quality.Fps}",
            $"-i {Quote(inputPath)}",
            "-c:v libx264",
            "-preset veryfast",
            $"-b:v {quality.VideoBitrateBitsPerSecond}",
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
        ValidatePath(inputPath, nameof(inputPath));
        ValidatePath(outputPath, nameof(outputPath));

        var scale = $"scale={quality.Width}:{quality.Height}:flags=lanczos";
        var filter = $"fps={quality.Fps},{scale},split[s0][s1];[s0]palettegen[p];[s1][p]paletteuse";

        return string.Join(' ', new[]
        {
            "-y",
            "-f rawvideo",
            "-pix_fmt bgra",
            $"-s {sourceRect.Width}x{sourceRect.Height}",
            $"-r {quality.Fps}",
            $"-i {Quote(inputPath)}",
            $"-filter_complex {Quote(filter)}",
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

    private static string Quote(string value)
    {
        return $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
    }
}
