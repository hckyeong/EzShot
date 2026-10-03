using System.Threading.Channels;
using EzShot.App.Services;
using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPreviewRenderCoordinatorTests
{
    // 초기 보류에서도 현재 화면은 대기 재생보다 먼저 공급하되 진행 중 재생은 취소하지 않는다.
    [Fact]
    public async Task CurrentFrameRunsBeforeQueuedPlaybackWithoutCancellingActivePlayback()
    {
        using var cache = new VideoPreviewFrameCache(new(80));
        var renderer = new ControlledRenderer(); var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync, startPaused: true);
        var playing = coordinator.GetFrameAsync(TimeSpan.Zero, CancellationToken.None);
        var active = await renderer.NextAsync();
        var queued = coordinator.GetFrameAsync(plan.PositionAt(1), CancellationToken.None);
        var current = coordinator.GetCurrentFrameAsync(plan.PositionAt(100), CancellationToken.None);
        Assert.False(active.Token.IsCancellationRequested);
        active.Finish.TrySetResult();
        using var playingLease = await playing.WaitAsync(TimeSpan.FromSeconds(3));
        var selected = await renderer.NextAsync();
        Assert.Equal(100, plan.FrameIndex(selected.Position));
        selected.Finish.TrySetResult();
        using var currentLease = await current.WaitAsync(TimeSpan.FromSeconds(3));
        var playback = await renderer.NextAsync();
        Assert.Equal(1, plan.FrameIndex(playback.Position));
        playback.Finish.TrySetResult();
        using var queuedLease = await queued.WaitAsync(TimeSpan.FromSeconds(3));
        using var quiet = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renderer.NextAsync(quiet.Token));
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 현재 화면이 다른 선택 렌더를 선점하면 취소된 버퍼를 반환하고 요청 프레임을 공급한다.
    [Fact]
    public async Task CurrentFramePreemptsActiveOptionalRender()
    {
        using var cache = new VideoPreviewFrameCache(new(80));
        var renderer = new ControlledRenderer(); var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync);
        coordinator.SetPosition(TimeSpan.Zero);
        var optional = await renderer.NextAsync();
        var requested = coordinator.GetCurrentFrameAsync(plan.PositionAt(100), CancellationToken.None);
        var current = await renderer.NextAsync();
        Assert.True(optional.Token.IsCancellationRequested);
        Assert.Equal(100, plan.FrameIndex(current.Position));
        current.Finish.TrySetResult();
        using var lease = await requested.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(cache.Budget.PeakBytes <= cache.Budget.LimitBytes);
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 같은 키의 현재 요청이 취소되어도 진행 중 재생 대기자와 공유 렌더는 유지한다.
    [Fact]
    public async Task CancellingCurrentFramePreservesSharedPlaybackWaiter()
    {
        using var cache = new VideoPreviewFrameCache(new(32));
        var renderer = new ControlledRenderer();
        using var coordinator = new VideoPreviewRenderCoordinator(Plan(), cache, renderer.RenderAsync, startPaused: true);
        using var cancellation = new CancellationTokenSource();
        var current = coordinator.GetCurrentFrameAsync(TimeSpan.Zero, cancellation.Token);
        var active = await renderer.NextAsync();
        var playback = coordinator.GetFrameAsync(TimeSpan.Zero, CancellationToken.None);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => current);
        Assert.False(active.Token.IsCancellationRequested);
        active.Finish.TrySetResult();
        using var lease = await playback.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, coordinator.RenderedFrames);
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 취소된 현재 우선순위를 제거하여 남은 같은 키 재생 요청을 일반 재생 순서로 낮춘다.
    [Fact]
    public async Task CancellingQueuedCurrentFrameDemotesSharedPlaybackRequest()
    {
        using var cache = new VideoPreviewFrameCache(new(80));
        var renderer = new ControlledRenderer(); var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync, startPaused: true);
        using var cancellation = new CancellationTokenSource();
        var playing = coordinator.GetFrameAsync(TimeSpan.Zero, CancellationToken.None);
        var active = await renderer.NextAsync();
        var far = coordinator.GetFrameAsync(plan.PositionAt(100), CancellationToken.None);
        var current = coordinator.GetCurrentFrameAsync(plan.PositionAt(100), cancellation.Token);
        var near = coordinator.GetFrameAsync(plan.PositionAt(1), CancellationToken.None);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => current);
        active.Finish.TrySetResult();
        using var playingLease = await playing.WaitAsync(TimeSpan.FromSeconds(3));
        var next = await renderer.NextAsync();
        Assert.Equal(1, plan.FrameIndex(next.Position));
        next.Finish.TrySetResult();
        using var nearLease = await near.WaitAsync(TimeSpan.FromSeconds(3));
        var remaining = await renderer.NextAsync();
        Assert.Equal(100, plan.FrameIndex(remaining.Position));
        remaining.Finish.TrySetResult();
        using var farLease = await far.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(3, coordinator.RenderedFrames);
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 초기 보류를 임대로 인계하면 중첩 임대가 모두 반환될 때까지 선택 렌더가 시작되지 않는다.
    [Fact]
    public async Task InitialAndNestedInteractionPausesResumeOnlyAfterLastRelease()
    {
        using var cache = new VideoPreviewFrameCache(new(80));
        var renderer = new ControlledRenderer();
        using var coordinator = new VideoPreviewRenderCoordinator(Plan(), cache, renderer.RenderAsync, startPaused: true);
        coordinator.SetPosition(TimeSpan.Zero);
        using var first = coordinator.AcquireInteractionPause();
        using var second = coordinator.AcquireInteractionPause();
        coordinator.ReleaseInitialInteractionPause();
        coordinator.ReleaseInitialInteractionPause();
        first.Dispose(); first.Dispose();
        using var quiet = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renderer.NextAsync(quiet.Token));
        second.Dispose();
        var resumed = await renderer.NextAsync();
        Assert.False(resumed.Token.IsCancellationRequested);
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 진행 중 선택 렌더는 조작 시작으로 취소되지만 보류 중 필수 현재 프레임은 공급된다.
    [Fact]
    public async Task InteractionPauseCancelsPrefetchAndAllowsMandatoryFrame()
    {
        using var cache = new VideoPreviewFrameCache(new(80));
        var renderer = new ControlledRenderer(); var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync);
        coordinator.SetPosition(TimeSpan.Zero);
        var optional = await renderer.NextAsync();
        using var pause = coordinator.AcquireInteractionPause();
        await coordinator.WaitForInteractionPauseAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(optional.Token.IsCancellationRequested);
        var requested = coordinator.GetFrameAsync(plan.PositionAt(20), CancellationToken.None);
        var mandatory = await renderer.NextAsync();
        Assert.Equal(20, plan.FrameIndex(mandatory.Position));
        mandatory.Finish.TrySetResult();
        using var lease = await requested.WaitAsync(TimeSpan.FromSeconds(3));
        using var quiet = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renderer.NextAsync(quiet.Token));
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 조작 시작 전에 필수 요청으로 승격된 선택 렌더는 취소하지 않는다.
    [Fact]
    public async Task InteractionPausePreservesAlreadyPromotedMandatoryFrame()
    {
        using var cache = new VideoPreviewFrameCache(new(80));
        var renderer = new ControlledRenderer();
        using var coordinator = new VideoPreviewRenderCoordinator(Plan(), cache, renderer.RenderAsync);
        coordinator.SetPosition(TimeSpan.Zero);
        var call = await renderer.NextAsync();
        var requested = coordinator.GetFrameAsync(TimeSpan.Zero, CancellationToken.None);
        using var pause = coordinator.AcquireInteractionPause();
        Assert.False(call.Token.IsCancellationRequested);
        call.Finish.TrySetResult();
        using var lease = await requested.WaitAsync(TimeSpan.FromSeconds(3));
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 선택 렌더 취소가 끝나기 전에 합류한 필수 요청은 보류 중에도 다시 공급한다.
    [Fact]
    public async Task InteractionPauseRetriesMandatoryPromotionDuringCancellation()
    {
        using var cache = new VideoPreviewFrameCache(new(80));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        // 취소 반환을 제어하여 조작 보류와 필수 승격의 경합을 재현한다.
        async Task RenderAsync(TimeSpan position, Memory<byte> pixels, CancellationToken token)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.TrySetResult();
                await finish.Task;
                token.ThrowIfCancellationRequested();
            }
            pixels.Span.Fill(17);
        }
        using var coordinator = new VideoPreviewRenderCoordinator(Plan(), cache, RenderAsync);
        coordinator.SetPosition(TimeSpan.Zero);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        using var pause = coordinator.AcquireInteractionPause();
        var requested = coordinator.GetFrameAsync(TimeSpan.Zero, CancellationToken.None);
        finish.TrySetResult();
        using var lease = await requested.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(17, lease.Pixels.Span[0]);
        Assert.Equal(2, calls);
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 같은 프레임을 동시에 요청해도 렌더는 한 번이며 임대 배열은 공유한다.
    [Fact]
    public async Task ConcurrentRequestsRenderOneFrame()
    {
        using var cache = new VideoPreviewFrameCache(new(16));
        var renderer = new ControlledRenderer();
        using var coordinator = new VideoPreviewRenderCoordinator(Plan(), cache, renderer.RenderAsync);
        var first = coordinator.GetFrameAsync(TimeSpan.Zero, CancellationToken.None);
        var call = await renderer.NextAsync();
        var second = coordinator.GetFrameAsync(TimeSpan.Zero, CancellationToken.None);
        call.Finish.TrySetResult();
        using var firstLease = await first.WaitAsync(TimeSpan.FromSeconds(3));
        using var secondLease = await second.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Same(firstLease.Buffer, secondLease.Buffer);
        Assert.Equal(1, coordinator.RenderedFrames);
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 한 대기자의 취소가 같은 프레임을 기다리는 다른 요청을 취소하지 않는다.
    [Fact]
    public async Task CancellingOneWaiterPreservesOtherWaiter()
    {
        using var cache = new VideoPreviewFrameCache(new(16));
        var renderer = new ControlledRenderer();
        using var coordinator = new VideoPreviewRenderCoordinator(Plan(), cache, renderer.RenderAsync);
        using var cancellation = new CancellationTokenSource();
        var first = coordinator.GetFrameAsync(TimeSpan.Zero, cancellation.Token);
        var call = await renderer.NextAsync();
        var second = coordinator.GetFrameAsync(TimeSpan.Zero, CancellationToken.None);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.False(call.Token.IsCancellationRequested);
        call.Finish.TrySetResult();
        using var lease = await second.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, coordinator.RenderedFrames);
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 먼 탐색의 실제 요청은 이전 위치의 선택적 작업을 취소하고 먼저 공급한다.
    [Fact]
    public async Task DistantSeekPreemptsOldPrefetch()
    {
        using var cache = new VideoPreviewFrameCache(new(80));
        var renderer = new ControlledRenderer(); var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync);
        coordinator.SetPosition(TimeSpan.Zero);
        var old = await renderer.NextAsync();
        var requested = coordinator.GetFrameAsync(plan.PositionAt(100), CancellationToken.None);
        var current = await renderer.NextAsync();
        Assert.True(old.Token.IsCancellationRequested);
        Assert.Equal(100, plan.FrameIndex(current.Position));
        current.Finish.TrySetResult();
        using var lease = await requested.WaitAsync(TimeSpan.FromSeconds(3));
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(cache.Budget.PeakBytes <= cache.Budget.LimitBytes);
    }

    // 정지 상태에서도 공유 예산의 필수 여유를 남기고 가능한 프레임을 누적한다.
    [Fact]
    public async Task IdlePrefetchStaysWithinByteLimitedWindow()
    {
        var budget = new VideoPreviewMemoryBudget(80);
        using var cache = new VideoPreviewFrameCache(budget);
        var renderer = new ControlledRenderer(); var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync);
        coordinator.SetPosition(plan.PositionAt(30));
        var frames = new List<long>();
        for (var index = 0; index < 3; index++)
        {
            var call = await renderer.NextAsync();
            frames.Add(plan.FrameIndex(call.Position));
            call.Finish.TrySetResult();
        }
        using var quiet = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renderer.NextAsync(quiet.Token));
        Assert.Equal(new long[] { 30, 31, 32 }, frames);
        Assert.Equal(3, coordinator.RenderedFrames);
        Assert.Equal(48, budget.UsedBytes);
        Assert.True(budget.PeakBytes <= budget.LimitBytes);
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 예약 상한과 관계없이 입력 없이 완료된 작업을 보충하여 129개 이상 보관한다.
    [Fact]
    public async Task IdlePrefetchAccumulatesBeyondPendingLimit()
    {
        using var cache = new VideoPreviewFrameCache(new(16 * 202));
        var renderer = new ControlledRenderer();
        var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync);
        coordinator.SetPosition(TimeSpan.Zero);
        for (var frame = 0; frame < 150; frame++)
        {
            var call = await renderer.NextAsync();
            Assert.Equal(frame, plan.FrameIndex(call.Position));
            call.Finish.TrySetResult();
        }
        await renderer.NextAsync();
        Assert.Equal(150, cache.Count);
        Assert.True(cache.Contains(plan.GetKey(0)));
        Assert.True(cache.Contains(plan.GetKey(149)));
        coordinator.Dispose();
        await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 충분한 예산에서 멀리 탐색하더라도 이전 유효 프레임은 캐시에 남는다.
    [Fact]
    public async Task DistantPositionPreservesExistingFrames()
    {
        using var cache = new VideoPreviewFrameCache(new(16 * 202));
        var renderer = new ControlledRenderer();
        var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync);
        coordinator.SetPosition(TimeSpan.Zero);
        for (var frame = 0; frame < 3; frame++)
            (await renderer.NextAsync()).Finish.TrySetResult();
        await renderer.NextAsync();
        coordinator.SetPosition(plan.PositionAt(300));
        var current = await renderer.NextAsync();
        Assert.Equal(300, plan.FrameIndex(current.Position));
        for (var frame = 0; frame < 3; frame++) Assert.True(cache.Contains(plan.GetKey(frame)));
        coordinator.Dispose();
        await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 가득 찬 예산은 임대 반환 알림이 반복되어도 새 렌더나 회수 순환을 시작하지 않는다.
    [Fact]
    public async Task FullBudgetRemainsQuietAfterRepeatedLeaseReturns()
    {
        using var cache = new VideoPreviewFrameCache(new(80));
        var renderer = new ControlledRenderer();
        var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync);
        coordinator.SetPosition(TimeSpan.Zero);
        for (var frame = 0; frame < 3; frame++)
            (await renderer.NextAsync()).Finish.TrySetResult();
        await Task.Delay(50);
        for (var attempt = 0; attempt < 30; attempt++)
        {
            using var lease = await coordinator.GetFrameAsync(TimeSpan.Zero, CancellationToken.None);
        }
        await Task.Delay(TimeSpan.FromSeconds(10));
        Assert.Equal(3, coordinator.RenderedFrames);
        Assert.Equal(3, cache.Count);
        Assert.Equal(48, cache.Budget.UsedBytes);
        coordinator.Dispose();
        await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 예산 증가 알림만으로 멈춘 누적 렌더가 다음 미완성 프레임부터 재개된다.
    [Fact]
    public async Task IncreasingBudgetResumesWithoutPositionInput()
    {
        var budget = new VideoPreviewMemoryBudget(80);
        using var cache = new VideoPreviewFrameCache(budget);
        var renderer = new ControlledRenderer();
        var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync);
        coordinator.SetPosition(TimeSpan.Zero);
        for (var frame = 0; frame < 3; frame++)
            (await renderer.NextAsync()).Finish.TrySetResult();
        using (var quiet = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renderer.NextAsync(quiet.Token));
        budget.SetLimitBytes(112);
        var resumed = await renderer.NextAsync();
        Assert.Equal(3, plan.FrameIndex(resumed.Position));
        resumed.Finish.TrySetResult();
        var next = await renderer.NextAsync();
        Assert.Equal(4, plan.FrameIndex(next.Position));
        for (var frame = 0; frame < 3; frame++) Assert.True(cache.Contains(plan.GetKey(frame)));
        coordinator.Dispose();
        await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 메모리 압박 중에는 이미 예약한 선택 작업을 멈추되 실제 프레임 요청은 계속 공급합니다.
    [Fact]
    public async Task PressurePauseRemovesOptionalQueueButPreservesRequiredRequests()
    {
        var budget = new VideoPreviewMemoryBudget(320);
        using var cache = new VideoPreviewFrameCache(budget);
        var renderer = new ControlledRenderer();
        var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync);
        coordinator.SetPosition(TimeSpan.Zero);
        var first = await renderer.NextAsync();
        budget.SetOptionalAllocationsPaused(true);
        first.Finish.TrySetResult();
        using var firstLease = await coordinator.GetFrameAsync(TimeSpan.Zero, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
        var required = coordinator.GetFrameAsync(plan.PositionAt(100), CancellationToken.None);
        var call = await renderer.NextAsync();
        Assert.Equal(100, plan.FrameIndex(call.Position));
        call.Finish.TrySetResult();
        using var lease = await required.WaitAsync(TimeSpan.FromSeconds(3));
        using (var quiet = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renderer.NextAsync(quiet.Token));
        budget.SetOptionalAllocationsPaused(false);
        var resumed = await renderer.NextAsync();
        Assert.Equal(1, plan.FrameIndex(resumed.Position));
        coordinator.Dispose();
        await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 사용량과 상한이 같아도 압박 해제가 필수 여유 축소로 열린 선택 예산을 다시 시도합니다.
    [Fact]
    public async Task PressureResumeRetriesBlockedBudgetWithoutLimitOrUsageChange()
    {
        var budget = new VideoPreviewMemoryBudget(112);
        budget.SetOptionalReserve(64);
        using var cache = new VideoPreviewFrameCache(budget);
        var renderer = new ControlledRenderer();
        var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync);
        coordinator.SetPosition(TimeSpan.Zero);
        for (var frame = 0; frame < 3; frame++)
            (await renderer.NextAsync()).Finish.TrySetResult();
        using (var quiet = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renderer.NextAsync(quiet.Token));
        var used = budget.UsedBytes;
        budget.SetOptionalAllocationsPaused(true);
        budget.SetOptionalReserve(32);
        Assert.Equal(used, budget.UsedBytes);
        Assert.Equal(112, budget.LimitBytes);
        budget.SetOptionalAllocationsPaused(false);
        var resumed = await renderer.NextAsync();
        Assert.Equal(3, plan.FrameIndex(resumed.Position));
        coordinator.Dispose();
        await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 종료는 렌더 중 요청과 아직 시작하지 않은 필수 요청을 모두 완료 취소한다.
    [Fact]
    public async Task DisposalCancelsActiveAndQueuedRequests()
    {
        using var cache = new VideoPreviewFrameCache(new(32));
        var renderer = new ControlledRenderer(); var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync);
        var active = coordinator.GetFrameAsync(TimeSpan.Zero, CancellationToken.None);
        await renderer.NextAsync();
        var queued = coordinator.GetFrameAsync(plan.PositionAt(90), CancellationToken.None);
        coordinator.Dispose(); coordinator.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => active);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        cache.Dispose();
        Assert.Equal(0, cache.Budget.UsedBytes);
    }

    // 조정기를 교체해도 창 수명의 캐시에 남은 같은 키를 다시 렌더하지 않는다.
    [Fact]
    public async Task NewCoordinatorReusesSurvivingCache()
    {
        using var cache = new VideoPreviewFrameCache(new(64));
        var renderer = new ControlledRenderer(); var plan = Plan();
        using var first = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync);
        var request = first.GetFrameAsync(TimeSpan.Zero, CancellationToken.None);
        var call = await renderer.NextAsync(); call.Finish.TrySetResult();
        using var original = await request.WaitAsync(TimeSpan.FromSeconds(3));
        first.Dispose(); await first.Completion.WaitAsync(TimeSpan.FromSeconds(3));
        using var second = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync);
        using var reused = await second.GetFrameAsync(TimeSpan.Zero, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Same(original.Buffer, reused.Buffer);
        Assert.Equal(0, second.RenderedFrames);
        second.Dispose(); await second.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 취소 처리 중인 선행 작업에 실제 요청이 합류하면 취소된 디코더 대신 다시 렌더한다.
    [Fact]
    public async Task RequiredRequestPromotedDuringCancellationIsRetried()
    {
        using var cache = new VideoPreviewFrameCache(new(80));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishCancellation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        // 첫 선행 작업의 취소 완료만 지연하여 승격 경쟁을 결정적으로 재현한다.
        async Task RenderAsync(TimeSpan position, Memory<byte> pixels, CancellationToken token)
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                entered.TrySetResult();
                await finishCancellation.Task;
                token.ThrowIfCancellationRequested();
            }
            pixels.Span.Fill(52);
        }
        var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, RenderAsync);
        coordinator.SetPosition(TimeSpan.Zero);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var distant = coordinator.GetFrameAsync(plan.PositionAt(100), CancellationToken.None);
        var promoted = coordinator.GetFrameAsync(TimeSpan.Zero, CancellationToken.None);
        finishCancellation.TrySetResult();
        using var promotedLease = await promoted.WaitAsync(TimeSpan.FromSeconds(3));
        using var distantLease = await distant.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(52, promotedLease.Pixels.Span[0]);
        Assert.True(attempts >= 3);
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 느린 디코더를 연속 재생 요청이 따라갈 때 선행 작업 승격으로 같은 파이프 순서를 유지한다.
    [Fact]
    public async Task SequentialPlaybackPromotesPrefetchWithoutCancellationOrRepeatedFrames()
    {
        using var cache = new VideoPreviewFrameCache(new(80));
        var renderer = new ControlledRenderer(); var plan = Plan();
        using var coordinator = new VideoPreviewRenderCoordinator(plan, cache, renderer.RenderAsync);
        for (var frame = 0; frame < 20; frame++)
        {
            var requested = coordinator.GetFrameAsync(plan.PositionAt(frame), CancellationToken.None);
            var call = await renderer.NextAsync();
            Assert.Equal(frame, plan.FrameIndex(call.Position));
            Assert.False(call.Token.IsCancellationRequested);
            call.Finish.TrySetResult();
            using var lease = await requested.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(call.Token.IsCancellationRequested);
        }
        Assert.Equal(20, coordinator.RenderedFrames);
        Assert.True(cache.Budget.PeakBytes <= cache.Budget.LimitBytes);
        coordinator.Dispose(); await coordinator.Completion.WaitAsync(TimeSpan.FromSeconds(3));
    }

    // 소량 메모리로 긴 구간의 스케줄링을 검사할 계획을 만든다.
    private static VideoPreviewRenderPlan Plan()
    {
        var project = VideoTimelineTestProject.Sequential(new(2, 2),
            [new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(20))]);
        return new(project, 2, 2, 1, project.Clips.ToDictionary(c => c.AssetId, _ => "원본"));
    }

    private sealed class ControlledRenderer
    {
        private readonly Channel<RenderCall> _calls = Channel.CreateUnbounded<RenderCall>();

        // 시험이 렌더 시작과 완료 시점을 직접 제어하며 취소도 실제로 전달받는다.
        public async Task RenderAsync(TimeSpan position, Memory<byte> pixels, CancellationToken token)
        {
            var call = new RenderCall(position, token);
            _calls.Writer.TryWrite(call);
            await call.Finish.Task.WaitAsync(token);
            pixels.Span.Fill(41);
        }

        // 다음 실제 렌더 호출을 제한된 시간 안에 기다린다.
        public async Task<RenderCall> NextAsync(CancellationToken token = default) =>
            await _calls.Reader.ReadAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
    }

    private sealed record RenderCall(TimeSpan Position, CancellationToken Token)
    {
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
