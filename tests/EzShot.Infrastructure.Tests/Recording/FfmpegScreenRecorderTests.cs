using EzShot.Core.Capture;
using EzShot.Core.Recording;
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
    public void StartEncodedVideoRecording_Throws_When_Output_Path_Is_Blank(string? outputPath)
    {
        var recorder = new FfmpegScreenRecorder("ffmpeg.exe");
        var rect = new ScreenRect(0, 0, 1280, 720);
        var options = new RealtimeRecordingEncodingOptions(30, 8_000_000, false, 60);

        Assert.Throws<ArgumentException>(
            () => recorder.StartEncodedVideoRecording(outputPath!, rect, options));
    }

    [Fact]
    public void StartEncodedVideoRecording_Throws_When_Source_Rect_Is_Empty()
    {
        var recorder = new FfmpegScreenRecorder("ffmpeg.exe");
        var rect = new ScreenRect(0, 0, 0, 720);
        var options = new RealtimeRecordingEncodingOptions(30, 8_000_000, false, 60);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => recorder.StartEncodedVideoRecording("temp.capture.mkv", rect, options));
    }

    [Fact]
    public void StartEncodedVideoRecording_Throws_When_FrameRate_Is_Not_Positive()
    {
        var recorder = new FfmpegScreenRecorder("ffmpeg.exe");
        var rect = new ScreenRect(0, 0, 1280, 720);
        var options = new RealtimeRecordingEncodingOptions(0, 8_000_000, false, 60);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => recorder.StartEncodedVideoRecording("temp.capture.mkv", rect, options));
    }
}
