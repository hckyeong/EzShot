using EzShot.Core.Capture;
using EzShot.Core.Recording;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Recording;

public sealed class NativeScreenRecorder
{
    private readonly FfmpegRecordingDiagnosticsStore? _diagnostics;

    // 화면 녹화는 외부 실행 파일 없이 Rust 엔진을 사용합니다.
    public NativeScreenRecorder(FfmpegRecordingDiagnosticsStore? diagnostics = null) => _diagnostics = diagnostics;

    // 기존 녹화 옵션과 준비 진단 문맥을 그대로 네이티브 세션에 전달합니다.
    public NativeScreenRecordingSession StartEncodedVideoRecording(string path, ScreenRect rect,
        RealtimeRecordingEncodingOptions options, bool drawMouse = true, RecordingStartupAttemptContext? attemptContext = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = Path.GetFullPath(path);
        var encoding = ConvertOptions(rect, options);
        return new(path, rect, options, _diagnostics, attemptContext, (progress, stop) =>
            NativeScreenCapture.Record(path, rect.X, rect.Y, (uint)rect.Width, (uint)rect.Height, encoding, drawMouse, progress, stop));
    }

    // 홀수 크기의 검은 패딩과 기존 품질·비트레이트·제조사 선택을 네이티브 계약에 맞춥니다.
    internal static NativeRecordingSettings ConvertOptions(ScreenRect rect, RealtimeRecordingEncodingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (rect.Width is < 1 or > 8192 || rect.Height is < 1 or > 8192 || options.FrameRate is < 1 or > 240
            || options.VideoBitrateBitsPerSecond <= 0 || options.MaxVideoBitrateBitsPerSecond < options.VideoBitrateBitsPerSecond
            || options.Quality is < 0 or > 100 || options.KeyFrameInterval <= 0
            || !Enum.IsDefined(options.EncoderKind) || !Enum.IsDefined(options.RateControlMode))
            throw new ArgumentOutOfRangeException(nameof(options), "녹화 크기 또는 인코딩 설정이 유효하지 않습니다.");
        return new((uint)((rect.Width + 1) / 2 * 2), (uint)((rect.Height + 1) / 2 * 2), (uint)options.FrameRate,
            (uint)options.VideoBitrateBitsPerSecond, (uint)options.MaxVideoBitrateBitsPerSecond, (uint)options.Quality,
            (uint)options.KeyFrameInterval, (uint)options.EncoderKind, (uint)options.RateControlMode);
    }
}

public sealed class NativeScreenRecordingSession : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ScreenRect _rect;
    private readonly FfmpegRecordingDiagnosticsStore? _diagnostics;
    private readonly RecordingStartupAttemptContext? _context;
    private Task<FfmpegRecordedSegment>? _stopTask;
    private Task? _disposeTask;
    private bool _stopRequested, _finished, _disposed, _abandoned;
    private int _hasFrames;
    private DateTimeOffset _startedAtUtc;
    private TimeSpan _duration;

    // 전용 스레드 하나가 네이티브 호출을 소유하며 호출 반환 후에만 완료를 알립니다.
    internal NativeScreenRecordingSession(string path, ScreenRect rect, RealtimeRecordingEncodingOptions options,
        FfmpegRecordingDiagnosticsStore? diagnostics, RecordingStartupAttemptContext? context,
        Func<Action<NativeScreenProgress>, CancellationToken, NativeScreenOutcome> record)
    {
        VideoPath = path; _rect = rect; EncodingOptions = options; _diagnostics = diagnostics; _context = context;
        var worker = Task.Factory.StartNew(() => record(OnProgress, _stop.Token), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Completion = ObserveAsync(worker);
    }

    public string VideoPath { get; }
    public string RawVideoPath => VideoPath;
    public RealtimeRecordingEncodingOptions EncodingOptions { get; }
    public Task<FfmpegRecordingCompletion> Completion { get; }
    public bool HasOutputFrames => Volatile.Read(ref _hasFrames) != 0;
    public DateTimeOffset StartedAtUtc { get { lock (_gate) { return _startedAtUtc; } } }
    public bool IsRunning { get { lock (_gate) { return !_finished && !_stopRequested && !_disposed; } } }

    // 첫 출력이 실제 파일에 기록되고 작업이 살아 있을 때만 녹화 시작을 확정합니다.
    public async Task WaitForStartedAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        try
        {
            await Task.WhenAny(_ready.Task, Completion).WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_ready.Task.IsCompletedSuccessfully && !_abandoned && !_stopRequested && !_finished && !_disposed) return;
            }
            throw FfmpegRecordingStartupException.FromCompletion(await Completion.ConfigureAwait(false));
        }
        catch (TimeoutException)
        {
            lock (_gate) { _abandoned = true; }
            await DisposeAsync().ConfigureAwait(false);
            var completion = await Completion.ConfigureAwait(false);
            throw new FfmpegRecordingStartupException("녹화의 첫 출력 프레임을 제한 시간 안에 확인하지 못했습니다.",
                "Timeout", "Startup", completion.ExitCode, completion.StandardError, completion.HasOutputFrames, false, true);
        }
        catch (OperationCanceledException)
        {
            lock (_gate) { _abandoned = true; }
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // 호출자의 대기 취소와 무관하게 중지·배출·파일 닫기는 한 번 끝까지 수행합니다.
    public Task<FfmpegRecordedSegment> StopAsync(CancellationToken cancellationToken)
    {
        Task<FfmpegRecordedSegment> task;
        lock (_gate) { task = _stopTask ??= StopCoreAsync(); }
        return task.WaitAsync(cancellationToken);
    }

    // 중복 해제는 같은 종료 작업을 공유합니다.
    public ValueTask DisposeAsync()
    {
        lock (_gate) { return new(_disposeTask ??= DisposeCoreAsync()); }
    }

    // 캡처 시각은 첫 출력 대기 지연과 분리하고 종료 후에는 준비 상태를 되살리지 않습니다.
    private void OnProgress(NativeScreenProgress progress)
    {
        lock (_gate)
        {
            _startedAtUtc = progress.StartedAtUtc;
            _duration = progress.Duration;
            if (progress.Frames != 0) Volatile.Write(ref _hasFrames, 1);
            if (progress.Frames != 0 && !_abandoned && !_stopRequested && !_finished && !_disposed) _ready.TrySetResult();
        }
    }

    // 네이티브 해제가 끝난 결과를 기존 완료 계약에 연결하고 실패 단계는 별도로 보존합니다.
    private async Task<FfmpegRecordingCompletion> ObserveAsync(Task<NativeScreenOutcome> worker)
    {
        NativeScreenOutcome outcome;
        string error;
        bool uncertain = false;
        try
        {
            outcome = await worker.ConfigureAwait(false);
            error = outcome.Status == 0 ? "" : $"화면 녹화 실패: {StageName(outcome.Stage)} (0x{outcome.Status:X8})";
        }
        catch (Exception exception)
        {
            outcome = new(exception.HResult != 0 ? exception.HResult : -1, 1, HasOutputFrames ? 1uL : 0, null, _duration);
            error = exception.Message;
            uncertain = true;
        }
        bool unexpected;
        lock (_gate)
        {
            unexpected = !_stopRequested;
            _finished = true;
            if (outcome.Frames != 0) Volatile.Write(ref _hasFrames, 1);
            if (outcome.StartedAtUtc is { } started) _startedAtUtc = started;
            _duration = outcome.Duration;
        }
        var completion = new FfmpegRecordingCompletion(outcome.Status, HasOutputFrames, error, unexpected)
        { NativeFailureStage = outcome.Stage, OutputStateUncertain = uncertain };
        if (outcome.Status != 0 || unexpected || _abandoned || !HasOutputFrames)
            await WriteDiagnosticsAsync(completion).ConfigureAwait(false);
        return completion;
    }

    // 중지는 네이티브 루프에 요청하고 최종 결과의 실제 녹화 길이를 반환합니다.
    private async Task<FfmpegRecordedSegment> StopCoreAsync()
    {
        _stopRequested = true;
        _stop.Cancel();
        var completion = await Completion.ConfigureAwait(false);
        if (completion.ExitCode != 0 || !completion.HasOutputFrames)
            throw new InvalidOperationException(string.IsNullOrEmpty(completion.StandardError) ? "기록된 녹화 프레임이 없습니다." : completion.StandardError);
        return new(VideoPath, _rect, EncodingOptions.FrameRate, _duration);
    }

    // 파일과 캡처 장치가 해제된 후에만 취소 상태를 정리합니다.
    private async Task DisposeCoreAsync()
    {
        try { await (_stopTask ??= StopCoreAsync()).ConfigureAwait(false); }
        catch (InvalidOperationException) { /* 실패 정보는 완료 결과와 중지 호출에서 확인합니다. */ }
        finally { lock (_gate) { _disposed = true; _stop.Dispose(); } }
    }

    // 진단은 실제 실패 단계와 인코더 선택 문맥을 기록하며 진단 저장 실패로 원인을 가리지 않습니다.
    private async Task WriteDiagnosticsAsync(FfmpegRecordingCompletion completion)
    {
        if (_diagnostics is null) return;
        try
        {
            var options = EncodingOptions;
            await _diagnostics.AddAsync(new FfmpegRecordingDiagnostics(DateTimeOffset.UtcNow, options.Profile, options.EncoderKind,
                options.RateControlMode, options.FrameRate, options.VideoBitrateBitsPerSecond, options.MaxVideoBitrateBitsPerSecond,
                _rect.Width, _rect.Height, completion.ExitCode, completion.StandardError)
            {
                Stage = StageName(completion.NativeFailureStage ?? 1), Container = "mkv", HasOutputFrames = completion.HasOutputFrames,
                UseHardwareEncoding = options.EncoderKind != RealtimeRecordingEncoderKind.MediaFoundationH264,
                UsedRememberedEncoder = _context?.UsedRememberedEncoder, IsRetry = _context?.IsRetry,
                FfmpegIdentity = "Rust Windows Media Foundation"
            }).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { /* 진단 파일의 오류가 원래 녹화 결과를 바꾸지 않습니다. */ }
    }

    // 사용자 오류와 영구 진단에서 동일한 녹화 단계 이름을 사용합니다.
    private static string StageName(uint stage) => stage switch
    { 2 => "인코더", 3 => "화면 캡처", 4 => "파일 기록", 5 => "종료·파일 확정", _ => "준비" };
}
