using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RecordingSaveQualityFactoryTests
{
    [Theory]
    [InlineData(RecordingResolutionScale.Full, 1920, 1080)]
    [InlineData(RecordingResolutionScale.ThreeQuarter, 1440, 810)]
    [InlineData(RecordingResolutionScale.Half, 960, 540)]
    public void CreateMp4Quality_Applies_Resolution_Scale(
        RecordingResolutionScale scale,
        int expectedWidth,
        int expectedHeight)
    {
        var rect = new ScreenRect(0, 0, 1920, 1080);

        var quality = RecordingSaveQualityFactory.CreateMp4Quality(
            rect,
            scale,
            requestedFps: 60,
            sourceFrameRate: 30,
            videoBitrateBitsPerSecond: 8_000_000,
            includeSystemAudio: false);

        Assert.Equal(expectedWidth, quality.Width);
        Assert.Equal(expectedHeight, quality.Height);
        Assert.Equal(30, quality.Fps);
    }

    [Fact]
    public void CreateMp4Quality_Makes_Odd_Dimensions_Even()
    {
        var rect = new ScreenRect(0, 0, 101, 55);

        var quality = RecordingSaveQualityFactory.CreateMp4Quality(
            rect,
            RecordingResolutionScale.Full,
            requestedFps: 30,
            sourceFrameRate: 30,
            videoBitrateBitsPerSecond: 1_000_000,
            includeSystemAudio: false);

        Assert.Equal(100, quality.Width);
        Assert.Equal(54, quality.Height);
    }

    [Fact]
    public void CreateGifQuality_Clamps_Fps_To_Source_Frame_Rate()
    {
        var rect = new ScreenRect(0, 0, 1280, 720);

        var quality = RecordingSaveQualityFactory.CreateGifQuality(
            rect,
            RecordingResolutionScale.Half,
            requestedFps: 30,
            sourceFrameRate: 12);

        Assert.Equal(640, quality.Width);
        Assert.Equal(360, quality.Height);
        Assert.Equal(12, quality.Fps);
        Assert.Equal(GifPaletteQuality.Balanced, quality.PaletteQuality);
    }

    [Fact]
    public void CreateGifQuality_Uses_Selected_Palette_Color_Count()
    {
        var rect = new ScreenRect(0, 0, 1280, 720);

        var quality = RecordingSaveQualityFactory.CreateGifQuality(
            rect,
            RecordingResolutionScale.Half,
            requestedFps: 12,
            sourceFrameRate: 30,
            paletteColorCount: 64);

        Assert.Equal(64, quality.PaletteColorCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ClampOutputFps_Throws_For_Invalid_Source_Frame_Rate(int sourceFrameRate)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => RecordingSaveQualityFactory.ClampOutputFps(30, sourceFrameRate));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ClampOutputFps_Throws_For_Invalid_Requested_Fps(int requestedFps)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => RecordingSaveQualityFactory.ClampOutputFps(requestedFps, 30));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ClampBitrate_Throws_For_Invalid_Bitrate(int bitrate)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => RecordingSaveQualityFactory.ClampBitrate(bitrate));
    }

    [Theory]
    [InlineData(500_000, 1_000_000)]
    [InlineData(80_000_000, 50_000_000)]
    public void ClampBitrate_Clamps_To_Valid_Range(int bitrate, int expected)
    {
        Assert.Equal(expected, RecordingSaveQualityFactory.ClampBitrate(bitrate));
    }

    [Fact]
    public void RecommendBitrate_Grows_With_Pixel_Count_And_Fps()
    {
        var low = RecordingSaveQualityFactory.RecommendBitrateBitsPerSecond(1280, 720, 30);
        var high = RecordingSaveQualityFactory.RecommendBitrateBitsPerSecond(1920, 1080, 60);

        Assert.True(high > low);
    }

    [Fact]
    public void RecommendBitrate_Clamps_Extreme_Inputs_To_Maximum()
    {
        var bitrate = RecordingSaveQualityFactory.RecommendBitrateBitsPerSecond(
            int.MaxValue,
            int.MaxValue,
            int.MaxValue);

        Assert.Equal(50_000_000, bitrate);
    }
}
