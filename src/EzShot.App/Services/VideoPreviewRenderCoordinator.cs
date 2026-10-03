using System.Threading.Channels;
using EzShot.Core.VideoEditing;

namespace EzShot.App.Services;

// 요청 순서와 선행 렌더를 한 작업자로 합치고 유효 프레임을 창 수명의 캐시에 보관합니다.
internal sealed class VideoPreviewRenderCoordinator : IDisposable
{
    private readonly object _sync = new();
    private readonly VideoPreviewRenderPlan _plan;
    private readonly VideoPreviewFrameCache _cache;
    private readonly Func<TimeSpan, Memory<byte>, CancellationToken, Task> _render;
    private readonly VideoPreviewCachePolicy _policy;
    private readonly Dictionary<VideoPreviewFrameKey, Pending> _pending = [];
    private readonly HashSet<long> _nearReclaims = [];
    private readonly PriorityQueue<(Pending Job, int Version), (int Rank, long Distance, long Sequence)> _queue = new();
    private readonly Channel<byte> _signal = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
    { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.DropWrite, AllowSynchronousContinuations = false });
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _worker;
    private Pending? _active;
    private long _focus, _sequence, _cursor;
    private bool _budgetBlocked, _focusInitialized;
    private int _optionalPauseObserved;
    private long _blockedAvailable, _blockedLimit;
    private bool _disposed, _prefetchDisabled;
    private VideoPreviewCacheWindow _window;
    private long _rendered;
    private int _interactionPauses;
    private bool _initialInteractionPause;
    public Task Completion => _worker;
    public long RenderedFrames => Interlocked.Read(ref _rendered);
    public VideoPreviewRenderPlan Plan => _plan;

    // 불변 렌더 계획을 적용하고 UI와 독립적인 작업자를 시작합니다.
    public VideoPreviewRenderCoordinator(VideoPreviewRenderPlan plan, VideoPreviewFrameCache cache,
        Func<TimeSpan, Memory<byte>, CancellationToken, Task> render, bool startPaused = false)
    {
        _plan = plan; _cache = cache; _render = render;
        _initialInteractionPause = startPaused;
        _interactionPauses = startPaused ? 1 : 0;
        _policy = new VideoPreviewCachePolicy(cache.Budget.LimitBytes);
        _cache.ApplyPlan(plan);
        _cache.Budget.AvailabilityChanged += OnAvailabilityChanged;
        _worker = Task.Run(WorkAsync);
    }

    // 중첩 조작이 모두 끝날 때까지 선택 렌더를 멈추고 진행 중 선택 작업을 취소합니다.
    public IDisposable AcquireInteractionPause()
    {
        CancellationTokenSource? cancellation;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _interactionPauses++;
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

    // 생성 시 보류를 일반 조작 임대로 넘긴 뒤 한 번만 해제합니다.
    public void ReleaseInitialInteractionPause()
    {
        lock (_sync)
        {
            if (!_initialInteractionPause) return;
            _initialInteractionPause = false;
            ReleaseInteractionPauseLocked();
        }
        _signal.Writer.TryWrite(0);
    }

    // 마지막 임대 반환만 선택 작업을 다시 예약하도록 작업자를 깨웁니다.
    private void ReleaseInteractionPause()
    {
        lock (_sync) ReleaseInteractionPauseLocked();
        _signal.Writer.TryWrite(0);
    }

    // 메모리 압박 중지와 독립된 조작 보류 수를 감소시킵니다.
    private void ReleaseInteractionPauseLocked()
    {
        if (_interactionPauses > 0 && --_interactionPauses == 0) _budgetBlocked = false;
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

    // 요청 종류별 대기자를 같은 프레임 작업에 합치고 선택 렌더만 선점합니다.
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
            if (!_focusInitialized) SetFocusLocked(frame);
            ProtectPlaybackFrameLocked(frame);
            if (cached is null)
            {
                if (!_pending.TryGetValue(key, out job))
                {
                    MakeRoomLocked();
                    if (_pending.Count >= _policy.MaximumPendingRequests)
                        throw new InvalidOperationException("동시에 대기하는 미리보기 요청이 너무 많습니다.");
                    job = new Pending(key);
                    _pending.Add(key, job);
                }
                _budgetBlocked = false;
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

    // 사용자 위치를 변경하면 가까운 작업을 다시 우선하고 유효한 캐시는 보존합니다.
    public void SetPosition(TimeSpan position)
    {
        CancellationTokenSource? preempt = null;
        lock (_sync)
        {
            if (_disposed) return;
            var frame = Math.Clamp(_plan.FrameIndex(position), 0, _plan.TotalFrames - 1);
            if (frame != _focus && _active is { Optional: true } active) preempt = active.Cancellation;
            SetFocusLocked(frame);
            ScheduleWindowLocked();
        }
        CancelSafely(preempt);
        _signal.Writer.TryWrite(0);
    }

    // 사용자 포커스와 누적 커서만 이동하고 기존 완성 구간은 제거하지 않습니다.
    private void SetFocusLocked(long frame)
    {
        if (_focus == frame && _window.Capacity != 0) return;
        _focus = frame;
        _focusInitialized = true;
        _cursor = frame;
        _nearReclaims.Clear();
        _budgetBlocked = false;
        var reserve = Math.Max(2 * _plan.Profile.FrameBytes, _cache.Budget.OptionalReserveBytes);
        var capacity = Math.Min(3, Math.Max(0, (_cache.Budget.LimitBytes - reserve) / _plan.Profile.FrameBytes));
        var end = frame + Math.Min(capacity, _plan.TotalFrames - frame);
        _window = new(frame, end, end - frame);
        _cache.SetWindow(_window);
        foreach (var job in _pending.Values.Where(j => j.Optional && !ReferenceEquals(j, _active)).ToArray())
            _pending.Remove(job.Key);
        RebuildQueueLocked();
    }

    // 압박 중지 상태를 원자적으로 기록하고 잠금 순서를 바꾸지 않는 작업자 신호를 전달합니다.
    private void OnAvailabilityChanged()
    {
        if (_cache.Budget.OptionalAllocationsPaused) Volatile.Write(ref _optionalPauseObserved, 1);
        _signal.Writer.TryWrite(0);
    }

    // 재생기 선행 요청은 캐시 보호 구간만 이동시키고 사용자 포커스와 누적 커서를 유지합니다.
    private void ProtectPlaybackFrameLocked(long frame)
    {
        var start = Math.Max(0, frame - 2);
        var end = Math.Min(_plan.TotalFrames, frame + 3);
        _cache.SetWindow(new(start, end, end - start));
    }

    // 일시 중지나 메타데이터 상한에서는 선택 예약만 정리하고 필수 요청은 유지합니다.
    private void RemoveOptionalReservationsLocked()
    {
        foreach (var job in _pending.Values.Where(job => job.Optional && !ReferenceEquals(job, _active)).ToArray())
        {
            _cursor = Math.Min(_cursor, job.Key.FrameIndex);
            _pending.Remove(job.Key);
        }
        RebuildQueueLocked();
    }

    // 예상 작업만 제거하여 실제 재생기 요청을 받을 자리를 확보합니다.
    private void MakeRoomLocked()
    {
        foreach (var job in _pending.Values.Where(j => j.Optional && !ReferenceEquals(j, _active)).OrderByDescending(j => Math.Abs(j.Key.FrameIndex - _focus)).ToArray())
        {
            if (_pending.Count < _policy.MaximumPendingRequests) break;
            _pending.Remove(job.Key);
        }
    }

    // 고정 수의 예약만 유지하면서 미완성 구간을 앞으로 누적하고 끝에서 되돌아옵니다.
    private void ScheduleWindowLocked()
    {
        var paused = _cache.Budget.OptionalAllocationsPaused;
        if (paused) Volatile.Write(ref _optionalPauseObserved, 1);
        else if (Interlocked.Exchange(ref _optionalPauseObserved, 0) != 0) _budgetBlocked = false;
        if (paused || _interactionPauses > 0 || !_cache.HasMetadataCapacity)
        {
            RemoveOptionalReservationsLocked();
            return;
        }
        if (_prefetchDisabled || _disposed || _budgetBlocked) return;
        if (_window.Capacity == 0) SetFocusLocked(_focus);
        if (_window.Capacity == 0) return;
        var scanned = 0;
        while (_pending.Count < _policy.MaximumPendingRequests && scanned++ <= _policy.MaximumPendingRequests)
        {
            var frame = _cache.NextMissingFrame(_cursor, _plan.TotalFrames);
            if (frame >= _plan.TotalFrames)
            {
                frame = _cache.NextMissingFrame(0, _cursor);
                if (frame >= _cursor) break;
            }
            _cursor = frame + 1;
            var key = _plan.GetKey(frame);
            if (_pending.ContainsKey(key)) continue;
            var job = new Pending(key);
            _pending.Add(key, job);
            EnqueueLocked(job);
        }
    }

    // 버전과 등록 순번을 포함해 같은 우선순위에서도 작업 순서를 안정시킵니다.
    private void EnqueueLocked(Pending job)
    {
        var rank = GetRankLocked(job);
        _queue.Enqueue((job, ++job.Version), (rank, rank == 3 ? job.Key.FrameIndex : Math.Abs(job.Key.FrameIndex - _focus), ++_sequence));
        if (_queue.Count > _policy.MaximumPendingRequests * 3) RebuildQueueLocked();
    }

    // 탐색으로 낡은 큐 노드가 무한히 쌓이지 않도록 살아 있는 예약만 재구성합니다.
    private void RebuildQueueLocked()
    {
        _queue.Clear();
        foreach (var job in _pending.Values)
        {
            if (ReferenceEquals(job, _active)) continue;
            var rank = GetRankLocked(job);
            _queue.Enqueue((job, ++job.Version), (rank, rank == 3 ? job.Key.FrameIndex : Math.Abs(job.Key.FrameIndex - _focus), ++_sequence));
        }
    }

    // 살아 있는 현재 화면 요청을 가장 먼저 두고 재생·앞쪽·뒤쪽 선택 작업을 구분합니다.
    private int GetRankLocked(Pending job) => job.Optional ? job.Key.FrameIndex >= _focus ? 2 : 3 :
        job.Waiters.Any(waiter => waiter.CurrentFrame && !waiter.Completion.Task.IsCompleted) ? 0 : 1;

    // 취소된 대기자만 분리하며 같은 프레임의 다른 요청은 계속 공급합니다.
    private void CancelWaiter(Pending job, Waiter waiter, CancellationToken token)
    {
        CancellationTokenSource? cancellation = null;
        lock (_sync)
        {
            if (!waiter.Completion.TrySetCanceled(token)) return;
            if (!_pending.TryGetValue(job.Key, out var current) || !ReferenceEquals(job, current)) return;
            if (job.Waiters.All(w => w.Completion.Task.IsCompleted) && !job.Optional)
            {
                if (ReferenceEquals(_active, job)) cancellation = job.Cancellation;
                else _pending.Remove(job.Key);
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

    // 하나의 디코더에서 연속 구간을 공급하고 입력이 없을 때 비동기로 쉽니다.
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
                        if (_budgetBlocked && (_cache.Budget.LimitBytes != _blockedLimit ||
                            _cache.Budget.LimitBytes - _cache.Budget.UsedBytes > _blockedAvailable))
                            _budgetBlocked = false;
                        ScheduleWindowLocked();
                        while (_queue.TryDequeue(out var item, out _))
                        {
                            if (item.Version != item.Job.Version || !_pending.TryGetValue(item.Job.Key, out var current) || !ReferenceEquals(current, item.Job)) continue;
                            if (current.Optional && (_interactionPauses > 0 || _cache.Budget.OptionalAllocationsPaused || !_cache.HasMetadataCapacity))
                            { _cursor = Math.Min(_cursor, current.Key.FrameIndex); _pending.Remove(current.Key); continue; }
                            if (!current.Optional && current.Waiters.All(w => w.Completion.Task.IsCompleted))
                            { _pending.Remove(current.Key); continue; }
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
            lock (_sync) { pending = _pending.Values.ToArray(); _pending.Clear(); _queue.Clear(); }
            foreach (var job in pending)
                foreach (var waiter in job.Waiters) waiter.Completion.TrySetCanceled();
        }
    }

    // 할당·렌더·완료 통지를 메타데이터 잠금 밖에서 수행합니다.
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
                    lock (_sync) nearby = job.Optional && _interactionPauses == 0 && !_cache.Budget.OptionalAllocationsPaused &&
                        _cache.HasMetadataCapacity && _window.Contains(job.Key.FrameIndex) && _nearReclaims.Add(job.Key.FrameIndex);
                    if (nearby && _cache.TryReclaimForPrefetch(_plan.Profile.FrameBytes))
                        buffer = await _cache.RentAsync(checked((int)_plan.Profile.FrameBytes), true, job.Cancellation!.Token).ConfigureAwait(false);
                    lock (_sync) optional = job.Optional;
                    if (buffer is null && !optional) buffer = await _cache.RentAsync(checked((int)_plan.Profile.FrameBytes), false, job.Cancellation!.Token).ConfigureAwait(false);
                }
                bool optionalBlocked;
                lock (_sync) optionalBlocked = job.Optional && (_interactionPauses > 0 || _cache.Budget.OptionalAllocationsPaused || !_cache.HasMetadataCapacity);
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
                if (failure is not null && failure is not OperationCanceledException) _prefetchDisabled = true;
                job.Cancellation?.Dispose(); job.Cancellation = null;
                if (result is null && failure is null or OperationCanceledException && !_disposed && waiters.Any(w => !w.Completion.Task.IsCompleted))
                {
                    // 취소·메모리 부족 중 승격된 실제 요청은 필수 작업 공간으로 다시 공급합니다.
                    EnqueueLocked(job);
                    waiters = [];
                }
                else
                {
                    _pending.Remove(job.Key);
                    job.Waiters.Clear();
                }
                if (unavailable && job.Optional)
                {
                    _budgetBlocked = true;
                    _blockedLimit = _cache.Budget.LimitBytes;
                    _blockedAvailable = _blockedLimit - _cache.Budget.UsedBytes;
                    _cursor = job.Key.FrameIndex;
                    foreach (var optionalJob in _pending.Values.Where(j => j.Optional).ToArray())
                        _pending.Remove(optionalJob.Key);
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

    // 현재 요청과 선행 렌더를 함께 취소하되 재사용 가능한 캐시는 창이 소유합니다.
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _cache.Budget.AvailabilityChanged -= OnAvailabilityChanged;
        CancelSafely(_lifetime);
        _signal.Writer.TryComplete();
    }

    private sealed class Pending(VideoPreviewFrameKey key)
    {
        public VideoPreviewFrameKey Key { get; } = key;
        public List<Waiter> Waiters { get; } = [];
        public bool Optional = true;
        public int Version;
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
