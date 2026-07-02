using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class VideoEditSourceTests
{
    [Fact]
    public void FromExternalFile_Creates_Source_That_Does_Not_Delete_Input_After_Workflow()
    {
        var source = VideoEditSource.FromExternalFile(
            @"C:\Videos\sample.mp4",
            TimeSpan.FromSeconds(12),
            width: 1920,
            height: 1080,
            sourceFrameRate: 30,
            includeAudio: true);

        Assert.Equal(@"C:\Videos\sample.mp4", source.VideoPath);
        Assert.Equal(new ScreenRect(0, 0, 1920, 1080), source.SourceRect);
        Assert.Equal(TimeSpan.FromSeconds(12), source.Duration);
        Assert.Equal(30, source.SourceFrameRate);
        Assert.True(source.IncludeAudio);
        Assert.False(source.DeleteVideoAfterWorkflow);
        Assert.Equal("sample_edited", source.SuggestedFileName);
    }

    [Fact]
    public void FromRecording_Creates_Source_That_Deletes_Temp_Input_After_Workflow()
    {
        var source = VideoEditSource.FromRecording(
            @"C:\Temp\capture.capture.mkv",
            TimeSpan.FromSeconds(5),
            new ScreenRect(10, 20, 1280, 720),
            sourceFrameRate: 60,
            includeAudio: false);

        Assert.True(source.DeleteVideoAfterWorkflow);
        Assert.Equal("EzShot_" + source.CreatedAtLocal.ToString("yyyyMMdd_HHmmss"), source.SuggestedFileName);
    }

    [Fact]
    public void FromExternalFile_Rejects_Duration_Shorter_Than_Minimum_Trim_Range()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => VideoEditSource.FromExternalFile(
                "short.mp4",
                TimeSpan.FromMilliseconds(50),
                1920,
                1080,
                30,
                includeAudio: false));
    }
}
