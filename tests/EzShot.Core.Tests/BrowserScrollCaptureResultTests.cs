using EzShot.App.Services;

namespace EzShot.Core.Tests;

public sealed class BrowserScrollCaptureResultTests
{
    // 기존 생성자는 추정 없이 정상 완료와 수집 중단의 구분을 유지합니다.
    [Fact]
    public void Existing_Constructors_Preserve_Completion_And_Truncation()
    {
        var complete = new BrowserScrollCaptureResult([1], 2, 900);
        var stopped = new BrowserScrollCaptureResult([1], 2, 900, "SC-INPUT");
        Assert.False(complete.IsPartial);
        Assert.False(complete.IsTruncated);
        Assert.False(complete.HasEstimatedJoins);
        Assert.Equal(0, stopped.EstimatedJoinCount);
        Assert.True(stopped.IsPartial);
        Assert.True(stopped.IsTruncated);
        Assert.False(stopped.HasEstimatedJoins);
    }

    // 추정 연결은 수집 중단 여부와 독립적으로 부분 품질 상태를 설정합니다.
    [Theory]
    [InlineData(null, false)]
    [InlineData("SC-INPUT", true)]
    public void Estimated_Joins_Are_Independent_Of_Truncation(string? stopReason, bool truncated)
    {
        var result = new BrowserScrollCaptureResult([1], 3, 1600, stopReason, 2);
        Assert.True(result.IsPartial);
        Assert.True(result.HasEstimatedJoins);
        Assert.Equal(2, result.EstimatedJoinCount);
        Assert.Equal(truncated, result.IsTruncated);
        Assert.Equal(stopReason, result.StopReason);
    }

    // 음수 추정 연결 수는 유효하지 않은 결과로 거부합니다.
    [Fact]
    public void Negative_Estimated_Join_Count_Is_Rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BrowserScrollCaptureResult([1], 2, 900, null, -1));
    }
}
