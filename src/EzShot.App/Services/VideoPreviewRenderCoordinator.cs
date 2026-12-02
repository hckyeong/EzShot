using System.Threading.Channels;
using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;
using ScheduleCommand = EzShot.NativeBridge.NativePreviewScheduleCommand;

namespace EzShot.App.Services;

// 요청 순서와 선행 렌더를 한 작업자로 합치고 유효 프레임을 창 수명의 캐시에 보관합니다.
internal sealed class VideoPreviewRenderCoordinator : IDisposable
{
    private readonly object _sync = new();
    private readonly VideoPreviewRenderPlan _plan;
    private readonly VideoPreviewFrameCache _cache;
    private readonly Func<TimeSpan, Memory<byte>, CancellationToken, Task> _render;
    private readonly VideoPreviewCachePolicy _policy;
    private readonly Dictionary<ulong, Pending> _jobs = [];
    private readonly NativeRenderQueue _queue = new(VideoPreviewCachePolicy.DefaultMaximumPendingRequests);
    private readonly NativePreviewSchedule _schedule;
    private NativePreviewScheduleSnapshot _state;
    private readonly Channel<byte> _signal = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
    { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.DropWrite, AllowSynchronousContinuations = false });
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _worker;
    private Pending? _active;
    private int _optionalPauseObserved;
    private bool _disposed;
    private long _rendered;
    public Task Completion => _worker;
    public long RenderedFrames => Interlocked.Read(ref _rendered);
    public VideoPreviewRenderPlan Plan => _plan;

    // 불변 계획과 Rust 예약 상태를 연결하고 UI와 독립적인 작업자를 시작합니다.
    public VideoPreviewRenderCoordinator(VideoPreviewRenderPlan plan, VideoPreviewFrameCache cache,
        Func<TimeSpan, Memory<byte>, CancellationToken, Task> render, bool startPaused = false)
    {
        _plan = plan; _cache = cache; _render = render;
        _policy = new VideoPreviewCachePolicy(cache.Budget.LimitBytes);
        _schedule = new(plan.TotalFrames, plan.Profile.FrameBytes, _policy.MaximumPendingRequests, startPaused);
        _state = _schedule.Execute(ScheduleCommand.Read).State;
        _cache.ApplyPlan(plan);
        _cache.Budget.AvailabilityChanged += OnAvailabilityChanged;
        _worker = Task.Run(WorkAsync);
    }

    // Rust에 조작 보류를 등록하고 선택 작업의 실제 취소는 잠금 밖에서 전달합니다.
    public IDisposable AcquireInteractionPause()
    {
        CancellationTokenSource? cancellation;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            RunSchedule(ScheduleCommand.Pause);
            RemoveOptionalReservationsLocked();
            cancellation = _active is { Optional: true } active ? active.Cancellation : null;
        }
        CancelSafely(cancellation);
        return new InteractionPause(this);
    }

    // 보류 직전에 실행된 선택 렌더가 취소와 버퍼 반환을 마칠 때까지 기다립니다.
    public Task WaitForInteractionPauseAsync(CancellationToken token = default)
    {
        lock (_sync)
            return (_active is { Optional: true } active ? active.Finished.Task : Task.CompletedTask).WaitAsync(token);
    }

    // 생성 시 보류의 중복 해제 판단을 Rust에 맡기고 실제 해제 때만 작업자를 깨웁니다.
    public void ReleaseInitialInteractionPause()
    {
        lock (_sync)
        {
            if (_schedule.IsClosed || !RunSchedule(ScheduleCommand.ReleaseInitialPause).Decision) return;
        }
        _signal.Writer.TryWrite(0);
    }

    // 마지막 임대 반환만 선택 작업을 다시 예약하도록 작업자를 깨웁니다.
    private void ReleaseInteractionPause()
    {
        lock (_sync) ReleaseInteractionPauseLocked();
        _signal.Writer.TryWrite(0);
    }

    // 종료 후 늦게 반환된 임대도 허용하며 보류 수와 재개 판단은 Rust에서 처리합니다.
    private void ReleaseInteractionPauseLocked()
    {
        if (!_schedule.IsClosed) RunSchedule(ScheduleCommand.ReleasePause);
    }

    private sealed class InteractionPause(VideoPreviewRenderCoordinator owner) : IDisposable
    {
        private VideoPreviewRenderCoordinator? _owner = owner;
        // 중복 반환에도 조작 보류를 정확히 한 번 해제합니다.
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.ReleaseInteractionPause();
    }

    // 재생에 필요한 정확한 시각의 캐시 임대를 반환하고 없는 프레임은 한 번만 예약합니다.
    public Task<VideoPreviewFrameLease> GetFrameAsync(TimeSpan position, CancellationToken token) =>
        GetRequestedFrameAsync(position, token, currentFrame: false);

    // 정지 화면의 현재 프레임을 재생 대기 요청보다 우선하여 공급합니다.
    public Task<VideoPreviewFrameLease> GetCurrentFrameAsync(TimeSpan position, CancellationToken token) =>
        GetRequestedFrameAsync(position, token, currentFrame: true);

    // 대기자의 완료·취소를 연결하고 포커스·예약 재개 정책은 Rust 상태로 전달합니다.
    private async Task<VideoPreviewFrameLease> GetRequestedFrameAsync(TimeSpan position, CancellationToken token, bool currentFrame)
    {
        token.ThrowIfCancellationRequested();
        var frame = Math.Clamp(_plan.FrameIndex(position), 0, _plan.TotalFrames - 1);
        var key = _plan.GetKey(frame);
        Pending? job = null;
        Waiter? waiter = null;
        CancellationTokenSource? preempt = null;
        VideoPreviewFrameLease? cached;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cached = _cache.TryAcquire(key);
            if (!_state.FocusInitialized) SetFocusLocked(frame);
            ProtectPlaybackFrameLocked(frame);
            if (cached is null)
            {
                var existing = _queue.FindPending(frame);
                if (existing == 0)
                {
                    MakeRoomLocked();
                    if (_jobs.Count >= _policy.MaximumPendingRequests)
                        throw new InvalidOperationException("동시에 대기하는 미리보기 요청이 너무 많습니다.");
                    job = AddPendingLocked(key);
                }
                else job = _jobs[existing];
                RunSchedule(ScheduleCommand.RequiredRequest);
                job.Optional = false;
                waiter = new Waiter(currentFrame);
                job.Waiters.Add(waiter);
                if (!ReferenceEquals(_active, job)) EnqueueLocked(job);
                // 먼 탐색만 진행 중 선행 읽기를 취소하고 연속 디코더는 보존합니다.
                if (_active is { Optional: true } active && active.Key.FrameIndex != frame)
                    preempt = active.Cancellation;
            }
            ScheduleWindowLocked();
        }
        CancelSafely(preempt);
        _signal.Writer.TryWrite(0);
        if (cached is not null)
        {
            if (token.IsCancellationRequested) { cached.Dispose(); token.ThrowIfCancellationRequested(); }
            return cached;
        }
        using var registration = token.Register(() => CancelWaiter(job!, waiter!, token));
        return await waiter!.Completion.Task.ConfigureAwait(false);
    }

    // 사용자 위치를 Rust 포커스에 반영하고 진행 중 선택 작업만 취소합니다.
    public void SetPosition(TimeSpan position)
    {
        CancellationTokenSource? preempt = null;
        lock (_sync)
        {
            if (_disposed) return;
            var frame = Math.Clamp(_plan.FrameIndex(position), 0, _plan.TotalFrames - 1);
            if (frame != _state.Focus && _active is { Optional: true } active) preempt = active.Cancellation;
            SetFocusLocked(frame);
            ScheduleWindowLocked();
        }
        CancelSafely(preempt);
        _signal.Writer.TryWrite(0);
    }

    // 보호 구간·누적 커서·회수 기록 변경을 Rust가 확정한 경우에만 호스트 연결을 갱신합니다.
    private void SetFocusLocked(long frame)
    {
        if (RunSchedule(ScheduleCommand.Focus, frame).FocusChanged) UpdateFocusBindingsLocked();
    }

    // 계산된 보호 구간을 캐시에 전달하고 기존 선택 예약의 완료 객체 연결을 정리합니다.
    private void UpdateFocusBindingsLocked()
    {
        _cache.SetWindow(new(_state.WindowStart, _state.WindowEnd, _state.WindowEnd - _state.WindowStart));
        RemoveOptionalBindingsLocked(rewind: false);
        RebuildQueueLocked();
    }

    // 압박 중지 상태를 원자적으로 기록하고 잠금 순서를 바꾸지 않는 작업자 신호를 전달합니다.
    private void OnAvailabilityChanged()
    {
        if (_cache.Budget.OptionalAllocationsPaused) Volatile.Write(ref _optionalPauseObserved, 1);
        _signal.Writer.TryWrite(0);
    }

    // 재생 보호 구간만 Rust에서 받아 사용자 포커스와 누적 커서의 변경 없이 전달합니다.
    private void ProtectPlaybackFrameLocked(long frame)
    {
        var range = RunSchedule(ScheduleCommand.ProtectPlayback, frame);
        _cache.SetWindow(new(range.Start, range.End, range.End - range.Start));
    }

    // 선택 예약을 제거하며 다시 시작할 프레임은 Rust 누적 커서에 반영합니다.
    private void RemoveOptionalReservationsLocked()
    {
        RemoveOptionalBindingsLocked(rewind: true);
        RebuildQueueLocked();
    }

    // Rust가 분리한 선택 예약만 호스트에서 제거하고 필요한 경우 누적 탐색 위치를 되돌립니다.
    private void RemoveOptionalBindingsLocked(bool rewind)
    {
        Span<ulong> removed = stackalloc ulong[VideoPreviewCachePolicy.DefaultMaximumPendingRequests];
        var count = _queue.RemoveOptional(removed);
        foreach (var id in removed[..count])
        {
            var job = _jobs[id];
            if (rewind) RunSchedule(ScheduleCommand.Rewind, job.Key.FrameIndex);
            RemovePendingLocked(job);
        }
    }

    // 필수 요청을 위해 Rust가 고른 먼 선택 예약의 완료 객체 연결을 정리합니다.
    private void MakeRoomLocked()
    {
        while (_jobs.Count >= _policy.MaximumPendingRequests)
        {
            var id = _queue.TakeFarthestOptional(_state.Focus);
            if (id == 0) break;
            RemovePendingLocked(_jobs[id]);
        }
    }

    // Rust가 요청한 구간의 캐시 조회와 작업 객체 연결만 수행합니다.
    private void ScheduleWindowLocked()
    {
        var decision = RunSchedule(ScheduleCommand.BeginSchedule);
        if (decision.RemoveOptional)
        {
            RemoveOptionalReservationsLocked();
            return;
        }
        if (decision.FocusChanged) UpdateFocusBindingsLocked();
        if (!decision.CanSchedule) return;
        while (true)
        {
            var next = RunSchedule(ScheduleCommand.NextRange, _jobs.Count);
            while (next.NeedsRange)
                next = RunSchedule(ScheduleCommand.AcceptMissing, _cache.NextMissingFrame(next.Start, next.End));
            if (!next.HasFrame) break;
            var key = _plan.GetKey(next.Frame);
            if (_queue.FindPending(next.Frame) != 0) continue;
            var job = AddPendingLocked(key);
            EnqueueLocked(job);
        }
    }

    // 예산과 압박 알림을 값으로 전달하고 정책 상태는 반환된 읽기 전용 사본으로만 보관합니다.
    private NativePreviewScheduleResult RunSchedule(ScheduleCommand command, long argument = 0, uint flags = 0)
    {
        NativePreviewEnvironment environment = default;
        if (command is ScheduleCommand.Focus or ScheduleCommand.BeginSchedule or ScheduleCommand.RefreshBudget or
            ScheduleCommand.ShouldHoldOptional or ScheduleCommand.AllowNearReclaim or ScheduleCommand.Finish)
        {
            var observed = command == ScheduleCommand.BeginSchedule && Interlocked.Exchange(ref _optionalPauseObserved, 0) != 0;
            environment = new(_cache.Budget.Snapshot, _cache.HasMetadataCapacity, observed);
        }
        var result = _schedule.Execute(command, argument, flags, environment);
        _state = result.State;
        return result;
    }

    // Rust가 등록한 식별자에 비동기 완료 객체만 연결합니다.
    private Pending AddPendingLocked(VideoPreviewFrameKey key)
    {
        var id = _queue.Reserve(key.FrameIndex);
        try
        {
            var job = new Pending(id, key);
            _jobs.Add(id, job);
            return job;
        }
        catch { _queue.Release(id); throw; }
    }

    // 호스트의 작업 연결과 네이티브 대기 노드를 같은 잠금에서 함께 제거합니다.
    private void RemovePendingLocked(Pending job)
    {
        _jobs.Remove(job.Id);
        _queue.Release(job.Id);
    }

    // 완료 상태만 전달하고 우선순위·동점 순서·기존 노드 교체는 Rust에 맡깁니다.
    private void EnqueueLocked(Pending job)
    {
        _queue.Update(QueueRequest(job), _state.Focus);
    }

    // 탐색 후 실행 중인 작업을 제외한 실제 예약만 Rust에 전달합니다.
    private void RebuildQueueLocked()
    {
        _queue.Rebuild(_jobs.Values.Where(job => !ReferenceEquals(job, _active)).Select(QueueRequest).ToArray(), _state.Focus);
    }

    // 관리 작업의 완료 여부는 호출 시점에 확인하고 네이티브에는 값만 전달합니다.
    private static NativeRenderRequest QueueRequest(Pending job) => new(job.Id, job.Key.FrameIndex, job.Optional,
        job.Waiters.Any(waiter => waiter.CurrentFrame && !waiter.Completion.Task.IsCompleted));

    // 네이티브 등록 식별자가 같은 요청의 대기자만 취소하며 공유 렌더는 유지합니다.
    private void CancelWaiter(Pending job, Waiter waiter, CancellationToken token)
    {
        CancellationTokenSource? cancellation = null;
        lock (_sync)
        {
            if (!waiter.Completion.TrySetCanceled(token)) return;
            if (_queue.IsClosed || _queue.FindPending(job.Key.FrameIndex) != job.Id) return;
            if (job.Waiters.All(w => w.Completion.Task.IsCompleted) && !job.Optional)
            {
                if (ReferenceEquals(_active, job)) cancellation = job.Cancellation;
                else RemovePendingLocked(job);
            }
            else if (!ReferenceEquals(_active, job)) EnqueueLocked(job);
        }
        CancelSafely(cancellation);
        _signal.Writer.TryWrite(0);
    }

    // 완료·취소가 경합해도 잠금 밖에서 파이프 취소 콜백을 실행합니다.
    private static void CancelSafely(CancellationTokenSource? cancellation)
    {
        try { cancellation?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    // Rust 예약·우선순위 결과에 따라 하나의 디코더를 실행하고 입력이 없을 때 비동기로 쉽니다.
    private async Task WorkAsync()
    {
        try
        {
            while (await _signal.Reader.WaitToReadAsync(_lifetime.Token).ConfigureAwait(false))
            {
                while (_signal.Reader.TryRead(out _)) { }
                while (true)
                {
                    Pending? job = null;
                    lock (_sync)
                    {
                        if (_disposed) return;
                        RunSchedule(ScheduleCommand.RefreshBudget);
                        ScheduleWindowLocked();
                        ulong next;
                        while ((next = _queue.Take()) != 0)
                        {
                            var current = _jobs[next];
                            if (RunSchedule(ScheduleCommand.ShouldHoldOptional, flags: current.Optional ? 1u : 0u).Decision)
                            { RunSchedule(ScheduleCommand.Rewind, current.Key.FrameIndex); RemovePendingLocked(current); continue; }
                            if (!current.Optional && current.Waiters.All(w => w.Completion.Task.IsCompleted))
                            { RemovePendingLocked(current); continue; }
                            job = current;
                            _active = job;
                            job.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                            break;
                        }
                    }
                    if (job is null) break;
                    await RenderJobAsync(job).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally
        {
            Pending[] pending;
            lock (_sync) { pending = _jobs.Values.ToArray(); _jobs.Clear(); _queue.Dispose(); _schedule.Dispose(); }
            foreach (var job in pending)
                foreach (var waiter in job.Waiters) waiter.Completion.TrySetCanceled();
        }
    }

    // Rust가 허용한 예약·재시도 정책에 따라 픽셀 할당·렌더·완료 통지를 실행합니다.
    private async Task RenderJobAsync(Pending job)
    {
        VideoPreviewFrameCache.OwnedBuffer? buffer = null;
        VideoPreviewFrameLease? result = null;
        Exception? failure = null;
        var unavailable = false;
        try
        {
            result = _cache.TryAcquire(job.Key, recordAccess: false);
            if (result is null)
            {
                bool optional;
                lock (_sync) optional = job.Optional;
                buffer = await _cache.RentAsync(checked((int)_plan.Profile.FrameBytes), optional, job.Cancellation!.Token).ConfigureAwait(false);
                // 선택적 예약 중 실제 요청으로 승격되면 필수 공급 예산으로 다시 확보합니다.
                if (buffer is null)
                {
                    bool nearby;
                    lock (_sync) nearby = RunSchedule(ScheduleCommand.AllowNearReclaim, job.Key.FrameIndex, job.Optional ? 1u : 0u).Decision;
                    if (nearby && _cache.TryReclaimForPrefetch(_plan.Profile.FrameBytes))
                        buffer = await _cache.RentAsync(checked((int)_plan.Profile.FrameBytes), true, job.Cancellation!.Token).ConfigureAwait(false);
                    lock (_sync) optional = job.Optional;
                    if (buffer is null && !optional) buffer = await _cache.RentAsync(checked((int)_plan.Profile.FrameBytes), false, job.Cancellation!.Token).ConfigureAwait(false);
                }
                bool optionalBlocked;
                lock (_sync) optionalBlocked = RunSchedule(ScheduleCommand.ShouldHoldOptional, flags: job.Optional ? 1u : 0u).Decision;
                if (buffer is not null && optionalBlocked)
                {
                    _cache.Return(buffer);
                    buffer = null;
                }
                unavailable = buffer is null;
                if (buffer is not null)
                {
                    await _render(_plan.PositionAt(job.Key.FrameIndex), buffer.Bytes, job.Cancellation!.Token).ConfigureAwait(false);
                    Interlocked.Increment(ref _rendered);
                    job.Cancellation.Token.ThrowIfCancellationRequested();
                    result = _cache.Publish(job.Key, buffer);
                    buffer = null;
                }
            }
        }
        catch (Exception error) { failure = error; }
        finally
        {
            if (buffer is not null) _cache.Return(buffer);
            Waiter[] waiters;
            lock (_sync)
            {
                waiters = job.Waiters.ToArray();
                _active = null;
                var outcome = (job.Optional ? 1u : 0u) | (unavailable ? 2u : 0u) |
                    (failure is not null and not OperationCanceledException ? 4u : 0u);
                var completion = RunSchedule(ScheduleCommand.Finish, job.Key.FrameIndex, outcome);
                job.Cancellation?.Dispose(); job.Cancellation = null;
                if (result is null && failure is null or OperationCanceledException && !_disposed && waiters.Any(w => !w.Completion.Task.IsCompleted))
                {
                    // 취소·메모리 부족 중 승격된 실제 요청은 필수 작업 공간으로 다시 공급합니다.
                    EnqueueLocked(job);
                    waiters = [];
                }
                else
                {
                    RemovePendingLocked(job);
                    job.Waiters.Clear();
                }
                if (completion.RemoveOptional)
                {
                    RemoveOptionalBindingsLocked(rewind: false);
                    RebuildQueueLocked();
                }
                // 메모리 부족을 만난 선택적 작업을 즉시 재예약하여 바쁜 반복을 만들지 않습니다.
            }
            foreach (var waiter in waiters)
            {
                if (waiter.Completion.Task.IsCompleted) continue;
                if (result is not null)
                {
                    var lease = result.Duplicate();
                    if (!waiter.Completion.TrySetResult(lease)) lease.Dispose();
                }
                else if (failure is OperationCanceledException) waiter.Completion.TrySetCanceled();
                else waiter.Completion.TrySetException(failure ?? new InvalidOperationException("미리보기 프레임 작업 공간을 확보하지 못했습니다."));
            }
            result?.Dispose();
            job.Finished.TrySetResult();
            result = null;
            buffer = null;
        }
    }

    // 예약을 닫고 실제 작업 취소를 전달하되 캐시와 종료 중인 작업의 소유권은 유지합니다.
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            if (!_schedule.IsClosed) RunSchedule(ScheduleCommand.Close);
        }
        _cache.Budget.AvailabilityChanged -= OnAvailabilityChanged;
        CancelSafely(_lifetime);
        _signal.Writer.TryComplete();
    }

    // 호스트의 완료·취소 객체를 네이티브 작업 식별자와 연결합니다.
    private sealed class Pending(ulong id, VideoPreviewFrameKey key)
    {
        public ulong Id { get; } = id;
        public VideoPreviewFrameKey Key { get; } = key;
        public List<Waiter> Waiters { get; } = [];
        public bool Optional = true;
        public CancellationTokenSource? Cancellation;
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // 현재 화면 우선 여부와 개별 요청의 완료 상태를 함께 보관합니다.
    private sealed class Waiter(bool currentFrame)
    {
        public bool CurrentFrame { get; } = currentFrame;
        public TaskCompletionSource<VideoPreviewFrameLease> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
