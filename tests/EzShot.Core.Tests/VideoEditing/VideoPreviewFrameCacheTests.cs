using EzShot.App.Services;
using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPreviewFrameCacheTests
{
    // 같은 프레임 번호의 과거 버퍼를 먼저 회수해도 현재 완성 인덱스와 임대는 유지합니다.
    [Fact]
    public async Task PrefetchReclaimsHistoricalProtectedFrameBeforeCurrentFrame()
    {
        using var budget = new VideoPreviewMemoryBudget(64);
        using var cache = new VideoPreviewFrameCache(budget);
        var project = Project(); var old = Plan(project); cache.ApplyPlan(old);
        cache.SetWindow(new(0, 100, 100));
        cache.Publish(old.GetKey(0), (await cache.RentAsync(16, false, default))!).Dispose();
        var current = Plan(project, "새 원본"); cache.ApplyPlan(current);
        cache.Publish(current.GetKey(0), (await cache.RentAsync(16, false, default))!).Dispose();
        Assert.True(cache.TryReclaimForPrefetch(16));
        Assert.Equal(1, cache.Count);
        Assert.True(cache.Contains(current.GetKey(0)));
        Assert.Equal(1, cache.NextMissingFrame(0, 1));
        Assert.Null(cache.TryAcquire(old.GetKey(0)));
    }

    // 프로필 왕복과 빈 프로젝트 복원은 같은 배열을 다시 활성화하고 원본 삭제만 영구 제거합니다.
    [Fact]
    public async Task ProfileUndoAndDeactivateReuseSameBufferUntilSourceInvalidation()
    {
        using var budget = new VideoPreviewMemoryBudget(128);
        using var cache = new VideoPreviewFrameCache(budget);
        var project = Project(); var plan = Plan(project); cache.ApplyPlan(plan);
        var buffer = (await cache.RentAsync(16, false, CancellationToken.None))!;
        cache.Publish(plan.GetKey(0), buffer).Dispose();
        var other = new VideoPreviewRenderPlan(project, 1, 1, 2,
            project.Clips.ToDictionary(c => c.AssetId, _ => "원본"));
        cache.ApplyPlan(other);
        Assert.Equal(0, cache.IndexPageCount);
        Assert.Equal(16, budget.UsedBytes);
        cache.Deactivate();
        Assert.Empty(cache.GetSnapshot(-1)!.Ranges);
        cache.ApplyPlan(plan);
        using var reused = cache.TryAcquire(plan.GetKey(0));
        Assert.NotNull(reused);
        Assert.Same(buffer.Bytes, reused!.Buffer);
        cache.InvalidateSource(project.Clips[0].AssetId);
        Assert.False(cache.Contains(plan.GetKey(0)));
        Assert.Equal(16, budget.UsedBytes);
        reused.Dispose();
    }

    // 실제 희소 페이지 한도에서는 선행 렌더만 쉬고 필수 프레임 임대와 종료 반환은 계속됩니다.
    [Fact]
    public async Task SparseMetadataLimitStopsPrefetchButStillSuppliesRequiredLease()
    {
        using var budget = new VideoPreviewMemoryBudget(4L * (VideoPreviewFrameCache.MaximumIndexPages + 16));
        using var cache = new VideoPreviewFrameCache(budget);
        var project = VideoTimelineTestProject.Sequential(new(1, 1),
            [new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromDays(30))]);
        var plan = new VideoPreviewRenderPlan(project, 1, 1, 1,
            project.Clips.ToDictionary(clip => clip.AssetId, _ => "원본"));
        cache.ApplyPlan(plan);
        for (var page = 0; page < VideoPreviewFrameCache.MaximumIndexPages; page++)
            cache.Publish(plan.GetKey(page * 4096L), (await cache.RentAsync(4, false, CancellationToken.None))!).Dispose();
        Assert.False(cache.HasMetadataCapacity);
        Assert.Equal(VideoPreviewFrameCache.MaximumIndexPages, cache.IndexPageCount);
        Assert.Equal(8L * 1024 * 1024, cache.IndexBytes);
        Assert.Equal(64 * 1024, budget.UsedBytes);
        var calls = System.Threading.Channels.Channel.CreateUnbounded<long>();
        // 작은 픽셀만 채우고 실제 렌더 요청이 있었는지 기록합니다.
        Task Render(TimeSpan position, Memory<byte> pixels, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            pixels.Span[0] = 91;
            calls.Writer.TryWrite(plan.FrameIndex(position));
            return Task.CompletedTask;
        }
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, Render);
        coordinator.SetPosition(plan.PositionAt(1));
        using (var quiet = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => calls.Reader.ReadAsync(quiet.Token).AsTask());
        using var lease = await coordinator.GetFrameAsync(plan.PositionAt(1), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, await calls.Reader.ReadAsync());
        Assert.Equal(91, lease.Pixels.Span[0]);
        Assert.False(cache.Contains(plan.GetKey(1)));
        Assert.Equal(VideoPreviewFrameCache.MaximumIndexPages, cache.Count);
        using (var quiet = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => calls.Reader.ReadAsync(quiet.Token).AsTask());
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        lease.Dispose(); cache.Dispose();
        await cache.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(0, budget.UsedBytes);
        Assert.Equal(0, cache.IndexBytes);
    }

    // 같은 키의 조회와 복제 임대는 배열을 복사하지 않고 각각 독립적으로 반환된다.
    [Fact]
    public async Task AcquiredAndDuplicatedLeasesShareBytesWithIndependentLifetimes()
    {
        var budget = new VideoPreviewMemoryBudget(64);
        using var cache = new VideoPreviewFrameCache(budget);
        var plan = Plan(Project()); cache.ApplyPlan(plan);
        var buffer = (await cache.RentAsync(16, false, CancellationToken.None))!;
        buffer.Bytes[0] = 73;
        var first = cache.Publish(plan.GetKey(0), buffer);
        var duplicate = first.Duplicate();
        var acquired = cache.TryAcquire(plan.GetKey(0))!;
        Assert.Same(buffer.Bytes, first.Buffer);
        Assert.Same(first.Buffer, duplicate.Buffer);
        Assert.Same(first.Buffer, acquired.Buffer);
        first.Dispose(); first.Dispose();
        Assert.Equal(73, duplicate.Pixels.Span[0]);
        duplicate.Dispose();
        cache.Dispose();
        Assert.Equal(16, budget.UsedBytes);
        Assert.False(cache.Completion.IsCompleted);
        Assert.Equal(73, acquired.Pixels.Span[0]);
        acquired.Dispose(); acquired.Dispose();
        Assert.Equal(0, budget.UsedBytes);
        Assert.True(cache.Completion.IsCompletedSuccessfully);
    }

    // 무효화된 사용 중 배열은 마지막 임대가 끝나기 전까지 렌더에 재사용되지 않는다.
    [Fact]
    public async Task InvalidatedPinnedBufferCannotBeReused()
    {
        var budget = new VideoPreviewMemoryBudget(64);
        using var cache = new VideoPreviewFrameCache(budget);
        var project = Project(); var plan = Plan(project); cache.ApplyPlan(plan);
        var original = (await cache.RentAsync(16, false, CancellationToken.None))!;
        original.Bytes[0] = 42;
        using var held = cache.Publish(plan.GetKey(0), original);
        cache.ApplyPlan(Plan(project, "새 원본"));
        Assert.False(cache.Contains(plan.GetKey(0)));
        var next = (await cache.RentAsync(16, false, CancellationToken.None))!;
        Assert.NotSame(held.Buffer, next.Bytes);
        next.Bytes[0] = 99;
        Assert.Equal(42, held.Pixels.Span[0]);
        cache.Return(next);
    }

    // 중간 구간에만 추가한 클립은 앞뒤 캐시를 보존하고 겹친 구간만 제거한다.
    [Fact]
    public async Task ApplyingChangedPlanPreservesUnaffectedSegments()
    {
        var budget = new VideoPreviewMemoryBudget(128);
        using var cache = new VideoPreviewFrameCache(budget);
        var project = Project(); var before = Plan(project); cache.ApplyPlan(before);
        foreach (var frame in new long[] { 0, 40, 80 })
        {
            var buffer = (await cache.RentAsync(16, false, CancellationToken.None))!;
            cache.Publish(before.GetKey(frame), buffer).Dispose();
        }
        var added = project.Clips[0] with { Id = Guid.NewGuid(), Start = TimeSpan.FromSeconds(1), SourceOut = TimeSpan.FromSeconds(1) };
        var changed = new VideoTimelineProject(project.ProjectId, project.SchemaVersion, project.Settings,
            [.. project.Clips, added], TimeSpan.Zero, 80, project.Tracks, project.Placements);
        cache.ApplyPlan(Plan(changed));
        Assert.True(cache.Contains(before.GetKey(0)));
        Assert.False(cache.Contains(before.GetKey(40)));
        Assert.True(cache.Contains(before.GetKey(80)));
        Assert.Equal(48, budget.UsedBytes);
        cache.ApplyPlan(before);
        Assert.True(cache.Contains(before.GetKey(40)));
    }

    // 유휴 풀도 실제 예산을 점유하며 풀 상한과 캐시 종료 시 예약이 반환된다.
    [Fact]
    public async Task PoolCountsAgainstBudgetAndDiscardsExcessBuffers()
    {
        var budget = new VideoPreviewMemoryBudget(128);
        using var cache = new VideoPreviewFrameCache(budget);
        cache.ApplyPlan(Plan(Project()));
        var first = (await cache.RentAsync(16, false, CancellationToken.None))!;
        var second = (await cache.RentAsync(16, false, CancellationToken.None))!;
        var third = (await cache.RentAsync(16, false, CancellationToken.None))!;
        cache.Return(first); cache.Return(second); cache.Return(third);
        Assert.Equal(32, budget.UsedBytes);
        var reused = (await cache.RentAsync(16, false, CancellationToken.None))!;
        Assert.Same(second.Bytes, reused.Bytes);
        Assert.Equal(32, budget.UsedBytes);
        cache.Return(reused);
        cache.Dispose(); cache.Dispose();
        Assert.Equal(0, budget.UsedBytes);
        Assert.Equal(48, budget.PeakBytes);
    }

    // 가득 찬 예산을 기다리는 예약은 취소되며 기존 예약 사용량을 변경하지 않는다.
    [Fact]
    public async Task WaitingReservationCanBeCancelledWithoutLeaking()
    {
        var budget = new VideoPreviewMemoryBudget(16);
        using var occupied = await budget.ReserveAsync(16, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var waiting = budget.ReserveAsync(1, cancellation.Token);
        Assert.False(waiting.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(16, budget.UsedBytes);
        occupied.Dispose(); occupied.Dispose();
        Assert.Equal(0, budget.UsedBytes);
    }

    // 한 창의 필수 예약이 다른 창의 미사용 프레임을 회수해 공유 예산 안에서 진행된다.
    [Fact]
    public async Task SharedPressureReclaimsAnotherCachesUnusedFrame()
    {
        var budget = new VideoPreviewMemoryBudget(16);
        using var first = new VideoPreviewFrameCache(budget);
        using var second = new VideoPreviewFrameCache(budget);
        var plan = Plan(Project()); first.ApplyPlan(plan); second.ApplyPlan(plan);
        var buffer = (await first.RentAsync(16, false, CancellationToken.None))!;
        first.Publish(plan.GetKey(0), buffer).Dispose();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var next = (await second.RentAsync(16, false, timeout.Token))!;
        Assert.False(first.Contains(plan.GetKey(0)));
        Assert.Equal(16, budget.UsedBytes);
        second.Return(next);
    }

    // 다른 창이 사용 중인 임대는 강제 반환하지 않고 마지막 반환 신호를 기다린다.
    [Fact]
    public async Task SharedPressureWaitsForPinnedLeaseRelease()
    {
        var budget = new VideoPreviewMemoryBudget(16);
        using var first = new VideoPreviewFrameCache(budget);
        using var second = new VideoPreviewFrameCache(budget);
        var plan = Plan(Project()); first.ApplyPlan(plan); second.ApplyPlan(plan);
        var buffer = (await first.RentAsync(16, false, CancellationToken.None))!;
        var held = first.Publish(plan.GetKey(0), buffer);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var waiting = second.RentAsync(16, false, timeout.Token);
        Assert.False(waiting.IsCompleted);
        first.Dispose();
        Assert.False(waiting.IsCompleted);
        held.Dispose();
        var next = (await waiting)!;
        Assert.Equal(16, budget.UsedBytes);
        second.Return(next);
        second.Dispose();
        Assert.Equal(0, budget.UsedBytes);
    }

    // 유효 캐시의 마지막 임대 반환도 대기 예약에 회수 가능 상태 변화를 알린다.
    [Fact]
    public async Task SharedPressureWakesWhenRetainedFrameBecomesEvictable()
    {
        var budget = new VideoPreviewMemoryBudget(16);
        using var first = new VideoPreviewFrameCache(budget);
        using var second = new VideoPreviewFrameCache(budget);
        var plan = Plan(Project()); first.ApplyPlan(plan); second.ApplyPlan(plan);
        var buffer = (await first.RentAsync(16, false, CancellationToken.None))!;
        var held = first.Publish(plan.GetKey(0), buffer);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var waiting = second.RentAsync(16, false, timeout.Token);
        Assert.False(waiting.IsCompleted);
        held.Dispose();
        var next = (await waiting)!;
        Assert.False(first.Contains(plan.GetKey(0)));
        Assert.Equal(16, budget.UsedBytes);
        second.Return(next);
    }

    // 재생 위치 이동만으로 완성 프레임이 삭제되지 않으며 128개 이상 누적됩니다.
    [Fact]
    public async Task MovingWindowPreservesAccumulatedFramesBeyond128()
    {
        using var cache = new VideoPreviewFrameCache(new VideoPreviewMemoryBudget(8192));
        var project = VideoTimelineTestProject.Sequential(new(2, 2),
            [new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(20))]);
        var plan = Plan(project); cache.ApplyPlan(plan);
        for (var frame = 0; frame < 300; frame++)
            cache.Publish(plan.GetKey(frame), (await cache.RentAsync(16, false, CancellationToken.None))!).Dispose();
        cache.SetWindow(new(250, 280, 250));
        Assert.Equal(300, cache.Count);
        Assert.Equal(300, cache.NextMissingFrame(0, 400));
        Assert.True(cache.Contains(plan.GetKey(0)));
        Assert.Equal(0, cache.Hits);
    }

    // 임대 반환 순서와 선행 등록은 실제 조회의 전역 사용 순서를 바꾸지 않습니다.
    [Fact]
    public async Task GlobalLruUsesActualAccessRatherThanReleaseOrder()
    {
        var budget = new VideoPreviewMemoryBudget(48);
        using var first = new VideoPreviewFrameCache(budget);
        using var second = new VideoPreviewFrameCache(budget);
        var plan = Plan(Project()); first.ApplyPlan(plan); second.ApplyPlan(plan);
        var a = first.Publish(plan.GetKey(0), (await first.RentAsync(16, false, CancellationToken.None))!);
        var b = second.Publish(plan.GetKey(1), (await second.RentAsync(16, false, CancellationToken.None))!);
        using (first.TryAcquire(plan.GetKey(0))) { }
        using (second.TryAcquire(plan.GetKey(1))) { }
        b.Dispose(); a.Dispose();
        second.Publish(plan.GetKey(2), (await second.RentAsync(16, false, CancellationToken.None))!).Dispose();
        using var next = (await first.RentAsync(16, false, CancellationToken.None))!;
        Assert.False(second.Contains(plan.GetKey(2)));
        Assert.True(first.Contains(plan.GetKey(0)));
        using var additional = (await first.RentAsync(16, false, CancellationToken.None))!;
        Assert.False(first.Contains(plan.GetKey(0)));
        Assert.True(second.Contains(plan.GetKey(1)));
    }

    // 선행 렌더 회수는 보호 구간과 사용 중 임대를 보존하고 바깥 항목만 제거합니다.
    [Fact]
    public async Task PrefetchReclamationPreservesProtectedAndPinnedFrames()
    {
        using var cache = new VideoPreviewFrameCache(new VideoPreviewMemoryBudget(64));
        var plan = Plan(Project()); cache.ApplyPlan(plan);
        cache.SetWindow(new(1, 2, 1));
        cache.Publish(plan.GetKey(0), (await cache.RentAsync(16, false, CancellationToken.None))!).Dispose();
        cache.Publish(plan.GetKey(1), (await cache.RentAsync(16, false, CancellationToken.None))!).Dispose();
        using var held = cache.Publish(plan.GetKey(2), (await cache.RentAsync(16, false, CancellationToken.None))!);
        Assert.False(cache.TryReclaimForPrefetch(16));
        Assert.False(cache.Contains(plan.GetKey(0)));
        Assert.True(cache.Contains(plan.GetKey(1)));
        Assert.True(cache.Contains(plan.GetKey(2)));
        Assert.Equal(16, held.Pixels.Length);
    }

    // 폐기된 임대 객체와 버퍼 객체를 보관해도 픽셀 배열이 회수될 수 있습니다.
    [Fact]
    public void DisposedOwnersDoNotRetainPixelArrays()
    {
        var owners = CreateDisposedOwners();
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Assert.False(owners.Pixels.IsAlive);
        GC.KeepAlive(owners.Buffer); GC.KeepAlive(owners.Lease);
    }

    // 별도 호출 경계에서 배열의 임시 참조를 제거한 뒤 폐기된 소유자를 반환합니다.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (VideoPreviewFrameCache.OwnedBuffer Buffer, VideoPreviewFrameLease Lease, WeakReference Pixels) CreateDisposedOwners()
    {
        using var cache = new VideoPreviewFrameCache(new VideoPreviewMemoryBudget(64));
        var plan = Plan(Project()); cache.ApplyPlan(plan);
        var buffer = cache.RentAsync(16, false, CancellationToken.None).GetAwaiter().GetResult()!;
        var lease = cache.Publish(plan.GetKey(0), buffer);
        var pixels = new WeakReference(buffer.Bytes);
        using (lease.Duplicate()) { }
        cache.Dispose(); lease.Dispose();
        return (buffer, lease, pixels);
    }

    // 작은 실제 배열로 검증할 합성 프로젝트를 생성한다.
    private static VideoTimelineProject Project() => VideoTimelineTestProject.Sequential(new(2, 2),
        [new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(4))]);

    // 시험 프로젝트의 파일 상태를 메모리상 버전으로 고정한다.
    private static VideoPreviewRenderPlan Plan(VideoTimelineProject project, string version = "원본") => new(project, 2, 2, 1,
        project.Clips.Select(c => c.AssetId).Distinct().ToDictionary(id => id, _ => version));
}
