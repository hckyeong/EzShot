namespace EzShot.App.Services;

// 관리 픽셀과 네이티브 복사본을 하나의 상한에 청구하며 필수 공급 공간을 보호합니다.
internal sealed class VideoPreviewMemoryBudget : IDisposable
{
    public static VideoPreviewMemoryBudget Managed => VideoPreviewMemoryController.Shared.Managed;
    public static VideoPreviewMemoryBudget Native => VideoPreviewMemoryController.Shared.Native;
    public static VideoPreviewMemoryBudget NativeAudio => VideoPreviewMemoryController.Shared.NativeAudio;
    private static long _useSequence;
    private readonly object _sync = new();
    private readonly List<Reclaimer> _reclaimers = [];
    private readonly VideoPreviewMemoryBudget? _parent;
    private TaskCompletionSource _changed = NewSignal();
    private long _limit, _used, _peak, _optionalReserve, _lastReclaimer;
    private bool _optionalPaused;
    public long LimitBytes { get { lock (_sync) return _limit; } }
    public long UsedBytes { get { lock (_sync) return _used; } }
    public long PeakBytes { get { lock (_sync) return _peak; } }
    public long OptionalReserveBytes { get { lock (_sync) return _optionalReserve; } }
    public bool OptionalAllocationsPaused { get { lock (_sync) return _optionalPaused; } }
    public event Action? AvailabilityChanged;

    // 자식의 별도 공급 상한을 유지하면서 모든 예약을 공통 부모에도 청구합니다.
    internal VideoPreviewMemoryBudget(long limitBytes, VideoPreviewMemoryBudget? parent = null)
    {
        if (limitBytes <= 0) throw new ArgumentOutOfRangeException(nameof(limitBytes));
        _limit = limitBytes; _parent = parent;
        if (parent is not null) parent.AvailabilityChanged += NotifyReclaimable;
    }

    // 잠금 안에서 대기자의 연속 작업이 실행되지 않는 변경 신호를 만듭니다.
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // 실제 조회 시점만 모든 창에서 비교 가능한 순번으로 기록합니다.
    public long NextUseSequence() => Interlocked.Increment(ref _useSequence);

    // 상한 변경 즉시 신규 예약에 적용하고 기존 임대는 마지막 반환까지 집계합니다.
    public void SetLimitBytes(long limitBytes)
    {
        if (limitBytes <= 0) throw new ArgumentOutOfRangeException(nameof(limitBytes));
        lock (_sync) _limit = limitBytes;
        NotifyReclaimable();
    }

    // 선택적 렌더가 사용하지 못하는 전체 편집창의 필수 작업 공간을 지정합니다.
    public void SetOptionalReserve(long bytes)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        lock (_sync) _optionalReserve = bytes;
        NotifyReclaimable();
    }

    // 메모리 압력과 설정 축소 중에는 선택적 렌더의 신규 예약을 중단합니다.
    public void SetOptionalAllocationsPaused(bool paused)
    {
        lock (_sync) _optionalPaused = paused;
        NotifyReclaimable();
    }

    // 이전 회수 콜백 계약을 유지하여 독립 예산 사용자도 그대로 동작하게 합니다.
    public IDisposable RegisterReclaimer(Action<long> reclaim)
    {
        var item = new Reclaimer(NextUseSequence(), null, null, reclaim);
        lock (_sync) _reclaimers.Add(item);
        return new ReleaseAction(() => { lock (_sync) _reclaimers.Remove(item); });
    }

    // 각 창의 가장 오래된 후보를 조회하고 같은 후보인지 확인한 후 회수합니다.
    public IDisposable RegisterReclaimer(Func<(long Sequence, bool Protected)?> candidate, Func<long, bool> reclaim)
    {
        var item = new Reclaimer(NextUseSequence(), candidate, reclaim, null);
        lock (_sync) _reclaimers.Add(item);
        return new ReleaseAction(() => { lock (_sync) _reclaimers.Remove(item); });
    }

    // 전역 잠금 밖에서 보호 여부와 실사용 순서를 비교하며 같은 순번은 창별로 순환합니다.
    public void Reclaim(long bytes, bool includeProtected = true)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        _parent?.Reclaim(bytes, includeProtected);
        Reclaimer[] callbacks;
        lock (_sync) callbacks = _reclaimers.ToArray();
        foreach (var callback in callbacks)
        {
            if (LimitBytes - UsedBytes >= bytes) return;
            callback.Legacy?.Invoke(bytes);
        }
        var failed = new HashSet<long>();
        while (LimitBytes - UsedBytes < bytes)
        {
            Reclaimer? chosen = null;
            (long Sequence, bool Protected) best = default;
            foreach (var callback in callbacks)
            {
                if (failed.Contains(callback.Id) || callback.Candidate?.Invoke() is not { } value ||
                    (!includeProtected && value.Protected)) continue;
                if (chosen is null || value.Protected.CompareTo(best.Protected) < 0 ||
                    (value.Protected == best.Protected && (value.Sequence < best.Sequence ||
                    (value.Sequence == best.Sequence && CompareRotation(callback.Id, chosen.Id) < 0))))
                { chosen = callback; best = value; }
            }
            if (chosen is null) return;
            if (chosen.Reclaim!(best.Sequence)) { Interlocked.Exchange(ref _lastReclaimer, chosen.Id); failed.Clear(); }
            else failed.Add(chosen.Id);
        }
    }

    // 마지막 회수 창 다음부터 동일 우선순위 후보를 공평하게 선택합니다.
    private int CompareRotation(long first, long second)
    {
        var last = Interlocked.Read(ref _lastReclaimer);
        var firstWrapped = first <= last; var secondWrapped = second <= last;
        return firstWrapped == secondWrapped ? first.CompareTo(second) : firstWrapped.CompareTo(secondWrapped);
    }

    // 실제 할당 전에 자식과 부모 예산을 모두 예약하고 실패 시 어느 쪽도 점유하지 않습니다.
    public bool TryReserve(long bytes, out IDisposable? reservation, long minimumFreeBytes = 0)
    {
        if (bytes <= 0 || minimumFreeBytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        lock (_sync)
        {
            var optional = minimumFreeBytes > 0;
            var reserve = optional ? Math.Max(minimumFreeBytes, _optionalReserve) : 0;
            if ((optional && _optionalPaused) || bytes > _limit - _used || reserve > _limit - _used - bytes)
            { reservation = null; return false; }
            IDisposable? parentReservation = null;
            if (_parent is not null && !_parent.TryReserve(bytes, out parentReservation, minimumFreeBytes))
            { reservation = null; return false; }
            _used += bytes; _peak = Math.Max(_peak, _used);
            reservation = new ReleaseAction(() => { Release(bytes); parentReservation?.Dispose(); });
            return true;
        }
    }

    // 필수 공급은 회수와 반환을 기다리되 불가능한 예약으로 영구 정지하지 않습니다.
    public async Task<IDisposable> ReserveAsync(long bytes, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            while (true)
            {
                timeout.Token.ThrowIfCancellationRequested();
                if (bytes <= 0 || bytes > LimitBytes || (_parent is not null && bytes > _parent.LimitBytes))
                    throw new InvalidOperationException("설정한 RAM 상한보다 미리보기 한 프레임이 큽니다.");
                Task changed;
                lock (_sync) changed = _changed.Task;
                if (TryReserve(bytes, out var reservation)) return reservation!;
                Reclaim(bytes);
                if (TryReserve(bytes, out reservation)) return reservation!;
                await changed.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new InvalidOperationException("미리보기 필수 메모리를 확보하지 못했습니다. RAM 상한을 높이거나 미리보기 화질을 낮춰 주세요."); }
    }

    // 같은 저장소의 마지막 소유권이 끝나면 실제 예약량만 반환합니다.
    private void Release(long bytes)
    {
        lock (_sync) _used -= bytes;
        NotifyReclaimable();
    }

    // 회수·상한·부모 여유 변경을 잠금 밖에서 대기자와 렌더 작업자에게 알립니다.
    public void NotifyReclaimable()
    {
        TaskCompletionSource changed;
        lock (_sync) { changed = _changed; _changed = NewSignal(); }
        changed.TrySetResult();
        AvailabilityChanged?.Invoke();
    }

    // 공유 부모가 폐기된 컨트롤러를 이벤트로 계속 붙잡지 않도록 연결을 끊습니다.
    public void Dispose()
    {
        if (_parent is not null) _parent.AvailabilityChanged -= NotifyReclaimable;
    }

    private sealed record Reclaimer(long Id, Func<(long Sequence, bool Protected)?>? Candidate,
        Func<long, bool>? Reclaim, Action<long>? Legacy);

    private sealed class ReleaseAction(Action release) : IDisposable
    {
        private Action? _release = release;
        // 중복 해제로 예약이 두 번 반환되는 것을 막습니다.
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
