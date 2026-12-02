using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.App.Services;

// 캐시 정책은 Rust가 소유하고 호스트는 픽셀 객체와 화면용 인덱스를 연결합니다.
internal sealed class VideoPreviewFrameCache : IDisposable
{
    internal const int MaximumEntries = 262_144;
    internal const int MaximumIndexPages = 16_384;
    private readonly object _sync = new();
    private readonly NativeFrameCache _native = new();
    private readonly Dictionary<ulong, OwnedBuffer> _buffers = [];
    private VideoPreviewFrameIndex _index = new();
    private readonly VideoPreviewMemoryBudget _budget;
    private readonly IDisposable _registration;
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private NativeFrameCacheStats _stats;
    private VideoPreviewRenderPlan? _plan;
    private bool _disposed, _flushing;
    private ulong _nextBuffer;
    private long _allocatedBytes, _peakBytes;
    public long AllocatedBytes => Interlocked.Read(ref _allocatedBytes);
    public long PeakBytes => Interlocked.Read(ref _peakBytes);
    public long Hits { get { lock (_sync) return _stats.Hits; } }
    public long Misses { get { lock (_sync) return _stats.Misses; } }
    public int Count { get { lock (_sync) return checked((int)_stats.Count); } }
    public int IndexPageCount { get { lock (_sync) return checked((int)_stats.Pages); } }
    public long IndexBytes { get { lock (_sync) return _stats.Pages * 512L; } }
    public long Revision { get { lock (_sync) return _stats.Revision; } }
    public bool HasMetadataCapacity { get { lock (_sync) return _stats.Capacity != 0; } }
    public VideoPreviewMemoryBudget Budget => _budget;
    public Task Completion => _completion.Task;

    // 여러 창의 공유 예산에 Rust가 선택하는 회수 후보를 연결합니다.
    public VideoPreviewFrameCache(VideoPreviewMemoryBudget? budget = null)
    {
        _budget = budget ?? VideoPreviewMemoryBudget.Managed;
        _stats = _native.Execute(0).Stats;
        _registration = _budget.RegisterReclaimer(GetReclaimCandidate, ReclaimCandidate);
    }

    // 불변 내용 구간을 Rust로 전달하고 기존 픽셀의 재사용 판정은 엔진에 맡깁니다.
    public void ApplyPlan(VideoPreviewRenderPlan plan)
    {
        var input = plan.ExportCachePlan();
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _stats = _native.ApplyPlan(input).Stats;
            _plan = plan;
            FlushEvents();
        }
    }

    // 빈 편집본에서도 실행 취소용 픽셀은 보관하고 활성 표시만 비웁니다.
    public void Deactivate()
    {
        lock (_sync) { ObjectDisposedException.ThrowIf(_disposed, this); _plan = null; Run(1); }
    }

    // 원본 삭제에 연결된 현재·과거 키의 무효화를 Rust에 전달합니다.
    public void InvalidateSource(Guid assetId)
    {
        lock (_sync)
            if (!_native.IsClosed) Run(9, key: new(new(assetId, 0, 0, 0, 0, 0), 0, string.Empty));
    }

    // 보관 목록과 유휴 풀의 소유권을 제거하되 진행 중 임대는 보존합니다.
    public void Clear()
    {
        lock (_sync) { _plan = null; if (!_native.IsClosed) Run(2); }
    }

    // 재생 위치 이동은 보호 구간만 바꾸고 기존 캐시는 유지합니다.
    public void SetWindow(VideoPreviewCacheWindow window)
    {
        lock (_sync) if (!_native.IsClosed) Run(3, window.StartFrame, window.EndFrameExclusive);
    }

    // 현재 계획에 맞는 전체 키의 존재 여부만 조회합니다.
    public bool Contains(VideoPreviewFrameKey key)
    {
        lock (_sync) return !_disposed && Run(4, key: Key(key)).Flags != 0;
    }

    // 같은 계획·수정 번호의 완성 범위를 읽고 픽셀과 적중 통계는 건드리지 않습니다.
    public VideoPreviewCacheSnapshot? GetSnapshot(long knownRevision)
    {
        long revision; VideoPreviewRenderPlan? plan; KeyValuePair<long, ulong[]>[] pages;
        lock (_sync)
        {
            if (knownRevision == _stats.Revision) return null;
            revision = _stats.Revision; plan = _plan; pages = _disposed ? [] : _index.Capture();
        }
        var ranges = plan is null ? [] : VideoPreviewFrameIndex.Merge(pages)
            .Select(range => new VideoPreviewCachedRange(plan.PositionAt(range.Start), plan.PositionAt(range.EndExclusive))).ToArray();
        return new(revision, plan, Array.AsReadOnly(ranges));
    }

    // Rust 희소 인덱스에서 다음 미완성 프레임을 검색합니다.
    public long NextMissingFrame(long start, long endExclusive)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        lock (_sync) return _disposed ? Math.Min(start, endExclusive) : _index.NextMissingFrame(start, endExclusive);
    }

    // 조회와 사용 순서·읽기 참조 수를 하나의 Rust 명령으로 갱신합니다.
    public VideoPreviewFrameLease? TryAcquire(VideoPreviewFrameKey key, bool recordAccess = true)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var result = Run(5, flags: recordAccess ? 1u : 0u, key: Key(key));
            return result.Entry == 0 ? null : MakeLease(result);
        }
    }

    // Rust 풀을 먼저 조회하고 부족한 픽셀만 공유 예산에서 예약해 생성합니다.
    public async Task<OwnedBuffer?> RentAsync(int length, bool optional, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (optional && _budget.OptionalAllocationsPaused) return null;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var pooled = Run(15, length).Buffer;
            if (pooled != 0) return _buffers[pooled];
        }
        IDisposable? reservation;
        if (optional)
        {
            if (!_budget.TryReserve(length, out reservation, Math.Min(_budget.LimitBytes, 2L * length))) return null;
        }
        else reservation = await _budget.ReserveAsync(length, token).ConfigureAwait(false);
        ulong id;
        try
        {
            token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                id = checked(++_nextBuffer);
                var allocated = Interlocked.Add(ref _allocatedBytes, length);
                Interlocked.Exchange(ref _peakBytes, Math.Max(PeakBytes, allocated));
            }
        }
        catch { reservation!.Dispose(); throw; }
        NativePixelBuffer? pixels = null;
        try
        {
            pixels = new(length, () => ReleaseAllocation(id, length, reservation!));
            var buffer = new OwnedBuffer(id, pixels);
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _buffers.Add(id, buffer);
            }
            return buffer;
        }
        catch
        {
            if (pixels is null) ReleaseAllocation(id, length, reservation!);
            else ((IDisposable)pixels).Dispose();
            throw;
        }
    }

    // 실제 마지막 픽셀 해제 후 예약·객체 참조와 종료 대기를 정리합니다.
    private void ReleaseAllocation(ulong id, int length, IDisposable reservation)
    {
        try { reservation.Dispose(); }
        catch (Exception error) { _completion.TrySetException(error); throw; }
        finally
        {
            lock (_sync)
            {
                _buffers.Remove(id);
                Interlocked.Add(ref _allocatedBytes, -length);
                if (!_native.IsClosed) Run(19, checked((long)id));
                CompleteIfReleased();
            }
        }
    }

    // 새 렌더의 전체 키를 Rust에 등록하고 중복 결과는 엔진의 풀 정책으로 반환합니다.
    public VideoPreviewFrameLease Publish(VideoPreviewFrameKey key, OwnedBuffer buffer)
    {
        lock (_sync)
        {
            if (_disposed) { buffer.Dispose(); throw new ObjectDisposedException(nameof(VideoPreviewFrameCache)); }
            return MakeLease(Run(6, checked((long)buffer.Id), key: Key(key)));
        }
    }

    // 실패·취소 결과의 보관 여부를 현재 계획과 고정 상태를 바탕으로 Rust에서 결정합니다.
    public void Return(OwnedBuffer buffer)
    {
        lock (_sync)
        {
            if (_native.IsClosed) { buffer.Dispose(); return; }
            ReturnToEngine(buffer);
        }
    }

    // 같은 픽셀 객체에 Rust 읽기 임대의 반환과 복제 동작만 연결합니다.
    private VideoPreviewFrameLease MakeLease(NativeFrameCacheResult result)
    {
        try { return new(_buffers[result.Buffer].Bytes, () => Release(result.Entry), () => Duplicate(result.Entry)); }
        catch { Run(8, checked((long)result.Entry)); throw; }
    }

    // 원래 임대가 유효한 동안 독립적인 읽기 소유권을 추가합니다.
    private VideoPreviewFrameLease Duplicate(ulong entry)
    {
        lock (_sync) return MakeLease(Run(7, checked((long)entry)));
    }

    // 마지막 읽기 반환과 재사용 순서는 Rust가 처리하고 대기자에게 여유를 알립니다.
    private void Release(ulong entry)
    {
        lock (_sync) { Run(8, checked((long)entry)); _budget.NotifyReclaimable(); }
    }

    // 메모리 압력과 실제 고정 상태를 입력으로 전달하며 풀 정책은 호스트에서 계산하지 않습니다.
    private void ReturnToEngine(OwnedBuffer buffer)
    {
        var pixels = buffer.Bytes;
        var flags = (_budget.OptionalAllocationsPaused ? 1u : 0u) | (pixels.IsPinned ? 2u : 0u);
        Run(16, checked((long)buffer.Id), pixels.Length, flags: flags);
        _budget.NotifyReclaimable();
    }

    // 공유 예산이 비교할 가장 오래된 후보와 보호 여부를 Rust에서 받습니다.
    private (long Sequence, bool Protected)? GetReclaimCandidate()
    {
        lock (_sync)
        {
            if (_native.IsClosed) return null;
            var result = Run(10);
            return (result.Flags & 1) == 0 ? null : (result.Value, (result.Flags & 2) != 0);
        }
    }

    // 조회 시점과 같은 후보인지 재확인한 뒤 한 항목을 회수합니다.
    private bool ReclaimCandidate(long sequence)
    {
        lock (_sync) return !_native.IsClosed && Run(11, sequence).Flags != 0;
    }

    // 각 실제 반환 뒤 최신 공유 예산을 전달하여 필요한 만큼만 선행 렌더 공간을 확보합니다.
    public bool TryReclaimForPrefetch(long length)
    {
        lock (_sync)
        {
            if (_native.IsClosed) return false;
            while (true)
            {
                var budget = _budget.Snapshot;
                var result = Run(18, length, budget.LimitBytes, budget.UsedBytes, budget.OptionalReserveBytes,
                    budget.OptionalAllocationsPaused ? 1u : 0u);
                if (result.Value != 2) return result.Value == 1;
            }
        }
    }

    // 명시적 정리 요청에서만 보호 구간 밖의 읽지 않는 프레임을 회수합니다.
    public void TrimOutsideWindow()
    {
        lock (_sync) if (!_native.IsClosed) Run(13);
    }

    // 카탈로그는 닫되 남은 임대와 픽셀 고정이 모두 끝나야 종료 완료를 알립니다.
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true; _plan = null; Run(14); _index.Dispose(); CompleteIfReleased();
        }
        _registration.Dispose();
    }

    // 공개 키의 값을 손실 없이 ABI 구조체로 연결합니다.
    private static NativeFrameCacheKey Key(VideoPreviewFrameKey key) => new(
        new(key.ProjectId, key.Profile.Width, key.Profile.Height, key.Profile.FrameRateNumerator,
            key.Profile.FrameRateDenominator, key.Profile.Divisor), key.FrameIndex, key.SegmentToken);

    // 상태 전이 뒤 실제 픽셀·인덱스 처리는 네이티브 잠금을 벗어나 실행합니다.
    private NativeFrameCacheResult Run(uint kind, long a = 0, long b = 0, long c = 0, long d = 0,
        uint flags = 0, NativeFrameCacheKey? key = null)
    {
        var result = _native.Execute(kind, a, b, c, d, flags, key);
        _stats = result.Stats; FlushEvents(); return result;
    }

    // 재진입 알림에서도 이벤트를 한 번씩 처리하고 새 이벤트는 같은 배치에서 이어서 받습니다.
    private void FlushEvents()
    {
        if (_flushing) return;
        _flushing = true;
        try
        {
            Span<NativeFrameCacheEvent> events = stackalloc NativeFrameCacheEvent[64];
            int count;
            while ((count = _native.Drain(events)) > 0)
            {
                foreach (var item in events[..count])
                {
                    switch (item.Kind)
                    {
                        case 0: if (_buffers.Remove(item.Buffer, out var released)) released.Dispose(); break;
                        case 1: if (_buffers.TryGetValue(item.Buffer, out var returned)) ReturnToEngine(returned); break;
                        case 2: _index.Add(item.Frame); break;
                        case 3: _index.Remove(item.Frame); break;
                        case 4: _index.Dispose(); _index = new(); break;
                        default: throw new InvalidDataException("캐시 반환 이벤트가 유효하지 않습니다.");
                    }
                }
            }
            _stats = _native.Execute(0).Stats;
        }
        finally { _flushing = false; }
        CompleteIfReleased();
    }

    // 마지막 임대와 실제 픽셀 반환 뒤 빈 카탈로그까지 해제합니다.
    private void CompleteIfReleased()
    {
        if (!_disposed || _flushing || _stats.Leases != 0 || AllocatedBytes != 0) return;
        _native.Dispose(); _completion.TrySetResult();
    }

    // 렌더·캐시 사이에서 넘기는 하나의 픽셀 소유권과 불변 식별자입니다.
    internal sealed class OwnedBuffer(ulong id, NativePixelBuffer pixels) : IDisposable
    {
        private NativePixelBuffer? _pixels = pixels;
        public ulong Id { get; } = id;
        public NativePixelBuffer Bytes => _pixels ?? throw new ObjectDisposedException(nameof(OwnedBuffer));
        // 실제 마지막 해제와 예약 반환은 Rust 픽셀 소유권에 맡깁니다.
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _pixels, null) is { } value) ((IDisposable)value).Dispose();
        }
    }
}

// 계획과 구간을 같은 잠금에서 읽어 이전 화질이나 편집본의 표시가 섞이지 않게 합니다.
internal sealed record VideoPreviewCacheSnapshot(long Revision, VideoPreviewRenderPlan? Plan,
    IReadOnlyList<VideoPreviewCachedRange> Ranges);

// 재생기는 읽기만 가능하며 마지막 임대·고정이 끝나야 같은 픽셀을 다시 렌더에 사용합니다.
internal sealed class VideoPreviewFrameLease(NativePixelBuffer buffer, Action release, Func<VideoPreviewFrameLease> duplicate) : IDisposable
{
    private readonly object _sync = new();
    private NativePixelBuffer? _buffer = buffer;
    private Action? _release = release;
    private Func<VideoPreviewFrameLease>? _duplicate = duplicate;
    internal NativePixelBuffer Buffer => _buffer ?? throw new ObjectDisposedException(nameof(VideoPreviewFrameLease));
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
    // 픽셀과 콜백 참조를 모두 끊은 후 공유 저장소를 한 번만 반환합니다.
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
