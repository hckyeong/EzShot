using EzShot.NativeBridge;

namespace EzShot.App.Services;

// 관리 픽셀과 네이티브 복사본을 하나의 상한에 청구하며 필수 공급 공간을 보호합니다.
internal sealed class VideoPreviewMemoryBudget : IDisposable
{
    public static VideoPreviewMemoryBudget Managed => VideoPreviewMemoryController.Shared.Managed;
    public static VideoPreviewMemoryBudget Native => VideoPreviewMemoryController.Shared.Native;
    public static VideoPreviewMemoryBudget NativeAudio => VideoPreviewMemoryController.Shared.NativeAudio;
    private readonly object _sync = new();
    private readonly List<Reclaimer> _reclaimers = [];
    private readonly VideoPreviewMemoryBudget? _parent;
    private readonly NativeMemoryBudget _native;
    private TaskCompletionSource _changed = NewSignal();
    public long LimitBytes => _native.Snapshot().LimitBytes;
    public long UsedBytes => _native.Snapshot().UsedBytes;
    public long PeakBytes => _native.Snapshot().PeakBytes;
    public long OptionalReserveBytes => _native.Snapshot().OptionalReserveBytes;
    public bool OptionalAllocationsPaused => _native.Snapshot().OptionalAllocationsPaused;
    internal NativeMemoryBudgetSnapshot Snapshot => _native.Snapshot();
    public event Action? AvailabilityChanged;

    // 자식의 별도 공급 상한을 유지하면서 모든 예약을 공통 부모에도 청구합니다.
    internal VideoPreviewMemoryBudget(long limitBytes, VideoPreviewMemoryBudget? parent = null)
    {
        if (limitBytes <= 0) throw new ArgumentOutOfRangeException(nameof(limitBytes));
        _native = new(limitBytes, parent?._native); _parent = parent;
        if (parent is not null) parent.AvailabilityChanged += NotifyReclaimable;
    }

    // 잠금 안에서 대기자의 연속 작업이 실행되지 않는 변경 신호를 만듭니다.
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // 실제 조회 시점만 모든 창에서 비교 가능한 순번으로 기록합니다.
    public long NextUseSequence() => NativeMemoryBudget.NextUseSequence();

    // 상한 변경 즉시 신규 예약에 적용하고 기존 임대는 마지막 반환까지 집계합니다.
    public void SetLimitBytes(long limitBytes)
    {
        if (limitBytes <= 0) throw new ArgumentOutOfRangeException(nameof(limitBytes));
        _native.SetLimit(limitBytes);
        NotifyReclaimable();
    }

    // 선택적 렌더가 사용하지 못하는 전체 편집창의 필수 작업 공간을 지정합니다.
    public void SetOptionalReserve(long bytes)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        _native.SetOptionalReserve(bytes);
        NotifyReclaimable();
    }

    // 메모리 압력과 설정 축소 중에는 선택적 렌더의 신규 예약을 중단합니다.
    public void SetOptionalAllocationsPaused(bool paused)
    {
        _native.SetOptionalPaused(paused);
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

    // 잠금 밖에서 후보를 모으고 Rust가 선택한 순서대로 관리 버퍼를 반환합니다.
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
        var candidates = new NativeMemoryReclaimCandidate[callbacks.Length];
        var eligible = new Reclaimer[callbacks.Length];
        while (LimitBytes - UsedBytes < bytes)
        {
            var count = 0;
            foreach (var callback in callbacks)
            {
                if (failed.Contains(callback.Id) || callback.Candidate?.Invoke() is not { } value) continue;
                eligible[count] = callback;
                candidates[count++] = new(callback.Id, value.Sequence, value.Protected);
            }
            var index = _native.ChooseReclaimer(candidates.AsSpan(0, count), includeProtected);
            if (index < 0) return;
            var chosen = eligible[index];
            if (chosen.Reclaim!(candidates[index].Sequence)) { _native.MarkReclaimed(chosen.Id); failed.Clear(); }
            else failed.Add(chosen.Id);
        }
    }

    // 실제 할당 전에 자식과 부모 예산을 모두 예약하고 실패 시 어느 쪽도 점유하지 않습니다.
    public bool TryReserve(long bytes, out IDisposable? reservation, long minimumFreeBytes = 0)
    {
        if (bytes <= 0 || minimumFreeBytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        var nativeReservation = _native.TryReserve(bytes, minimumFreeBytes);
        if (nativeReservation is null) { reservation = null; return false; }
        try
        {
            reservation = new ReleaseAction(() => { nativeReservation.Dispose(); NotifyReleased(); });
            return true;
        }
        catch { nativeReservation.Dispose(); throw; }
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

    // Rust가 전체 계층의 예약을 반환한 뒤 호스트 대기자에게 여유를 알립니다.
    private void NotifyReleased()
    {
        NotifyReclaimable();
        _parent?.NotifyReleased();
    }

    // 회수·상한·부모 여유 변경을 잠금 밖에서 대기자와 렌더 작업자에게 알립니다.
    public void NotifyReclaimable()
    {
        TaskCompletionSource changed;
        lock (_sync) { changed = _changed; _changed = NewSignal(); }
        changed.TrySetResult();
        AvailabilityChanged?.Invoke();
    }

    // 기존 종료 계약대로 구독을 끊고 계수 상태는 남은 예약·조회와 함께 수명을 유지합니다.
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
