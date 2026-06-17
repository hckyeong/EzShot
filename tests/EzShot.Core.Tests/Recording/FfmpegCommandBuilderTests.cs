using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class FfmpegCommandBuilderTests
{
    [Fact]
    public void BuildMp4Args_Includes_Region_Size_Fps_And_Bitrate()
    {
        var rect = new ScreenRect(10, 20, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, false);

        var args = FfmpegCommandBuilder.BuildMp4Args("temp.raw", "out.mp4", rect, quality);

        Assert.Contains("-f rawvideo", args);
        Assert.Contains("-pix_fmt bgra", args);
        Assert.Contains("-s 1280x720", args);
        Assert.Contains("-r 30", args);
        Assert.Contains("\"temp.raw\"", args);
        Assert.Contains("-c:v libx264", args);
        Assert.Contains("-preset veryfast", args);
        Assert.Contains("-b:v 4000000", args);
        Assert.Contains("-pix_fmt yuv420p", args);
        Assert.Contains("\"out.mp4\"", args);
    }

    [Fact]
    public void BuildMp4Args_Puts_Input_Options_Before_Input_Path()
    {
        var rect = new ScreenRect(10, 20, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, false);

        var args = FfmpegCommandBuilder.BuildMp4Args("temp.raw", "out.mp4", rect, quality);

        AssertAppearsBefore(args, "-f rawvideo", "-i \"temp.raw\"");
        AssertAppearsBefore(args, "-pix_fmt bgra", "-i \"temp.raw\"");
        AssertAppearsBefore(args, "-s 1280x720", "-i \"temp.raw\"");
        AssertAppearsBefore(args, "-r 30", "-i \"temp.raw\"");
    }

    [Fact]
    public void BuildGifArgs_Uses_Palette_Filter()
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.HighQuality);

        var args = FfmpegCommandBuilder.BuildGifArgs("temp.raw", "out.gif", rect, quality);

        Assert.Contains("-f rawvideo", args);
        Assert.Contains("-pix_fmt bgra", args);
        Assert.Contains("-s 640x360", args);
        Assert.Contains("-r 12", args);
        Assert.Contains("\"temp.raw\"", args);
        Assert.Contains("-filter_complex", args);
        Assert.Contains("palettegen", args);
        Assert.Contains("paletteuse", args);
        Assert.Contains("\"out.gif\"", args);
    }

    [Fact]
    public void BuildGifArgs_Puts_Input_Options_Before_Input_Path()
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.HighQuality);

        var args = FfmpegCommandBuilder.BuildGifArgs("temp.raw", "out.gif", rect, quality);

        AssertAppearsBefore(args, "-f rawvideo", "-i \"temp.raw\"");
        AssertAppearsBefore(args, "-pix_fmt bgra", "-i \"temp.raw\"");
        AssertAppearsBefore(args, "-s 640x360", "-i \"temp.raw\"");
        AssertAppearsBefore(args, "-r 12", "-i \"temp.raw\"");
    }

    [Fact]
    public void BuildMp4Args_Quotes_Paths_With_Spaces()
    {
        var rect = new ScreenRect(0, 0, 1920, 1080);
        var quality = new Mp4Quality(1920, 1080, 60, 8_000_000, 192_000, false);

        var args = FfmpegCommandBuilder.BuildMp4Args(
            "C:\\temp video\\capture.raw",
            "C:\\saved videos\\capture.mp4",
            rect,
            quality);

        Assert.Contains("\"C:\\temp video\\capture.raw\"", args);
        Assert.Contains("\"C:\\saved videos\\capture.mp4\"", args);
    }

    [Fact]
    public void BuildGifArgs_Quotes_Filter_And_Paths_With_Spaces()
    {
        var rect = new ScreenRect(0, 0, 800, 600);
        var quality = new GifQuality(400, 300, 15, GifPaletteQuality.Balanced);

        var args = FfmpegCommandBuilder.BuildGifArgs(
            "C:\\temp video\\capture.raw",
            "C:\\saved gifs\\capture.gif",
            rect,
            quality);

        Assert.Contains("\"C:\\temp video\\capture.raw\"", args);
        Assert.Contains("\"C:\\saved gifs\\capture.gif\"", args);
        Assert.Contains("-filter_complex \"", args);
        Assert.Contains("fps=15", args);
        Assert.Contains("scale=400:300", args);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildMp4Args_Throws_For_Empty_Input_Path(string inputPath)
    {
        var rect = new ScreenRect(0, 0, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, false);

        var exception = Assert.Throws<ArgumentException>(
            () => FfmpegCommandBuilder.BuildMp4Args(inputPath, "out.mp4", rect, quality));

        Assert.Equal("inputPath", exception.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildMp4Args_Throws_For_Empty_Output_Path(string outputPath)
    {
        var rect = new ScreenRect(0, 0, 1280, 720);
        var quality = new Mp4Quality(1280, 720, 30, 4_000_000, 160_000, false);

        var exception = Assert.Throws<ArgumentException>(
            () => FfmpegCommandBuilder.BuildMp4Args("temp.raw", outputPath, rect, quality));

        Assert.Equal("outputPath", exception.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildGifArgs_Throws_For_Empty_Input_Path(string inputPath)
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.Balanced);

        var exception = Assert.Throws<ArgumentException>(
            () => FfmpegCommandBuilder.BuildGifArgs(inputPath, "out.gif", rect, quality));

        Assert.Equal("inputPath", exception.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildGifArgs_Throws_For_Empty_Output_Path(string outputPath)
    {
        var rect = new ScreenRect(0, 0, 640, 360);
        var quality = new GifQuality(640, 360, 12, GifPaletteQuality.Balanced);

        var exception = Assert.Throws<ArgumentException>(
            () => FfmpegCommandBuilder.BuildGifArgs("temp.raw", outputPath, rect, quality));

        Assert.Equal("outputPath", exception.ParamName);
    }

    private static void AssertAppearsBefore(string args, string earlier, string later)
    {
        var earlierIndex = args.IndexOf(earlier, StringComparison.Ordinal);
        var laterIndex = args.IndexOf(later, StringComparison.Ordinal);

        Assert.True(earlierIndex >= 0, $"'{earlier}' 인자를 찾을 수 없습니다. 전체 인자: {args}");
        Assert.True(laterIndex >= 0, $"'{later}' 인자를 찾을 수 없습니다. 전체 인자: {args}");
        Assert.True(
            earlierIndex < laterIndex,
            $"'{earlier}' 인자는 '{later}'보다 앞에 있어야 합니다. 전체 인자: {args}");
    }
}
