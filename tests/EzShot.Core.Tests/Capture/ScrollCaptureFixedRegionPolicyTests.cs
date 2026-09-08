using EzShot.Core.Capture;

namespace EzShot.Core.Tests.Capture;

public sealed class ScrollCaptureFixedRegionPolicyTests
{
    // 어떤 화면에도 없는 가려진 행을 빈 공간이나 추측한 픽셀로 합성하지 않습니다.
    [Fact]
    public void Missing_Body_Rows_Are_Reported_Before_Composition()
    {
        var failure = Assert.Throws<InvalidOperationException>(() =>
            ScrollCaptureFixedRegionPolicy.CreateStitchSegments(256, [50], [80, 0]));
        Assert.Contains("30px", failure.Message);
    }

    // 실제 경계 밖의 하단 또는 겹침 값으로 원본 범위를 벗어나 복사하지 않습니다.
    [Theory]
    [InlineData(-1, 128)]
    [InlineData(256, 128)]
    [InlineData(0, -1)]
    [InlineData(0, 256)]
    public void Invalid_Bounds_Are_Rejected(int bottom, int overlap)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ScrollCaptureFixedRegionPolicy.CreateStitchSegments(256, [overlap], [bottom, 0]));
    }
}
