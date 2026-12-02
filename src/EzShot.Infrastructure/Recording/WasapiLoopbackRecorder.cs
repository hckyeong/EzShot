using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Recording;

public sealed class WasapiLoopbackRecorder
{
    private readonly IWasapiLoopbackCaptureFactory _captureFactory;

    public WasapiLoopbackRecorder()
        : this(new CoreAudioWasapiLoopbackCaptureFactory())
    {
    }

    internal WasapiLoopbackRecorder(IWasapiLoopbackCaptureFactory captureFactory)
    {
        _captureFactory = captureFactory ?? throw new ArgumentNullException(nameof(captureFactory));
    }

    public WasapiLoopbackRecordingSession StartRecording(string wavPath)
    {
        if (string.IsNullOrWhiteSpace(wavPath))
        {
            throw new ArgumentException("WAV 녹음 파일 경로는 비어 있을 수 없습니다.", nameof(wavPath));
        }

        var fullPath = Path.GetFullPath(wavPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("WAV 녹음 파일 폴더를 확인할 수 없습니다.", nameof(wavPath));
        }

        Directory.CreateDirectory(directory);
        return _captureFactory.Start(fullPath);
    }
}

public sealed class WasapiLoopbackRecordingSession : IAsyncDisposable
{
    private readonly CancellationTokenSource _stopCancellation;
    private readonly TaskCompletionSource<object?> _completion;

    private DateTimeOffset _startedAtUtc;
    private int _stopRequested;
    private long _recordedDataBytes;

    internal WasapiLoopbackRecordingSession(
        string wavPath,
        CancellationTokenSource stopCancellation,
        TaskCompletionSource<object?> completion)
    {
        WavPath = wavPath;
        _stopCancellation = stopCancellation;
        _completion = completion;
    }

    public string WavPath { get; }

    public DateTimeOffset StartedAtUtc => _startedAtUtc;

    // 정상 종료 후 실제 오디오 샘플이 기록된 WAV만 저장 입력으로 반환합니다.
    public string? GetRecordedAudioPath()
    {
        if (!_completion.Task.IsCompletedSuccessfully)
        {
            throw new InvalidOperationException("시스템 오디오 녹음이 정상적으로 종료된 후 저장 입력을 확인할 수 있습니다.");
        }

        return _recordedDataBytes > 0 ? WavPath : null;
    }

    // WAV 기록량을 확정한 뒤 중지 대기자에게 정상 종료를 알립니다.
    internal void CompleteRecording(long recordedDataBytes)
    {
        if (recordedDataBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(recordedDataBytes), "오디오 기록량은 0 이상이어야 합니다.");
        }

        _recordedDataBytes = recordedDataBytes;
        _completion.TrySetResult(null);
    }

    internal void MarkStarted(DateTimeOffset startedAtUtc)
    {
        _startedAtUtc = startedAtUtc;
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _stopRequested, 1) == 0)
        {
            _stopCancellation.Cancel();
        }

        return WaitForCompletionAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task WaitForCompletionAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (_completion.Task.IsCompleted)
            {
                _stopCancellation.Dispose();
            }
        }
    }
}

internal interface IWasapiLoopbackCaptureFactory
{
    WasapiLoopbackRecordingSession Start(string wavPath);
}

internal sealed class CoreAudioWasapiLoopbackCaptureFactory : IWasapiLoopbackCaptureFactory
{
    // 기존 시작·중지 세션을 유지하고 네이티브 녹음 작업을 별도 스레드에 연결합니다.
    public WasapiLoopbackRecordingSession Start(string wavPath)
    {
        var stopCancellation = new CancellationTokenSource();
        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<WasapiLoopbackRecordingSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new WasapiLoopbackRecordingSession(wavPath, stopCancellation, completion);
        var captureThread = new Thread(() => RunCaptureThread(wavPath, stopCancellation.Token, started, completion, session))
        {
            IsBackground = true,
            Name = "EzShot 시스템 오디오 녹음"
        };
        captureThread.SetApartmentState(ApartmentState.STA);
        try
        {
            captureThread.Start();
            return started.Task.GetAwaiter().GetResult();
        }
        catch
        {
            stopCancellation.Dispose();
            throw;
        }
    }

    // 장치·파일 처리는 Rust가 소유하며 모든 자원이 닫힌 뒤 세션 완료를 알립니다.
    private static void RunCaptureThread(string wavPath, CancellationToken stopToken,
        TaskCompletionSource<WasapiLoopbackRecordingSession> started,
        TaskCompletionSource<object?> completion, WasapiLoopbackRecordingSession session)
    {
        try
        {
            var bytes = NativeLoopbackCapture.Record(wavPath, time =>
            {
                session.MarkStarted(time);
                started.TrySetResult(session);
            }, stopToken);
            session.CompleteRecording(bytes);
        }
        catch (Exception error)
        {
            started.TrySetException(error);
            completion.TrySetException(error);
        }
    }
}
