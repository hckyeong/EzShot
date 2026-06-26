using EzShot.Core.Windowing;

namespace EzShot.Core.Tests.Windowing;

public sealed class AdaptiveWindowSizeCalculatorTests
{
    [Theory]
    [InlineData(2560, 1440, 540, 435, 1280, 760, 1360, 620, 440, 180)]
    [InlineData(3560, 2160, 751, 605, 1780, 1057, 1891, 862, 612, 250)]
    [InlineData(3840, 2160, 810, 653, 1920, 1140, 2040, 930, 660, 270)]
    [InlineData(1920, 1080, 540, 435, 1120, 680, 1160, 560, 440, 180)]
    public void Calculates_Adaptive_Window_Sizes(
        int workAreaWidth,
        int workAreaHeight,
        int expectedMainWidth,
        int expectedMainHeight,
        int expectedImageEditorWidth,
        int expectedImageEditorHeight,
        int expectedRecordingSaveWidth,
        int expectedRecordingSaveHeight,
        int expectedRecordingSaveProgressWidth,
        int expectedRecordingSaveProgressHeight)
    {
        var workArea = new WindowWorkArea(workAreaWidth, workAreaHeight);

        Assert.Equal(
            new WindowPixelSize(expectedMainWidth, expectedMainHeight),
            AdaptiveWindowSizeCalculator.CalculateMainWindowSize(workArea));
        Assert.Equal(
            new WindowPixelSize(expectedImageEditorWidth, expectedImageEditorHeight),
            AdaptiveWindowSizeCalculator.CalculateImageEditorWindowSize(workArea));
        Assert.Equal(
            new WindowPixelSize(expectedRecordingSaveWidth, expectedRecordingSaveHeight),
            AdaptiveWindowSizeCalculator.CalculateRecordingSaveWindowSize(workArea));
        Assert.Equal(
            new WindowPixelSize(expectedRecordingSaveProgressWidth, expectedRecordingSaveProgressHeight),
            AdaptiveWindowSizeCalculator.CalculateRecordingSaveProgressWindowSize(workArea));
    }

    [Fact]
    public void Image_Editor_Size_Prioritizes_Work_Area_Maximum_When_Maximum_Is_Smaller_Than_Minimum()
    {
        var size = AdaptiveWindowSizeCalculator.CalculateImageEditorWindowSize(new WindowWorkArea(1024, 720));

        Assert.Equal(new WindowPixelSize(944, 640), size);
    }

    [Theory]
    [InlineData(0, 1080)]
    [InlineData(1920, 0)]
    [InlineData(-1, 1080)]
    [InlineData(1920, -1)]
    public void WindowWorkArea_Rejects_NonPositive_Dimensions(int width, int height)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WindowWorkArea(width, height));
    }

    [Theory]
    [InlineData(0, 435)]
    [InlineData(540, 0)]
    [InlineData(-1, 435)]
    [InlineData(540, -1)]
    public void WindowPixelSize_Rejects_NonPositive_Dimensions(int width, int height)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WindowPixelSize(width, height));
    }
}
