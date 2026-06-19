using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RecordingSizeEstimatorTests
{
    [Fact]
    public void EstimateMp4Bytes_Uses_Video_And_Audio_Bitrate()
    {
        var quality = new Mp4Quality(1920, 1080, 60, 8_000_000, 192_000, true);

        var bytes = RecordingSizeEstimator.EstimateMp4Bytes(quality, TimeSpan.FromSeconds(60));

        Assert.Equal(61_440_000, bytes);
    }

    [Fact]
    public void EstimateMp4Bytes_Excludes_Audio_Bitrate_When_System_Audio_Is_Disabled()
    {
        var quality = new Mp4Quality(1920, 1080, 60, 8_000_000, 192_000, false);

        var bytes = RecordingSizeEstimator.EstimateMp4Bytes(quality, TimeSpan.FromSeconds(60));

        Assert.Equal(60_000_000, bytes);
    }

    [Fact]
    public void EstimateMp4Bytes_Returns_Zero_For_Non_Positive_Duration()
    {
        var quality = new Mp4Quality(1920, 1080, 60, 8_000_000, 192_000, true);

        var bytes = RecordingSizeEstimator.EstimateMp4Bytes(quality, TimeSpan.Zero);

        Assert.Equal(0, bytes);
    }

    [Fact]
    public void EstimateMp4Bytes_Returns_Zero_For_Non_Positive_Bitrates()
    {
        var quality = new Mp4Quality(1920, 1080, 60, -1, 0, true);

        var bytes = RecordingSizeEstimator.EstimateMp4Bytes(quality, TimeSpan.FromSeconds(60));

        Assert.Equal(0, bytes);
    }

    [Fact]
    public void EstimateGifRange_Returns_Larger_Range_For_Higher_Fps()
    {
        var low = new GifQuality(1280, 720, 10, GifPaletteQuality.Balanced);
        var high = new GifQuality(1280, 720, 20, GifPaletteQuality.Balanced);

        var lowRange = RecordingSizeEstimator.EstimateGifBytesRange(low, TimeSpan.FromSeconds(10));
        var highRange = RecordingSizeEstimator.EstimateGifBytesRange(high, TimeSpan.FromSeconds(10));

        Assert.True(highRange.MinBytes > lowRange.MinBytes);
        Assert.True(highRange.MaxBytes > lowRange.MaxBytes);
    }

    [Fact]
    public void EstimateGifRange_Returns_Larger_Range_For_Higher_Resolution()
    {
        var low = new GifQuality(640, 360, 10, GifPaletteQuality.Balanced);
        var high = new GifQuality(1280, 720, 10, GifPaletteQuality.Balanced);

        var lowRange = RecordingSizeEstimator.EstimateGifBytesRange(low, TimeSpan.FromSeconds(10));
        var highRange = RecordingSizeEstimator.EstimateGifBytesRange(high, TimeSpan.FromSeconds(10));

        Assert.True(highRange.MinBytes > lowRange.MinBytes);
        Assert.True(highRange.MaxBytes > lowRange.MaxBytes);
    }

    [Fact]
    public void EstimateGifRange_Returns_Larger_Range_For_Longer_Duration()
    {
        var quality = new GifQuality(1280, 720, 10, GifPaletteQuality.Balanced);

        var shortRange = RecordingSizeEstimator.EstimateGifBytesRange(quality, TimeSpan.FromSeconds(5));
        var longRange = RecordingSizeEstimator.EstimateGifBytesRange(quality, TimeSpan.FromSeconds(10));

        Assert.True(longRange.MinBytes > shortRange.MinBytes);
        Assert.True(longRange.MaxBytes > shortRange.MaxBytes);
    }

    [Fact]
    public void EstimateGifRange_Returns_Larger_Range_For_Higher_Palette_Quality()
    {
        var small = new GifQuality(1280, 720, 10, GifPaletteQuality.SmallSize);
        var balanced = new GifQuality(1280, 720, 10, GifPaletteQuality.Balanced);
        var high = new GifQuality(1280, 720, 10, GifPaletteQuality.HighQuality);

        var smallRange = RecordingSizeEstimator.EstimateGifBytesRange(small, TimeSpan.FromSeconds(10));
        var balancedRange = RecordingSizeEstimator.EstimateGifBytesRange(balanced, TimeSpan.FromSeconds(10));
        var highRange = RecordingSizeEstimator.EstimateGifBytesRange(high, TimeSpan.FromSeconds(10));

        Assert.True(balancedRange.MinBytes > smallRange.MinBytes);
        Assert.True(balancedRange.MaxBytes > smallRange.MaxBytes);
        Assert.True(highRange.MinBytes > balancedRange.MinBytes);
        Assert.True(highRange.MaxBytes > balancedRange.MaxBytes);
    }

    [Fact]
    public void EstimateGifRange_Returns_Smaller_Range_For_Lower_Palette_Color_Count()
    {
        var fullPalette = new GifQuality(1280, 720, 10, GifPaletteQuality.Balanced, 256);
        var reducedPalette = new GifQuality(1280, 720, 10, GifPaletteQuality.Balanced, 64);

        var fullRange = RecordingSizeEstimator.EstimateGifBytesRange(fullPalette, TimeSpan.FromSeconds(10));
        var reducedRange = RecordingSizeEstimator.EstimateGifBytesRange(reducedPalette, TimeSpan.FromSeconds(10));

        Assert.True(reducedRange.MinBytes < fullRange.MinBytes);
        Assert.True(reducedRange.MaxBytes < fullRange.MaxBytes);
    }

    [Fact]
    public void EstimateGifRange_Saturates_For_Extreme_Inputs()
    {
        var quality = new GifQuality(int.MaxValue, int.MaxValue, int.MaxValue, GifPaletteQuality.HighQuality);

        var range = RecordingSizeEstimator.EstimateGifBytesRange(quality, TimeSpan.MaxValue);

        Assert.Equal(long.MaxValue, range.MinBytes);
        Assert.Equal(long.MaxValue, range.MaxBytes);
    }

    [Fact]
    public void EstimateGifRange_Returns_Zero_Range_For_Non_Positive_Quality_Values()
    {
        var quality = new GifQuality(0, 720, 10, GifPaletteQuality.Balanced);

        var range = RecordingSizeEstimator.EstimateGifBytesRange(quality, TimeSpan.FromSeconds(10));

        Assert.Equal(0, range.MinBytes);
        Assert.Equal(0, range.MaxBytes);
    }

    [Fact]
    public void EstimateGifRange_Returns_Zero_Range_For_Non_Positive_Duration()
    {
        var quality = new GifQuality(1280, 720, 10, GifPaletteQuality.Balanced);

        var range = RecordingSizeEstimator.EstimateGifBytesRange(quality, TimeSpan.Zero);

        Assert.Equal(0, range.MinBytes);
        Assert.Equal(0, range.MaxBytes);
    }
}
