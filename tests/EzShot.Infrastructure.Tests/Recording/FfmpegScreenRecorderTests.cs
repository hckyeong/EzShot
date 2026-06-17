using EzShot.Core.Capture;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegScreenRecorderTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_Throws_When_Ffmpeg_Path_Is_Blank(string? ffmpegPath)
    {
        Assert.Throws<ArgumentException>(() => new FfmpegScreenRecorder(ffmpegPath!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void StartRawVideoRecording_Throws_When_Raw_Path_Is_Blank(string? rawVideoPath)
    {
        var recorder = new FfmpegScreenRecorder("ffmpeg.exe");
        var rect = new ScreenRect(0, 0, 1280, 720);

        Assert.Throws<ArgumentException>(
            () => recorder.StartRawVideoRecording(rawVideoPath!, rect));
    }

    [Fact]
    public void StartRawVideoRecording_Throws_When_Source_Rect_Is_Empty()
    {
        var recorder = new FfmpegScreenRecorder("ffmpeg.exe");
        var rect = new ScreenRect(0, 0, 0, 720);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => recorder.StartRawVideoRecording("temp.raw", rect));
    }

    [Fact]
    public void StartRawVideoRecording_Throws_When_FrameRate_Is_Not_Positive()
    {
        var recorder = new FfmpegScreenRecorder("ffmpeg.exe");
        var rect = new ScreenRect(0, 0, 1280, 720);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => recorder.StartRawVideoRecording("temp.raw", rect, frameRate: 0));
    }
}
