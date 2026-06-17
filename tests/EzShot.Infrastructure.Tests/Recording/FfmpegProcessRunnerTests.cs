using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegProcessRunnerTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_Throws_When_Ffmpeg_Path_Is_Blank(string? ffmpegPath)
    {
        Assert.Throws<ArgumentException>(() => new FfmpegProcessRunner(ffmpegPath!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RunAsync_Throws_When_Arguments_Are_Blank(string? arguments)
    {
        var runner = new FfmpegProcessRunner(GetCmdPath());

        await Assert.ThrowsAsync<ArgumentException>(
            () => runner.RunAsync(arguments!, CancellationToken.None));
    }

    [Fact]
    public async Task RunAsync_Completes_When_Process_Exits_With_Zero()
    {
        var runner = new FfmpegProcessRunner(GetCmdPath());

        await runner.RunAsync("/d /c \"echo stdout & echo stderr 1>&2\"", CancellationToken.None);
    }

    [Fact]
    public async Task RunAsync_Throws_With_Stderr_When_Process_Fails()
    {
        var runner = new FfmpegProcessRunner(GetCmdPath());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => runner.RunAsync("/d /c \"echo expected failure 1>&2 & exit /b 7\"", CancellationToken.None));

        Assert.Contains("종료 코드 7", exception.Message);
        Assert.Contains("expected failure", exception.Message);
    }

    private static string GetCmdPath()
    {
        return Path.Combine(Environment.SystemDirectory, "cmd.exe");
    }
}
