using System.ComponentModel;
using System.Diagnostics;
using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Infrastructure.Recording;

public sealed class FfmpegScreenRecorder
{
    public const int DefaultFrameRate = 30;

    private readonly string _ffmpegPath;
    private readonly FfmpegRecordingDiagnosticsStore? _diagnosticsStore;

    // 실행 파일 경로와 진단 저장소를 보관합니다.
    public FfmpegScreenRecorder(string ffmpegPath, FfmpegRecordingDiagnosticsStore? diagnosticsStore = null)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            throw new ArgumentException("FFmpeg 실행 파일 경로는 비어 있을 수 없습니다.", nameof(ffmpegPath));
        }

        _ffmpegPath = ffmpegPath;
        _diagnosticsStore = diagnosticsStore;
    }

    // 기존 원본 녹화 프로세스를 시작합니다.
    public FfmpegRecordingSession StartRawVideoRecording(
        string rawVideoPath,
        ScreenRect sourceRect,
        int frameRate = DefaultFrameRate,
        bool drawMouse = true)
    {
        if (string.IsNullOrWhiteSpace(rawVideoPath))
        {
            throw new ArgumentException("원본 녹화 파일 경로는 비어 있을 수 없습니다.", nameof(rawVideoPath));
        }

        var arguments = FfmpegCommandBuilder.BuildGdiGrabRawVideoArgs(
            rawVideoPath,
            sourceRect,
            frameRate,
            drawMouse);

        var startInfo = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        try
        {
            var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("FFmpeg 녹화 프로세스를 시작하지 못했습니다.");

            return new FfmpegRecordingSession(
                process,
                rawVideoPath,
                sourceRect,
                frameRate,
                DateTimeOffset.UtcNow,
                encodingOptions: null,
                diagnosticsStore: null);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("FFmpeg 실행 파일을 찾거나 시작하지 못했습니다.", ex);
        }
    }

    // 진행 상태를 보고하는 인코딩 녹화 프로세스를 시작합니다.
    public FfmpegRecordingSession StartEncodedVideoRecording(
        string encodedVideoPath,
        ScreenRect sourceRect,
        RealtimeRecordingEncodingOptions options,
        bool drawMouse = true,
        RecordingStartupAttemptContext? attemptContext = null)
    {
        if (string.IsNullOrWhiteSpace(encodedVideoPath))
        {
            throw new ArgumentException("인코딩된 녹화 파일 경로는 비어 있을 수 없습니다.", nameof(encodedVideoPath));
        }

        var arguments = "-progress pipe:1 -stats_period 0.1 -nostats " + FfmpegCommandBuilder.BuildGdiGrabEncodedVideoArgs(
            encodedVideoPath,
            sourceRect,
            drawMouse,
            options);

        var startInfo = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        try
        {
            var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("FFmpeg 녹화 프로세스를 시작하지 못했습니다.");

            return new FfmpegRecordingSession(
                process,
                encodedVideoPath,
                sourceRect,
                options.FrameRate,
                DateTimeOffset.UtcNow,
                options,
                _diagnosticsStore,
                attemptContext);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException("FFmpeg 실행 파일을 찾거나 시작하지 못했습니다.", ex);
        }
    }
}

public sealed class FfmpegRecordingSession : IAsyncDisposable
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);
    private readonly object _gate = new();
    private readonly Process _process;
    private readonly string _videoPath;
    private readonly ScreenRect _sourceRect;
    private readonly int _frameRate;
    private readonly DateTimeOffset _startedAtUtc;
    private readonly RealtimeRecordingEncodingOptions? _encodingOptions;
    private readonly FfmpegRecordingDiagnosticsStore? _diagnosticsStore;
    private readonly RecordingStartupAttemptContext? _attemptContext;
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _standardOutputTask;
    private readonly Task<string> _standardErrorTask;
    private Task<FfmpegRecordedSegment>? _stopTask;
    private Task? _disposeTask;
    private bool _stopRequested;
    private bool _startupAbandoned;
    private bool _disposed;
    private int _hasOutputFrames;
    private int _outputStateUncertain;

    // 프로세스의 출력과 종료를 각각 한 번만 관찰합니다.
    internal FfmpegRecordingSession(Process process, string videoPath, ScreenRect sourceRect,
        int frameRate, DateTimeOffset startedAtUtc,
        RealtimeRecordingEncodingOptions? encodingOptions = null,
        FfmpegRecordingDiagnosticsStore? diagnosticsStore = null,
        RecordingStartupAttemptContext? attemptContext = null)
    {
        _process = process;
        _videoPath = videoPath;
        _sourceRect = sourceRect;
        _frameRate = frameRate;
        _startedAtUtc = startedAtUtc;
        _encodingOptions = encodingOptions;
        _diagnosticsStore = diagnosticsStore;
        _attemptContext = attemptContext;
        _standardOutputTask = ReadProgressAsync();
        _standardErrorTask = ReadErrorTailAsync();
        Completion = ObserveCompletionAsync();
    }

    public string VideoPath => _videoPath;
    public string RawVideoPath => _videoPath;
    public DateTimeOffset StartedAtUtc => _startedAtUtc;
    public RealtimeRecordingEncodingOptions? EncodingOptions => _encodingOptions;
    public bool HasOutputFrames => Volatile.Read(ref _hasOutputFrames) != 0;
    public Task<FfmpegRecordingCompletion> Completion { get; }
    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return !_disposed && !_stopRequested && !_process.HasExited;
            }
        }
    }

    // 첫 출력 프레임과 살아 있는 프로세스가 함께 확인되어야 준비를 완료합니다.
    public async Task WaitForStartedAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        try
        {
            await Task.WhenAny(_ready.Task, Completion).WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_ready.Task.IsCompletedSuccessfully && !_startupAbandoned && !_stopRequested && !_disposed && !_process.HasExited)
                {
                    return;
                }
            }

            var completion = await Completion.ConfigureAwait(false);
            throw FfmpegRecordingStartupException.FromCompletion(completion);
        }
        catch (TimeoutException)
        {
            lock (_gate) { _startupAbandoned = true; }
            await DisposeAsync().ConfigureAwait(false);
            var completion = await Completion.ConfigureAwait(false);
            throw new FfmpegRecordingStartupException("FFmpeg 녹화의 첫 출력 프레임을 제한 시간 안에 확인하지 못했습니다.",
                "Timeout", "Startup", completion.ExitCode, completion.StandardError,
                completion.HasOutputFrames, false, true);
        }
        catch (OperationCanceledException)
        {
            lock (_gate) { _startupAbandoned = true; }
            await DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // 중복 정지 요청은 하나의 종료 작업을 공유하며 호출자 취소와 별개로 정리를 마칩니다.
    public Task<FfmpegRecordedSegment> StopAsync(CancellationToken cancellationToken)
    {
        Task<FfmpegRecordedSegment> stop;
        lock (_gate) { stop = _stopTask ??= StopCoreAsync(); }
        return stop.WaitAsync(cancellationToken);
    }

    // 정지와 출력 수집이 완료된 다음 프로세스 핸들을 한 번만 해제합니다.
    public ValueTask DisposeAsync()
    {
        lock (_gate) { return new ValueTask(_disposeTask ??= DisposeCoreAsync()); }
    }

    // 구조화된 진행 출력의 프레임 수를 읽고 종료 뒤 도착한 출력은 준비 신호로 쓰지 않습니다.
    private async Task ReadProgressAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.StartsWith("frame=", StringComparison.Ordinal) &&
                    long.TryParse(line.AsSpan(6).Trim(), out var frames) && frames > 0)
                {
                    Volatile.Write(ref _hasOutputFrames, 1);
                }
                if (line == "progress=continue" && HasOutputFrames)
                {
                    lock (_gate)
                    {
                        if (!_startupAbandoned && !_stopRequested && !_process.HasExited)
                        {
                            _ready.TrySetResult();
                        }
                    }
                }
            }
        }
        catch (IOException) { Volatile.Write(ref _outputStateUncertain, 1); }
    }

    // 표준 오류는 한 루프에서 읽고 메모리 사용량을 제한한 꼬리만 남깁니다.
    private async Task<string> ReadErrorTailAsync()
    {
        const int maximumLength = 16384;
        var tail = new System.Text.StringBuilder(maximumLength);
        var buffer = new char[2048];
        try
        {
            int count;
            while ((count = await _process.StandardError.ReadAsync(buffer).ConfigureAwait(false)) != 0)
            {
                tail.Append(buffer, 0, count);
                if (tail.Length > maximumLength)
                {
                    Volatile.Write(ref _outputStateUncertain, 1);
                    tail.Remove(0, tail.Length - maximumLength);
                }
            }
        }
        catch (IOException) { Volatile.Write(ref _outputStateUncertain, 1); }
        return tail.ToString().Trim();
    }

    // 모든 출력을 수집한 최종 종료 결과를 통지하고 실패 진단을 한 번 기록합니다.
    private async Task<FfmpegRecordingCompletion> ObserveCompletionAsync()
    {
        await _process.WaitForExitAsync().ConfigureAwait(false);
        bool unexpected;
        lock (_gate) { unexpected = !_stopRequested; }
        await _standardOutputTask.ConfigureAwait(false);
        var error = await _standardErrorTask.ConfigureAwait(false);
        _stopwatch.Stop();
        var completion = new FfmpegRecordingCompletion(_process.ExitCode, HasOutputFrames, error, unexpected)
        {
            OutputStateUncertain = Volatile.Read(ref _outputStateUncertain) != 0
        };
        if (completion.ExitCode != 0 || unexpected || _startupAbandoned || (_encodingOptions is not null && !HasOutputFrames))
        {
            await WriteFailureDiagnosticsAsync(completion).ConfigureAwait(false);
        }
        return completion;
    }

    // FFmpeg에 정상 종료를 요청하고 기존 제한 시간이 지나면 소유 프로세스만 종료합니다.
    private async Task<FfmpegRecordedSegment> StopCoreAsync()
    {
        if (!_process.HasExited)
        {
            _stopRequested = true;
            try
            {
                await _process.StandardInput.WriteLineAsync("q").ConfigureAwait(false);
                await _process.StandardInput.FlushAsync().ConfigureAwait(false);
            }
            catch (InvalidOperationException) { /* 이미 끝난 프로세스는 종료 결과만 수집합니다. */ }
            catch (IOException) { /* 표준 입력이 먼저 닫혔으면 종료를 기다립니다. */ }
            try
            {
                await _process.WaitForExitAsync().WaitAsync(StopTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                try { if (!_process.HasExited) { _process.Kill(entireProcessTree: true); } }
                catch (InvalidOperationException) { /* 자연 종료와의 경합은 추가 처리가 필요 없습니다. */ }
                catch (Win32Exception) when (_process.HasExited) { /* 종료 경합을 허용합니다. */ }
            }
        }
        var completion = await Completion.ConfigureAwait(false);
        if (completion.ExitCode != 0 || (_encodingOptions is not null && !completion.HasOutputFrames))
        {
            throw new InvalidOperationException(
                $"FFmpeg 녹화가 종료 코드 {completion.ExitCode}(으)로 실패했습니다.\n{completion.StandardError}".TrimEnd());
        }
        return new FfmpegRecordedSegment(_videoPath, _sourceRect, _frameRate, _stopwatch.Elapsed);
    }

    // 정지 오류를 호출자에게 중복 전달하지 않고 종료된 핸들을 정리합니다.
    private async Task DisposeCoreAsync()
    {
        try { await (_stopTask ??= StopCoreAsync()).ConfigureAwait(false); }
        catch (InvalidOperationException) { /* 정지 실패는 Completion 또는 StopAsync에서 확인합니다. */ }
        finally
        {
            lock (_gate) { _disposed = true; _process.Dispose(); }
        }
    }

    // 실패 메타데이터를 저장하되 진단 저장 오류로 원래 녹화 오류를 가리지 않습니다.
    private async Task WriteFailureDiagnosticsAsync(FfmpegRecordingCompletion completion)
    {
        if (_diagnosticsStore is null || _encodingOptions is null) { return; }
        try
        {
            await _diagnosticsStore.AddAsync(new FfmpegRecordingDiagnostics(DateTimeOffset.UtcNow,
                _encodingOptions.Profile, _encodingOptions.EncoderKind, _encodingOptions.RateControlMode,
                _encodingOptions.FrameRate, _encodingOptions.VideoBitrateBitsPerSecond,
                _encodingOptions.MaxVideoBitrateBitsPerSecond, _sourceRect.Width, _sourceRect.Height,
                completion.ExitCode, completion.StandardError)
            {
                Stage = _ready.Task.IsCompletedSuccessfully ? "Recording" : "Startup",
                UseHardwareEncoding = _encodingOptions.UseHardwareEncoding,
                Container = "mkv",
                HasOutputFrames = completion.HasOutputFrames,
                UsedRememberedEncoder = _attemptContext?.UsedRememberedEncoder,
                IsRetry = _attemptContext?.IsRetry,
                FfmpegIdentity = _attemptContext?.FfmpegIdentity
            }).ConfigureAwait(false);
        }
        catch (Exception) { /* 진단 실패가 원래 녹화 실패를 가리지 않도록 합니다. */ }
    }
}

public sealed record FfmpegRecordedSegment(
    string VideoPath,
    ScreenRect SourceRect,
    int FrameRate,
    TimeSpan Duration)
{
    public string RawVideoPath => VideoPath;
}
