using EzShot.Core.VideoEditing;

namespace EzShot.App.Services;

// 완성 프레임의 소유권과 읽기 임대를 분리하는 바이트 제한 캐시입니다.
internal sealed class VideoPreviewFrameCache : IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<VideoPreviewFrameKey, Entry> _entries = [];
    private readonly LinkedList<Entry> _lru = [];
    private VideoPreviewFrameIndex _index = new();
    internal const int MaximumEntries = 262_144;
    internal const int MaximumIndexPages = 16_384;
    private readonly Dictionary<int, Stack<OwnedBuffer>> _pool = [];
    private readonly VideoPreviewMemoryBudget _budget;
    private readonly IDisposable _registration;
    private VideoPreviewRenderPlan? _plan;
    private VideoPreviewCacheWindow _window;
    private bool _disposed;
    private int _pooled;
    private long _revision;
    private long _allocatedBytes, _peakBytes;
    public long AllocatedBytes => Interlocked.Read(ref _allocatedBytes);
    public long PeakBytes => Interlocked.Read(ref _peakBytes);
    private int _leases;
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public long Hits { get; private set; }
    public long Misses { get; private set; }
    public int Count { get { lock (_sync) return _entries.Count; } }
    public int IndexPageCount { get { lock (_sync) return _index.PageCount; } }
    public long IndexBytes { get { lock (_sync) return _index.PageCount * 512L; } }
    public long Revision { get { lock (_sync) return _revision; } }
    // 과거 항목을 회수할 수 있는 경우도 새 프레임의 메타데이터 여유로 계산합니다.
    public bool HasMetadataCapacity { get { lock (_sync) return _index.PageCount < MaximumIndexPages &&
        (_entries.Count < MaximumEntries || _lru.Any(e => !e.Active && e.References == 0)); } }
    public VideoPreviewMemoryBudget Budget => _budget;
    public Task Completion => _completion.Task;

    // 여러 창이 같은 관리 메모리 상한을 공유하도록 구성합니다.
    public VideoPreviewFrameCache(VideoPreviewMemoryBudget? budget = null)
    {
        _budget = budget ?? VideoPreviewMemoryBudget.Managed;
        _registration = _budget.RegisterReclaimer(GetReclaimCandidate, ReclaimCandidate);
    }

    // 과거 버퍼는 같은 예산에 보관하고 현재 계획의 완성 인덱스만 다시 구성합니다.
    public void ApplyPlan(VideoPreviewRenderPlan plan)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _plan = plan;
            _revision++;
            _index = new();
            var pages = new HashSet<long>();
            foreach (var entry in _entries.Values.ToArray())
            {
                entry.Active = plan.IsValid(entry.Key);
                if (!entry.Active) continue;
                var page = entry.Key.FrameIndex >> 12;
                if (pages.Count >= MaximumIndexPages && !pages.Contains(page)) { entry.Active = false; Remove(entry); continue; }
                pages.Add(page);
                _index.Add(entry.Key.FrameIndex);
            }
            foreach (var length in _pool.Keys.Where(length => length != plan.Profile.FrameBytes).ToArray())
            {
                foreach (var buffer in _pool[length]) { buffer.Dispose(); _pooled--; }
                _pool.Remove(length);
            }
        }
    }

    // 빈 편집본에서도 되돌리기용 픽셀을 유지하되 현재 완성 표시는 비웁니다.
    public void Deactivate()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _plan = null; _index = new(); _revision++;
            foreach (var entry in _entries.Values) entry.Active = false;
        }
    }

    // 삭제한 원본을 사용하는 현재·과거 프레임을 제거하고 기존 임대의 수명은 보존합니다.
    public void InvalidateSource(Guid assetId)
    {
        lock (_sync)
            foreach (var entry in _entries.Values.Where(e => e.Sources.Contains(assetId)).ToArray()) Remove(entry);
    }

    // 빈 프로젝트나 삭제된 소스의 픽셀을 창이 열린 동안에도 정리합니다.
    public void Clear()
    {
        lock (_sync)
        {
            _plan = null;
            _revision++;
            foreach (var entry in _entries.Values.ToArray()) Remove(entry);
            ClearPool();
        }
    }

    // 가까운 재생 구간을 퇴거 후보보다 우선 보호합니다.
    public void SetWindow(VideoPreviewCacheWindow window)
    {
        lock (_sync) _window = window;
    }

    // 존재 여부만 확인하며 실제 사용 순서나 적중 통계를 바꾸지 않습니다.
    public bool Contains(VideoPreviewFrameKey key)
    {
        lock (_sync) return !_disposed && _plan?.IsValid(key) == true && _entries.ContainsKey(key);
    }

    // 변경된 경우에만 완성 프레임의 연속 구간을 복사하며 픽셀·임대·적중 통계는 건드리지 않습니다.
    public VideoPreviewCacheSnapshot? GetSnapshot(long knownRevision)
    {
        long revision;
        VideoPreviewRenderPlan? plan;
        KeyValuePair<long, ulong[]>[] pages;
        lock (_sync)
        {
            if (knownRevision == _revision) return null;
            revision = _revision; plan = _plan; pages = _index.Capture();
        }
        var ranges = plan is null ? [] : VideoPreviewFrameIndex.Merge(pages)
            .Select(range => new VideoPreviewCachedRange(plan.PositionAt(range.Start), plan.PositionAt(range.EndExclusive))).ToArray();
        return new(revision, plan, Array.AsReadOnly(ranges));
    }

    // 전체 키 순회 없이 다음 미완성 프레임을 검색합니다.
    public long NextMissingFrame(long start, long endExclusive)
    {
        lock (_sync) return _index.NextMissingFrame(start, endExclusive);
    }

    // 조회한 저장소를 고정하여 임대 중 퇴거나 재사용을 막습니다.
    public VideoPreviewFrameLease? TryAcquire(VideoPreviewFrameKey key, bool recordAccess = true)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_entries.TryGetValue(key, out var entry)) { if (recordAccess) Misses++; return null; }
            if (recordAccess)
            {
                Hits++;
                entry.Sequence = _budget.NextUseSequence();
                if (entry.Node is not null) { _lru.Remove(entry.Node); entry.Node = _lru.AddLast(entry); }
            }
            return Acquire(entry);
        }
    }

    // 실제 용량을 먼저 예약한 뒤에만 정확한 길이의 렌더 버퍼를 만듭니다.
    public async Task<OwnedBuffer?> RentAsync(int length, bool optional, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (optional && _budget.OptionalAllocationsPaused) return null;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pool.TryGetValue(length, out var buffers) && buffers.TryPop(out var buffer))
            { _pooled--; return buffer; }
        }
        IDisposable? reservation;
        if (optional)
        {
            if (!_budget.TryReserve(length, out reservation, Math.Min(_budget.LimitBytes, 2L * length))) return null;
        }
        else reservation = await _budget.ReserveAsync(length, token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            lock (_sync) ObjectDisposedException.ThrowIf(_disposed, this);
            var bytes = GC.AllocateUninitializedArray<byte>(length);
            var allocated = Interlocked.Add(ref _allocatedBytes, length);
            Interlocked.Exchange(ref _peakBytes, Math.Max(PeakBytes, allocated));
            return new OwnedBuffer(bytes, reservation!, () => Interlocked.Add(ref _allocatedBytes, -length));
        }
        catch { reservation!.Dispose(); throw; }
    }

    // 등록된 불변 버퍼를 반환하며 취소된 이전 계획의 결과는 캐시에 남기지 않습니다.
    public VideoPreviewFrameLease Publish(VideoPreviewFrameKey key, OwnedBuffer buffer)
    {
        lock (_sync)
        {
            if (_disposed) { buffer.Dispose(); throw new ObjectDisposedException(nameof(VideoPreviewFrameCache)); }
            if (_entries.TryGetValue(key, out var existing)) { Recycle(buffer); return Acquire(existing); }
            while (_entries.Count >= MaximumEntries)
            {
                var old = _lru.FirstOrDefault(e => !e.Active && e.References == 0);
                if (old is null) break;
                Remove(old);
            }
            var entry = new Entry(key, buffer) { Retained = _plan?.IsValid(key) == true && HasMetadataCapacity,
                Active = _plan?.IsValid(key) == true, Sources = _plan?.GetSources(key).ToArray() ?? [] };
            if (entry.Retained) { _entries.Add(key, entry); _index.Add(key.FrameIndex); entry.Node = _lru.AddFirst(entry); _revision++; }
            return Acquire(entry);
        }
    }

    // 실패하거나 취소된 렌더 버퍼를 한정된 유휴 풀로 돌립니다.
    public void Return(OwnedBuffer buffer)
    {
        lock (_sync) Recycle(buffer);
    }

    // 참조 수를 증가시켜 실제 사용 순서는 유지하면서 퇴거를 막습니다.
    private VideoPreviewFrameLease Acquire(Entry entry)
    {
        entry.References++;
        _leases++;
        return new(entry.Buffer.Bytes, () => Release(entry), () => Duplicate(entry));
    }

    // 공유 렌더 결과를 서로 독립적으로 반환할 수 있는 임대로 나눕니다.
    private VideoPreviewFrameLease Duplicate(Entry entry)
    {
        lock (_sync)
        {
            if (entry.References <= 0) throw new ObjectDisposedException(nameof(VideoPreviewFrameLease));
            return Acquire(entry);
        }
    }

    // 마지막 읽기가 끝나면 기존 사용 순서를 유지하고 무효 버퍼만 풀에 돌립니다.
    private void Release(Entry entry)
    {
        lock (_sync)
        {
            _leases--;
            if (--entry.References != 0) return;
            if (!entry.Retained || _disposed) Recycle(entry.Buffer);
            if (_disposed && _leases == 0) _completion.TrySetResult();
            _budget.NotifyReclaimable();
        }
    }

    // 조회에서는 즉시 제거하되 사용 중인 픽셀의 소유권은 유지합니다.
    private void Remove(Entry entry, bool recycle = false)
    {
        _entries.Remove(entry.Key);
        if (entry.Active) _index.Remove(entry.Key.FrameIndex);
        _revision++;
        entry.Retained = false;
        if (entry.Node is not null) { _lru.Remove(entry.Node); entry.Node = null; }
        if (entry.References == 0)
        {
            if (recycle) Recycle(entry.Buffer);
            else entry.Buffer.Dispose();
        }
    }

    // 풀도 예산에 포함하며 다른 해상도의 유휴 배열을 무한히 보관하지 않습니다.
    private void Recycle(OwnedBuffer buffer)
    {
        if (_disposed || _budget.OptionalAllocationsPaused || _pooled >= 2 || _plan?.Profile.FrameBytes != buffer.Bytes.Length)
        { buffer.Dispose(); return; }
        if (!_pool.TryGetValue(buffer.Bytes.Length, out var buffers)) _pool.Add(buffer.Bytes.Length, buffers = []);
        buffers.Push(buffer); _pooled++;
        _budget.NotifyReclaimable();
    }

    // 유휴 버퍼의 실제 용량을 전역 예산으로 반환합니다.
    private void ClearPool()
    {
        foreach (var buffer in _pool.Values.SelectMany(v => v)) buffer.Dispose();
        _pool.Clear(); _pooled = 0;
    }

    // 전역 예산이 비교할 가장 오래된 미사용 후보를 읽습니다.
    private (long Sequence, bool Protected)? GetReclaimCandidate()
    {
        lock (_sync)
        {
            if (_pooled > 0) return (0, false);
            var entry = FindCandidate(false) ?? FindCandidate(true);
            return entry is null ? null : (entry.Sequence, entry.Active && _window.Contains(entry.Key.FrameIndex));
        }
    }

    // 실사용 순서를 유지한 목록에서 보호 여부에 맞는 회수 후보를 찾습니다.
    private Entry? FindCandidate(bool protect)
    {
        if (!protect)
            foreach (var entry in _lru)
                if (entry.References == 0 && !entry.Active) return entry;
        foreach (var entry in _lru)
            if (entry.References == 0 && entry.Active && _window.Contains(entry.Key.FrameIndex) == protect) return entry;
        return null;
    }

    // 조회 이후에도 같은 후보가 남아 있을 때 한 항목만 반환합니다.
    private bool ReclaimCandidate(long sequence)
    {
        lock (_sync)
        {
            if (_pooled > 0 && sequence == 0) { ClearPool(); return true; }
            var entry = FindCandidate(false) ?? FindCandidate(true);
            if (entry is null || entry.Sequence != sequence) return false;
            Remove(entry);
            return true;
        }
    }

    // 선행 렌더에 필요한 공간만 현재 창의 보호 구간 밖에서 확보합니다.
    public bool TryReclaimForPrefetch(long length)
    {
        lock (_sync)
        {
            if (_budget.OptionalAllocationsPaused) return false;
            var required = length + Math.Max(_budget.OptionalReserveBytes, Math.Min(_budget.LimitBytes, 2 * length));
            if (_budget.LimitBytes - _budget.UsedBytes >= required) return true;
            ClearPool();
            while (_budget.LimitBytes - _budget.UsedBytes < required)
            {
                var entry = FindCandidate(false);
                if (entry is null) return false;
                Remove(entry);
            }
            return true;
        }
    }

    // 앞으로 준비할 구간 밖을 비워 선택적 렌더의 여유를 확보합니다.
    public void TrimOutsideWindow()
    {
        lock (_sync)
        {
            foreach (var entry in _lru.Where(e => e.References == 0 && (!e.Active || !_window.Contains(e.Key.FrameIndex))).ToArray()) Remove(entry, recycle: true);
        }
    }

    // 창 종료 후 남은 임대가 반환될 때까지 사용 중 배열은 재사용하지 않습니다.
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _plan = null;
            _revision++;
            foreach (var entry in _entries.Values.ToArray()) Remove(entry);
            ClearPool();
            if (_leases == 0) _completion.TrySetResult();
        }
        _registration.Dispose();
    }

    internal sealed class OwnedBuffer(byte[] bytes, IDisposable reservation, Action? returned = null) : IDisposable
    {
        private IDisposable? _reservation = reservation;
        private byte[]? _bytes = bytes;
        private Action? _returned = returned;
        public byte[] Bytes => _bytes ?? throw new ObjectDisposedException(nameof(OwnedBuffer));
        // 실제 배열의 예산은 풀에서 폐기할 때 한 번만 반환합니다.
        public void Dispose()
        {
            Interlocked.Exchange(ref _bytes, null);
            Interlocked.Exchange(ref _reservation, null)?.Dispose();
            Interlocked.Exchange(ref _returned, null)?.Invoke();
        }
    }

    private sealed class Entry(VideoPreviewFrameKey key, OwnedBuffer buffer)
    {
        public VideoPreviewFrameKey Key { get; } = key;
        public OwnedBuffer Buffer { get; } = buffer;
        public int References;
        public long Sequence;
        public bool Retained;
        public bool Active;
        public Guid[] Sources = [];
        public LinkedListNode<Entry>? Node;
    }
}

// 계획과 구간을 같은 잠금에서 읽어 이전 화질이나 편집본의 표시가 섞이지 않게 합니다.
internal sealed record VideoPreviewCacheSnapshot(long Revision, VideoPreviewRenderPlan? Plan,
    IReadOnlyList<VideoPreviewCachedRange> Ranges);

// 재생기는 읽기만 가능하며 마지막 임대가 끝나야 같은 배열을 다시 렌더에 사용합니다.
internal sealed class VideoPreviewFrameLease(byte[] buffer, Action release, Func<VideoPreviewFrameLease> duplicate) : IDisposable
{
    private readonly object _sync = new();
    private byte[]? _buffer = buffer;
    private Action? _release = release;
    private Func<VideoPreviewFrameLease>? _duplicate = duplicate;
    internal byte[] Buffer => _buffer ?? throw new ObjectDisposedException(nameof(VideoPreviewFrameLease));
    public ReadOnlyMemory<byte> Pixels => Buffer;
    // 원본 반환과 복제가 경합해도 독립 임대의 소유권을 보장합니다.
    internal VideoPreviewFrameLease Duplicate()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_duplicate is null, this);
            return _duplicate();
        }
    }
    // 배열과 콜백 참조를 모두 끊은 후 공유 저장소를 한 번만 반환합니다.
    public void Dispose()
    {
        Action? release;
        lock (_sync)
        {
            release = _release; _release = null; _duplicate = null; _buffer = null;
        }
        release?.Invoke();
    }
}
