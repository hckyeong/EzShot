using EzShot.App.Services;
using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPreviewCacheSnapshotTests
{
    // 완성 프레임만 정렬·병합하며 한 프레임 구멍과 분수 프레임률의 시간 경계를 보존합니다.
    [Fact]
    public async Task SnapshotMergesOnlyCompletedAdjacentFramesWithoutTouchingUsage()
    {
        var budget = new VideoPreviewMemoryBudget(256);
        using var cache = new VideoPreviewFrameCache(budget);
        var project = Project();
        project = new(project.ProjectId, project.SchemaVersion,
            project.Settings with { FrameRateNumerator = 60000, FrameRateDenominator = 1001 },
            project.Clips, project.Playhead, project.PixelsPerSecond, project.Tracks, project.Placements);
        var plan = Plan(project);
        cache.ApplyPlan(plan);
        var initial = cache.GetSnapshot(-1)!;
        var pending = (await cache.RentAsync(16, false, CancellationToken.None))!;
        Assert.Null(cache.GetSnapshot(initial.Revision));
        foreach (var frame in new long[] { 5, 1, 4, 0 }) await Publish(cache, plan, frame);
        var bytes = budget.UsedBytes;
        var snapshot = cache.GetSnapshot(initial.Revision)!;
        Assert.Same(plan, snapshot.Plan);
        Assert.Equal(new[] { new VideoPreviewCachedRange(plan.PositionAt(0), plan.PositionAt(2)),
            new VideoPreviewCachedRange(plan.PositionAt(4), plan.PositionAt(6)) }, snapshot.Ranges);
        Assert.Equal(bytes, budget.UsedBytes);
        Assert.Equal(0, cache.Hits); Assert.Equal(0, cache.Misses);
        Assert.Null(cache.GetSnapshot(snapshot.Revision));
        using (cache.TryAcquire(plan.GetKey(0))) { }
        await Publish(cache, plan, 0);
        Assert.Null(cache.GetSnapshot(snapshot.Revision));
        cache.Return(pending);
    }

    // 시간창 밖 퇴거와 메모리 압력이 반영되며 이전 스냅샷은 이후에도 변하지 않습니다.
    [Fact]
    public async Task SnapshotTracksTrimmingAndPressureWithoutMutatingEarlierSnapshot()
    {
        var budget = new VideoPreviewMemoryBudget(48);
        using var cache = new VideoPreviewFrameCache(budget);
        var plan = Plan(Project()); cache.ApplyPlan(plan);
        foreach (var frame in new long[] { 0, 1, 2 }) await Publish(cache, plan, frame);
        var before = cache.GetSnapshot(-1)!;
        cache.SetWindow(new(1, 2, 1)); cache.TrimOutsideWindow();
        var trimmed = cache.GetSnapshot(before.Revision)!;
        Assert.Equal(new[] { new VideoPreviewCachedRange(plan.PositionAt(1), plan.PositionAt(2)) }, trimmed.Ranges);
        Assert.Equal(plan.PositionAt(3), before.Ranges.Single().End);
        using var other = new VideoPreviewFrameCache(budget);
        var large = (await other.RentAsync(48, false, CancellationToken.None))!;
        Assert.Empty(cache.GetSnapshot(trimmed.Revision)!.Ranges);
        other.Return(large);
    }

    // 편집 변경은 영향 구간만 지우고 화질 변경·정리·종료는 남은 녹색 구간을 모두 없앱니다.
    [Fact]
    public async Task SnapshotInvalidatesEditedSegmentsAndRejectsOldRenderResults()
    {
        using var cache = new VideoPreviewFrameCache(new VideoPreviewMemoryBudget(256));
        var project = Project(); var plan = Plan(project); cache.ApplyPlan(plan);
        foreach (var frame in new long[] { 0, 40, 80 }) await Publish(cache, plan, frame);
        var added = project.Clips[0] with { Id = Guid.NewGuid(), Start = TimeSpan.FromSeconds(1), SourceOut = TimeSpan.FromSeconds(1) };
        var edited = new VideoTimelineProject(project.ProjectId, project.SchemaVersion, project.Settings,
            [.. project.Clips, added], TimeSpan.Zero, 80, project.Tracks, project.Placements);
        var changed = Plan(edited); cache.ApplyPlan(changed);
        var snapshot = cache.GetSnapshot(-1)!;
        Assert.Equal(new[] { new VideoPreviewCachedRange(plan.PositionAt(0), plan.PositionAt(1)),
            new VideoPreviewCachedRange(plan.PositionAt(80), plan.PositionAt(81)) }, snapshot.Ranges);
        await Publish(cache, plan, 40);
        Assert.Null(cache.GetSnapshot(snapshot.Revision));
        var quality = new VideoPreviewRenderPlan(edited, 1, 1, 2, Versions(edited));
        cache.ApplyPlan(quality);
        var replaced = cache.GetSnapshot(snapshot.Revision)!;
        Assert.Same(quality, replaced.Plan); Assert.Empty(replaced.Ranges);
        await Publish(cache, quality, 0);
        cache.Clear();
        Assert.Null(cache.GetSnapshot(-1)!.Plan); Assert.Empty(cache.GetSnapshot(-1)!.Ranges);
        cache.ApplyPlan(plan); await Publish(cache, plan, 0);
        cache.Dispose();
        Assert.Null(cache.GetSnapshot(-1)!.Plan); Assert.Empty(cache.GetSnapshot(-1)!.Ranges);
    }

    // 작은 실제 배열을 완성 프레임으로 등록하고 읽기 임대를 반환합니다.
    private static async Task Publish(VideoPreviewFrameCache cache, VideoPreviewRenderPlan plan, long frame)
    {
        var buffer = (await cache.RentAsync((int)plan.Profile.FrameBytes, false, CancellationToken.None))!;
        cache.Publish(plan.GetKey(frame), buffer).Dispose();
    }

    // 캐시 시간 범위를 비교할 네 초 길이의 프로젝트를 만듭니다.
    private static VideoTimelineProject Project() => VideoTimelineTestProject.Sequential(new(2, 2),
        [new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(4))]);

    // 원본 파일 상태를 고정한 렌더 계획을 만듭니다.
    private static VideoPreviewRenderPlan Plan(VideoTimelineProject project) => new(project, 2, 2, 1, Versions(project));

    // 시험에 사용하는 원본 버전 식별자를 구성합니다.
    private static IReadOnlyDictionary<Guid, string> Versions(VideoTimelineProject project) =>
        project.Clips.Select(c => c.AssetId).Distinct().ToDictionary(id => id, _ => "원본");
}
