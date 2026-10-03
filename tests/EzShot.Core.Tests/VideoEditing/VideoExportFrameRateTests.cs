using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoExportFrameRateTests
{
    // 직접 입력한 소수 FPS와 기존 방송용 유리수 FPS를 서로 혼동하지 않습니다.
    [Fact]
    public void PreservesOriginalRationalAndAcceptsDecimalInput()
    {
        Assert.Equal(new(30000, 1001), VideoExportFrameRate.FromInput(30000d / 1001, 30000, 1001));
        Assert.Equal(new(2997, 100), VideoExportFrameRate.FromInput(29.97, 30000, 1001));
        Assert.Equal(new(2997, 125), VideoExportFrameRate.FromInput(23.976, 30, 1));
        Assert.Equal(new(48, 1), VideoExportFrameRate.FromInput(48, 30, 1));
    }

    // 비정상 값과 지원 정밀도 밖 입력은 임의 보정하지 않습니다.
    [Theory]
    [InlineData(0)]
    [InlineData(241)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(23.9761)]
    public void RejectsInvalidInput(double value) =>
        Assert.Throws<ArgumentException>(() => VideoExportFrameRate.FromInput(value, 30, 1));
}
