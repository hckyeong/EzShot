using EzShot.App.Services;

namespace EzShot.ScrollTarget.Tests;

public sealed class ScrollCaptureResolverWorkerTests
{
    // 느린 네이티브 호출 중에는 최신 대기 요청 하나만 실행하고 중간 위치는 폐기합니다.
    [Fact]
    public async Task WorkerRunsOneOperationAndOnlyLatestPendingRequest()
    {
        var worker = new ScrollCaptureResolverWorker();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var obsoleteRan = false;
        var active = worker.Enqueue(_ =>
        {
            Assert.Equal(ApartmentState.MTA, Thread.CurrentThread.GetApartmentState());
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
            return new(null, "첫 요청");
        }, CancellationToken.None);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            var obsolete = worker.Enqueue(_ => { obsoleteRan = true; return new(null, "중간 요청"); }, CancellationToken.None);
            var latest = worker.Enqueue(_ => new(null, "최신 요청"), CancellationToken.None);
            Assert.False(latest.IsCompleted);
            Assert.Contains("대체", (await obsolete.WaitAsync(TimeSpan.FromSeconds(5))).FailureReason);
            release.Set();
            Assert.Contains("대체", (await active.WaitAsync(TimeSpan.FromSeconds(5))).FailureReason);
            Assert.Equal("최신 요청", (await latest.WaitAsync(TimeSpan.FromSeconds(5))).FailureReason);
            Assert.False(obsoleteRan);
        }
        finally
        {
            release.Set();
        }
    }

    // 호출자 취소가 반환되더라도 실제 호출이 끝나기 전에는 다음 COM 작업을 시작하지 않습니다.
    [Fact]
    public async Task CallerCancellationDoesNotStartAnotherNativeCall()
    {
        var worker = new ScrollCaptureResolverWorker();
        using var cancellation = new CancellationTokenSource();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var nextEntered = new ManualResetEventSlim();
        var active = worker.Enqueue(_ =>
        {
            entered.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
            return new(null, "호출 종료");
        }, cancellation.Token);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => active);
            var next = worker.Enqueue(_ => { nextEntered.Set(); return new(null, "다음 요청"); }, CancellationToken.None);
            Assert.False(nextEntered.Wait(TimeSpan.FromMilliseconds(100)));
            release.Set();
            Assert.Equal("다음 요청", (await next.WaitAsync(TimeSpan.FromSeconds(5))).FailureReason);
        }
        finally
        {
            release.Set();
        }
    }
}
