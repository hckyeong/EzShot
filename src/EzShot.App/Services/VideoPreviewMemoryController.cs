namespace EzShot.App.Services;

// 모든 편집창의 필수 공급 공간과 운영체제 메모리 압력을 함께 관리합니다.
internal sealed class VideoPreviewMemoryController : IDisposable
{
    private const long MiB = 1024L * 1024;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly Func<VideoPreviewMemoryStatus> _statusProvider;
    private readonly Dictionary<long, (long FrameBytes, bool HasAudio, long ScratchBytes)> _sessions = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Timer? _monitor;
    private TaskCompletionSource _changed = NewSignal();
    private VideoPreviewMemoryStatus _lastStatus;
    private VideoPreviewMemoryState? _published;
    private int _percent = 20, _healthySamples, _windows, _sampling;
    private long _nextSession;
    private bool _available, _pressure, _reducing, _disposed, _initialized;
    public static VideoPreviewMemoryController Shared { get; } = CreateShared();
    public VideoPreviewMemoryBudget Managed { get; }
    public VideoPreviewMemoryBudget Native { get; }
    public VideoPreviewMemoryBudget NativeAudio { get; }
    public event EventHandler? Changed;
    public VideoPreviewMemoryState State
    {
        get { lock (_sync) return new(_percent, _lastStatus.TotalPhysicalBytes, Managed.LimitBytes,
            Managed.UsedBytes, _reducing, _available, _pressure); }
    }

    // 예산과 상태 공급자를 주입하여 실제 운영체제와 결정적 검사를 같은 경로로 처리합니다.
    internal VideoPreviewMemoryController(VideoPreviewMemoryBudget managed, VideoPreviewMemoryBudget native,
        VideoPreviewMemoryBudget nativeAudio, Func<VideoPreviewMemoryStatus> statusProvider, bool autoMonitor = false)
    {
        Managed = managed; Native = native; NativeAudio = nativeAudio; _statusProvider = statusProvider;
        Managed.AvailabilityChanged += OnAvailabilityChanged;
        SampleMemoryPressure();
        if (autoMonitor) _monitor = new Timer(_ => SampleMemoryPressure(), null, Timeout.Infinite, Timeout.Infinite);
    }

    // 비동기 대기자를 호출 스레드 밖에서 깨우는 신호를 만듭니다.
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // 공유 예산은 컨트롤러가 직접 만들어 정적 속성 사이의 순환 초기화를 피합니다.
    private static VideoPreviewMemoryController CreateShared()
    {
        var managed = new VideoPreviewMemoryBudget(512 * MiB);
        return new(managed, new(512 * MiB, managed), new(8 * MiB, managed), VideoPreviewMemoryStatus.Read, true);
    }

    // 예약마다 화면 이벤트를 발생시키지 않고 공간 대기자에게만 변경을 전달합니다.
    private void OnAvailabilityChanged() => Interlocked.Exchange(ref _changed, NewSignal()).TrySetResult();

    // 세션 등록 전에 저장된 비율을 검증하고 초기 상한을 적용합니다.
    public void InitializePercent(int percent)
    {
        ValidatePercent(percent);
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_initialized) return;
            _initialized = true;
            _percent = percent;
            if (_available) Managed.SetLimitBytes(CalculateEffectiveLimit(percent));
            UpdateSessionBudgets();
        }
        PublishState();
    }

    // 비율 변경을 직렬화하고 백그라운드 회수·힙 반환이 끝나야 적용을 완료합니다.
    public async Task SetPercentAsync(int percent, CancellationToken token = default)
    {
        ValidatePercent(percent);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        await _operations.WaitAsync(linked.Token).ConfigureAwait(false);
        int previousPercent = 0;
        var started = false;
        try
        {
            var reclaim = RefreshMemoryStatus();
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (!_available) throw new InvalidOperationException("시스템 메모리 정보를 읽을 수 없어 비율을 변경할 수 없습니다.");
                var limit = CalculateEffectiveLimit(percent);
                if (RequiredBytes() > CalculateLimit(percent)) throw new InvalidOperationException("현재 편집창의 필수 프레임 공급 공간보다 작은 메모리 비율입니다.");
                previousPercent = _percent; started = true;
                _reducing = true; Managed.SetOptionalAllocationsPaused(true);
                Managed.SetLimitBytes(limit); _percent = percent; UpdateSessionBudgets();
            }
            PublishState();
            var before = Managed.UsedBytes;
            await Task.Run(async () => { ReclaimMemory(reclaim); await WaitForSpaceAsync(0, linked.Token).ConfigureAwait(false); }, linked.Token).ConfigureAwait(false);
            var released = Math.Max(0, before - Managed.UsedBytes);
            if (released >= 256 * MiB) await VideoPreviewMemoryRelease.RequestAsync(released).ConfigureAwait(false);
        }
        catch
        {
            if (started) lock (_sync)
            {
                _percent = previousPercent; Managed.SetLimitBytes(CalculateEffectiveLimit(previousPercent)); UpdateSessionBudgets();
            }
            throw;
        }
        finally
        {
            if (started) lock (_sync)
            {
                _reducing = false; UpdateOptionalPause();
            }
            _operations.Release();
            PublishState();
        }
    }

    // 실제 창이 열려 있는 동안만 메모리 감시를 활성화합니다.
    public IDisposable RegisterWindow()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _windows++; UpdateMonitor();
        }
        SampleMemoryPressure(); PublishState();
        return new WindowRegistration(this);
    }

    // 마지막 창과 종료 대기 세션이 모두 사라지면 주기 감시를 멈춥니다.
    private void ReleaseWindow()
    {
        lock (_sync) { _windows--; UpdateMonitor(); }
        PublishState();
    }

    // 주입 검사에서는 타이머를 생성하지 않고 실제 사용 중인 컨트롤러만 감시합니다.
    private void UpdateMonitor()
    {
        if (_disposed) return;
        var active = _windows > 0 || _sessions.Count > 0;
        _monitor?.Change(active ? 1000 : Timeout.Infinite, active ? 1000 : Timeout.Infinite);
    }

    // 필수 공간을 보호하되 같은 창이 이미 예약한 표시 공간은 신규 여유 요구에서 제외합니다.
    public async Task<IDisposable> RegisterSessionAsync(long frameBytes, bool hasAudio, CancellationToken token = default,
        long scratchBytes = 0, long retainedBytes = 0)
    {
        var audioBytes = hasAudio ? 128 * 1024 : 0;
        if (scratchBytes < 0 || scratchBytes > long.MaxValue - audioBytes) throw new ArgumentOutOfRangeException(nameof(scratchBytes));
        if (retainedBytes < 0 || retainedBytes > scratchBytes) throw new ArgumentOutOfRangeException(nameof(retainedBytes));
        if (frameBytes <= 0 || frameBytes > (long.MaxValue - audioBytes - scratchBytes) / 4) throw new ArgumentOutOfRangeException(nameof(frameBytes));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        await _operations.WaitAsync(linked.Token).ConfigureAwait(false);
        long id = 0, required = 0;
        try
        {
            var reclaim = RefreshMemoryStatus();
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_lastStatus.TotalPhysicalBytes == 0) throw new InvalidOperationException("시스템 메모리 총량을 읽을 수 없어 미리보기 메모리를 확보할 수 없습니다.");
                required = checked(4 * frameBytes + audioBytes + scratchBytes);
                if (required > Managed.LimitBytes - RequiredBytes()) throw new InvalidOperationException("설정한 RAM 예산으로 새 편집창의 필수 프레임 버퍼와 효과 작업 공간을 확보할 수 없습니다.");
                id = ++_nextSession; _sessions.Add(id, (frameBytes, hasAudio, scratchBytes)); UpdateSessionBudgets(); UpdateMonitor();
            }
            await Task.Run(async () => { ReclaimMemory(reclaim); await WaitForSpaceAsync(required - retainedBytes, linked.Token).ConfigureAwait(false); }, linked.Token).ConfigureAwait(false);
            return new Session(this, id);
        }
        catch
        {
            if (id != 0) ReleaseSession(id);
            throw;
        }
        finally { _operations.Release(); PublishState(); }
    }

    // 최대 5초 동안 회수 가능 상태 변화만 기다리며 필수 공간을 확보합니다.
    private async Task WaitForSpaceAsync(long freeBytes, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            while (true)
            {
                timeout.Token.ThrowIfCancellationRequested();
                var changed = Volatile.Read(ref _changed).Task;
                Managed.Reclaim(freeBytes);
                if (Managed.LimitBytes - Managed.UsedBytes >= freeBytes) return;
                await changed.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("사용 중인 프레임이 반환되지 않아 5초 안에 RAM 공간을 확보하지 못했습니다."); }
    }

    // 종료된 창의 필수 보호 공간을 제거하고 네이티브 상한을 다시 계산합니다.
    private void ReleaseSession(long id)
    {
        lock (_sync) { if (!_sessions.Remove(id)) return; UpdateSessionBudgets(); UpdateMonitor(); }
        PublishState();
    }

    // 등록된 모든 창의 프레임·오디오·효과 작업 공간을 필수 보호 바이트로 합산합니다.
    private long RequiredBytes() => _sessions.Values.Sum(session => checked(4 * session.FrameBytes +
        (session.HasAudio ? 128 * 1024 : 0) + session.ScratchBytes));

    // 전체 예산 안에서 네이티브 상한과 선택적 렌더의 필수 보호치를 갱신합니다.
    private void UpdateSessionBudgets()
    {
        Managed.SetOptionalReserve(RequiredBytes());
        var nativeBytes = _sessions.Values.Sum(session => checked(2 * session.FrameBytes));
        Native.SetLimitBytes(Math.Max(1, Math.Min(Managed.LimitBytes, Math.Max(512 * MiB, nativeBytes))));
        NativeAudio.SetLimitBytes(Math.Max(1, Math.Min(Managed.LimitBytes, 8 * MiB)));
    }

    // 실제 RAM 크기에 대한 사용자 비율을 오버플로 없이 계산합니다.
    private long CalculateLimit(int percent) => Math.Max(1, (long)((decimal)_lastStatus.TotalPhysicalBytes * percent / 100));

    // 이미 소유한 바이트에 운영체제 안전 여유만 더해 실제 할당 가능한 상한을 계산합니다.
    private long CalculateEffectiveLimit(int percent)
    {
        var physicalReserve = Math.Max(512 * MiB, Math.Min(2 * 1024 * MiB, _lastStatus.TotalPhysicalBytes / 20));
        var commitReserve = Math.Min(1024 * MiB, _lastStatus.TotalPhysicalBytes / 20);
        var headroom = Math.Max(0, Math.Min(_lastStatus.AvailablePhysicalBytes - physicalReserve,
            _lastStatus.AvailableCommitBytes - commitReserve));
        return Math.Max(1, (long)Math.Min(CalculateLimit(percent), (decimal)Managed.UsedBytes + headroom));
    }

    // 입력 비율을 사용자에게 명확한 범위 오류로 보고합니다.
    private static void ValidatePercent(int percent)
    {
        if (percent is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(percent), "RAM 비율은 1~100% 범위여야 합니다.");
    }

    // 감시 한 번마다 압력을 판정하며 회복 여유가 세 번 이어진 뒤 선행 렌더를 재개합니다.
    public void SampleMemoryPressure()
    {
        if (Interlocked.Exchange(ref _sampling, 1) != 0) return;
        try { ReclaimMemory(RefreshMemoryStatus()); PublishState(); }
        finally { Volatile.Write(ref _sampling, 0); }
    }

    // 신선한 운영체제 상태로 유효 상한을 정하되 실제 회수는 호출자가 백그라운드에서 수행합니다.
    private long RefreshMemoryStatus()
    {
        VideoPreviewMemoryStatus status;
        try { status = _statusProvider(); }
        catch { status = new(0, 0, 0, false); }
        long reclaim = 0;
        lock (_sync)
        {
            if (_disposed) return 0;
            _available = status.Available && status.TotalPhysicalBytes > 0 && status.AvailablePhysicalBytes >= 0 && status.AvailableCommitBytes >= 0;
            if (!_available) { _healthySamples = 0; UpdateOptionalPause(); }
            else
            {
                _lastStatus = status;
                var limit = CalculateEffectiveLimit(_percent);
                if (Managed.LimitBytes != limit) { Managed.SetLimitBytes(limit); UpdateSessionBudgets(); }
                var physicalReserve = Math.Max(512 * MiB, Math.Min(2 * 1024 * MiB, status.TotalPhysicalBytes / 20));
                var commitReserve = Math.Min(1024 * MiB, status.TotalPhysicalBytes / 20);
                var deficit = Math.Max(physicalReserve - status.AvailablePhysicalBytes, commitReserve - status.AvailableCommitBytes);
                if (deficit > 0 || Managed.UsedBytes > Managed.LimitBytes)
                {
                    _pressure = true; _healthySamples = 0;
                    reclaim = Math.Min(Managed.LimitBytes, Math.Max(0, Managed.LimitBytes - Managed.UsedBytes) + Math.Max(0, deficit));
                }
                else if (_pressure && status.AvailablePhysicalBytes >= physicalReserve + 256 * MiB &&
                    status.AvailableCommitBytes >= commitReserve + 256 * MiB)
                {
                    if (++_healthySamples >= 3) { _pressure = false; _healthySamples = 0; }
                }
                else _healthySamples = 0;
                UpdateOptionalPause();
            }
        }
        return reclaim;
    }

    // 유효 상한 초과나 안전 여유 부족분을 회수하고 대량 반환을 병합 요청합니다.
    private void ReclaimMemory(long reclaim)
    {
        if (reclaim <= 0 && Managed.UsedBytes <= Managed.LimitBytes) return;
        var before = Managed.UsedBytes;
        Managed.Reclaim(reclaim);
        var released = Math.Max(0, before - Managed.UsedBytes);
        if (released >= 256 * MiB) _ = VideoPreviewMemoryRelease.RequestAsync(released);
    }

    // 종료·비율 축소·상태 조회 실패·실제 압력에서는 선택적 할당을 중지합니다.
    private void UpdateOptionalPause() => Managed.SetOptionalAllocationsPaused(_disposed || _reducing || !_available || _pressure);

    // 변경된 상태만 예산 잠금 밖에서 화면에 통지합니다.
    private void PublishState()
    {
        var state = State;
        lock (_sync) { if (_published == state) return; _published = state; }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // 감시와 비동기 작업을 중지하고 예산 변경 구독을 해제합니다.
    public void Dispose()
    {
        lock (_sync) { if (_disposed) return; _disposed = true; UpdateOptionalPause(); }
        _monitor?.Dispose(); _lifetime.Cancel(); Managed.AvailabilityChanged -= OnAvailabilityChanged;
        Native.Dispose(); NativeAudio.Dispose();
    }

    private sealed class WindowRegistration(VideoPreviewMemoryController controller) : IDisposable
    {
        private VideoPreviewMemoryController? _controller = controller;
        // 창 닫기 알림이 중복되어도 감시 창 수를 한 번만 줄입니다.
        public void Dispose() => Interlocked.Exchange(ref _controller, null)?.ReleaseWindow();
    }

    private sealed class Session(VideoPreviewMemoryController controller, long id) : IDisposable
    {
        private VideoPreviewMemoryController? _controller = controller;
        // 중복 종료에서도 한 번만 세션 보호 공간을 반환합니다.
        public void Dispose() => Interlocked.Exchange(ref _controller, null)?.ReleaseSession(id);
    }
}
