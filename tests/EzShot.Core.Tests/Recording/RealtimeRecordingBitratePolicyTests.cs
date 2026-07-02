using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RealtimeRecordingBitratePolicyTests
{
    [Fact]
    public void RecommendVideoBitrateBitsPerSecond_Returns_LongRecording_Friendly_Bitrate()
    {
        var rect = new ScreenRect(0, 0, 1920, 1080);

        var bitrate = RealtimeRecordingBitratePolicy.RecommendVideoBitrateBitsPerSecond(rect, 60);

        Assert.InRange(bitrate, 8_000_000, 30_000_000);
    }

    [Fact]
    public void RecommendVideoBitrateBitsPerSecond_Clamps_4K60_To_Maximum()
    {
        var rect = new ScreenRect(0, 0, 3840, 2160);

        var bitrate = RealtimeRecordingBitratePolicy.RecommendVideoBitrateBitsPerSecond(rect, 60);

        Assert.Equal(50_000_000, bitrate);
    }
}
