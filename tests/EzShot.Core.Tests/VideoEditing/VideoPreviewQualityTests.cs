using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPreviewQualityTests
{
    // 4K 원본의 각 축에 분모를 적용하며 1배에서는 원본 픽셀을 그대로 유지합니다.
    [Theory]
    [InlineData(1, 3840, 2160)]
    [InlineData(2, 1920, 1080)]
    [InlineData(4, 960, 540)]
    [InlineData(8, 480, 270)]
    public void FourQualityLevelsHaveExactDimensions(int divisor, int width, int height) =>
        Assert.Equal((width, height), VideoPreviewQuality.GetDimensions(3840, 2160, divisor));

    // 홀수·세로 크기는 짝수로 내리되 한 축 두 픽셀 미만의 보정만 허용합니다.
    [Theory]
    [InlineData(1081, 1921)]
    [InlineData(319, 241)]
    public void PortraitAndOddDimensionsKeepBoundedRounding(double width, double height)
    {
        foreach (var divisor in new[] { 1, 2, 4, 8 })
        {
            var actual = VideoPreviewQuality.GetDimensions(width, height, divisor);
            Assert.InRange(width / divisor - actual.Width, 0, 1.999999);
            Assert.InRange(height / divisor - actual.Height, 0, 1.999999);
            Assert.Equal(0, actual.Width % 2);
            Assert.Equal(0, actual.Height % 2);
        }
    }

    // 너무 작은 크기는 최소 버퍼로 만들고 지원하지 않는 분모는 명시적으로 거절합니다.
    [Fact]
    public void SmallAndUnsupportedInputsAreHandled()
    {
        Assert.Equal((2, 2), VideoPreviewQuality.GetDimensions(1, 1, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => VideoPreviewQuality.GetDimensions(1920, 1080, 3));
        Assert.Equal(2, VideoPreviewQuality.Normalize(0));
        Assert.Equal(8, VideoPreviewQuality.Normalize(8));
    }

    // 유효하지 않거나 메모리 예산을 넘는 요청은 축소한 척하지 않고 거절합니다.
    [Theory]
    [InlineData(double.NaN, 100)]
    [InlineData(100, double.PositiveInfinity)]
    [InlineData(0, 100)]
    [InlineData(100000, 100000)]
    public void InvalidBuffersAreRejected(double width, double height) =>
        Assert.Throws<ArgumentException>(() => VideoPreviewQuality.GetDimensions(width, height, 1));
}
