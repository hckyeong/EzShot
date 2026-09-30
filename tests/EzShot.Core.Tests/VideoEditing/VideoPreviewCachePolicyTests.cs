using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPreviewCachePolicyTests
{
    // 현재 프레임 외 용량을 앞쪽 75퍼센트와 뒤쪽 25퍼센트로 배분한다.
    [Fact]
    public void WindowUsesActualBytesAndReservation()
    {
        var window = new VideoPreviewCachePolicy(1000).GetWindow(50, 100, 100, 100);
        Assert.Equal(new VideoPreviewCacheWindow(48, 57, 9), window);
    }

    // 시작과 끝에서는 남는 용량을 유효한 구간으로 이동한다.
    [Theory]
    [InlineData(0, 0, 9)]
    [InlineData(99, 91, 100)]
    public void WindowStaysInsideTimeline(long current, long start, long end)
    {
        Assert.Equal(new VideoPreviewCacheWindow(start, end, 9), new VideoPreviewCachePolicy(900).GetWindow(current, 100, 100));
    }

    // 예약 및 가용 메모리 부족과 극대 프레임에서는 후보 할당을 중지한다.
    [Fact]
    public void InsufficientMemoryProducesEmptyWindow()
    {
        var policy = new VideoPreviewCachePolicy();
        Assert.Equal(0, policy.GetWindow(0, 100, 100, long.MaxValue).Capacity);
        Assert.Equal(0, policy.GetWindow(0, 100, 100, availableMemoryBytes: 99).Capacity);
        Assert.Equal(0, policy.GetWindow(0, 100, long.MaxValue).Capacity);
        Assert.Equal(128, policy.MaximumPendingRequests);
    }

    // 긴 타임라인의 마지막 프레임에서도 정수 덧셈이 넘치지 않는다.
    [Fact]
    public void ExtremeTimelineDoesNotOverflow()
    {
        var window = new VideoPreviewCachePolicy(long.MaxValue).GetWindow(long.MaxValue - 1, long.MaxValue, 4);
        Assert.Equal(long.MaxValue, window.EndFrameExclusive);
        Assert.True(window.Contains(long.MaxValue - 1));
    }
}
