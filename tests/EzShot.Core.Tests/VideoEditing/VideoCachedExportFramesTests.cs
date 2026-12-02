using EzShot.App.Services;
using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoCachedExportFramesTests
{
    // 네이티브 캐시 적중은 재렌더하지 않고 누락 프레임만 채워 다음 출력에서도 재사용합니다.
    [Fact]
    public async Task ReusesExactFramesAndRendersOnlyMisses()
    {
        var plan = CreatePlan();
        using var budget = new VideoPreviewMemoryBudget(1024 * 1024);
        using var cache = new VideoPreviewFrameCache(budget);
        cache.ApplyPlan(plan);
        foreach (var index in new long[] { 0, 2 })
        {
            var buffer = (await cache.RentAsync(checked((int)plan.Profile.FrameBytes), false, default))!;
            buffer.Bytes.GetSpan().Fill((byte)(index + 1));
            using var frame = cache.Publish(plan.GetKey(index), buffer);
        }
        var calls = new List<long>();
        var source = new VideoCachedExportFrames(plan, cache, (time, bytes, _) =>
        {
            var index = plan.FrameIndex(time); calls.Add(index); bytes.Span.Fill((byte)(index + 1));
            return Task.CompletedTask;
        });
        using var output = new MemoryStream();
        for (long i = 0; i < plan.TotalFrames; i++) await source.WriteFrameAsync(i, output, default);
        Assert.Equal(new long[] { 1, 3, 4 }, calls);
        Assert.Equal(2, source.ReusedFrames);
        Assert.Equal(3, source.RenderedFrames);
        var pixels = output.ToArray();
        for (var i = 0; i < 5; i++) Assert.All(pixels.Skip(i * 64).Take(64), value => Assert.Equal((byte)(i + 1), value));
        for (long i = 0; i < plan.TotalFrames; i++) await source.WriteFrameAsync(i, Stream.Null, default);
        Assert.Equal(7, source.ReusedFrames);
        Assert.Equal(3, source.RenderedFrames);
        cache.Dispose();
        await cache.Completion;
        Assert.Equal(0, budget.UsedBytes);
    }

    // 다른 화질 또는 편집본의 네이티브 캐시를 이전 출력 계획으로 읽지 않습니다.
    [Fact]
    public async Task ChangedPlanNeverSuppliesDifferentPixels()
    {
        var plan = CreatePlan();
        using var budget = new VideoPreviewMemoryBudget(1024 * 1024);
        using var cache = new VideoPreviewFrameCache(budget);
        cache.ApplyPlan(plan);
        var buffer = (await cache.RentAsync(64, false, default))!;
        buffer.Bytes.GetSpan().Fill(99);
        using (cache.Publish(plan.GetKey(0), buffer)) { }
        var other = CreatePlan();
        cache.ApplyPlan(other);
        var source = new VideoCachedExportFrames(other, cache, (_, bytes, _) => { bytes.Span.Fill(7); return Task.CompletedTask; });
        using var output = new MemoryStream();
        await source.WriteFrameAsync(0, output, default);
        Assert.Equal(0, source.ReusedFrames);
        Assert.All(output.ToArray(), value => Assert.Equal((byte)7, value));
    }

    // 렌더 중 취소돼도 필수 버퍼가 남지 않고 창 종료 시 예산이 전부 반환됩니다.
    [Fact]
    public async Task CancellationReturnsOwnedBuffer()
    {
        var plan = CreatePlan();
        using var budget = new VideoPreviewMemoryBudget(1024 * 1024);
        using var cache = new VideoPreviewFrameCache(budget);
        cache.ApplyPlan(plan);
        using var cancellation = new CancellationTokenSource();
        var source = new VideoCachedExportFrames(plan, cache, (_, _, token) =>
        { cancellation.Cancel(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.WriteFrameAsync(0, Stream.Null, cancellation.Token));
        cache.Dispose();
        await cache.Completion;
        Assert.Equal(0, budget.UsedBytes);
    }

    // 1초·5프레임의 작은 표본으로 실제 바이트 순서와 임대 수명을 검사합니다.
    private static VideoPreviewRenderPlan CreatePlan()
    {
        var project = VideoTimelineTestProject.Sequential(new(4, 4, 5),
            [new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(1))]);
        return new(project, 4, 4, 1, project.Clips.ToDictionary(c => c.AssetId, _ => "검사 원본 버전"));
    }
}
