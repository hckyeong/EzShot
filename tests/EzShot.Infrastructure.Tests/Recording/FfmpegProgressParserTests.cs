using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegProgressParserTests
{
    [Theory]
    [InlineData("frame=12 fps=0.0 q=28.0 size=0kB time=00:00:03.50 bitrate=0.1kbits/s", 35d)]
    [InlineData("out_time=00:00:03.500000", 35d)]
    [InlineData("out_time_ms=3500000", 35d)]
    public void TryParse_Returns_Percentage_From_Ffmpeg_Time_Output(string line, double expectedPercentage)
    {
        var parsed = FfmpegProgressParser.TryParse(
            line,
            TimeSpan.FromSeconds(10),
            out var progress);

        Assert.True(parsed);
        Assert.True(
            Math.Abs((progress.ProcessedDuration - TimeSpan.FromSeconds(3.5)).TotalMilliseconds) <= 1d);
        Assert.Equal(expectedPercentage, progress.Percentage, 1);
    }

    [Fact]
    public void TryParse_Clamps_Percentage_To_One_Hundred()
    {
        var parsed = FfmpegProgressParser.TryParse(
            "time=00:00:12.00",
            TimeSpan.FromSeconds(10),
            out var progress);

        Assert.True(parsed);
        Assert.Equal(100d, progress.Percentage, 1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("frame=12 fps=0.0")]
    [InlineData("time=not-a-time")]
    public void TryParse_Returns_False_When_Line_Does_Not_Contain_Valid_Progress(string line)
    {
        var parsed = FfmpegProgressParser.TryParse(
            line,
            TimeSpan.FromSeconds(10),
            out _);

        Assert.False(parsed);
    }

    [Fact]
    public void TryParse_Returns_False_When_Total_Duration_Is_Zero()
    {
        var parsed = FfmpegProgressParser.TryParse(
            "time=00:00:03.50",
            TimeSpan.Zero,
            out _);

        Assert.False(parsed);
    }
}
