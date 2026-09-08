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

    public FfmpegScreenRecorder(string ffmpegPath, FfmpegRecordingDiagnosticsStore? diagnosticsStore = null)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            throw new ArgumentException("FFmpeg 실행 파일 경로는 비어 있을 수 없습니다.", nameof(ffmpegPath));
        }

        _ffmpegPath = ffmpegPath;
        _diagnosticsStore = diagnosticsStore;
    }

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

    public FfmpegRecordingSession StartEncodedVideoRecording(
        string encodedVideoPath,
        ScreenRect sourceRect,
        RealtimeRecordingEncodingOptions options,
        bool drawMouse = true)
    {
        if (string.IsNullOrWhiteSpace(encodedVideoPath))
        {
            throw new ArgumentException("인코딩된 녹화 파일 경로는 비어 있을 수 없습니다.", nameof(encodedVideoPath));
        }

        var arguments = FfmpegCommandBuilder.BuildGdiGrabEncodedVideoArgs(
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
                _diagnosticsStore);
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

    private readonly Process _process;
    private readonly string _videoPath;
    private readonly ScreenRect _sourceRect;
    private readonly int _frameRate;
    private readonly DateTimeOffset _startedAtUtc;
    private readonly RealtimeRecordingEncodingOptions? _encodingOptions;
    private readonly FfmpegRecordingDiagnosticsStore? _diagnosticsStore;
    private readonly Stopwatch _stopwatch;
    private readonly Task<string> _standardOutputTask;
    private readonly Task<string> _standardErrorTask;

    private bool _stopped;
    private FfmpegRecordedSegment? _recordedSegment;

    internal FfmpegRecordingSession(
        Process process,
        string videoPath,
        ScreenRect sourceRect,
        int frameRate,
        DateTimeOffset startedAtUtc,
        RealtimeRecordingEncodingOptions? encodingOptions = null,
        FfmpegRecordingDiagnosticsStore? diagnosticsStore = null)
    {
        _process = process;
        _videoPath = videoPath;
        _sourceRect = sourceRect;
        _frameRate = frameRate;
        _startedAtUtc = startedAtUtc;
        _encodingOptions = encodingOptions;
        _diagnosticsStore = diagnosticsStore;
        _stopwatch = Stopwatch.StartNew();
        _standardOutputTask = process.StandardOutput.ReadToEndAsync();
        _standardErrorTask = process.StandardError.ReadToEndAsync();
    }

    public string VideoPath => _videoPath;

    public string RawVideoPath => _videoPath;

    public DateTimeOffset StartedAtUtc => _startedAtUtc;

    public bool IsRunning => !_stopped && !_process.HasExited;

    public async Task<FfmpegRecordedSegment> StopAsync(CancellationToken cancellationToken)
    {
        if (_recordedSegment is not null)
        {
            return _recordedSegment;
        }

        _stopped = true;
        _stopwatch.Stop();

        await RequestStopAsync().ConfigureAwait(false);
        await WaitForExitOrKillAsync(cancellationToken).ConfigureAwait(false);
        var standardError = await ReadStandardErrorAsync().ConfigureAwait(false);

        if (_process.ExitCode != 0)
        {
            await WriteFailureDiagnosticsAsync(_process.ExitCode, standardError).ConfigureAwait(false);
            throw new InvalidOperationException(BuildFailureMessage(_process.ExitCode, standardError));
        }

        _recordedSegment = new FfmpegRecordedSegment(
            _videoPath,
            _sourceRect,
            _frameRate,
            _stopwatch.Elapsed);
        return _recordedSegment;
    }

    public async ValueTask DisposeAsync()
    {
        if (_recordedSegment is not null)
        {
            _process.Dispose();
            return;
        }

        if (!_process.HasExited)
        {
            KillProcessTree(_process);
            await WaitForExitAfterKillAsync(_process).ConfigureAwait(false);
        }

        _process.Dispose();
    }

    private async Task RequestStopAsync()
    {
        if (_process.HasExited)
        {
            return;
        }

        try
        {
            await _process.StandardInput.WriteLineAsync("q").ConfigureAwait(false);
            await _process.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // 프로세스가 이미 종료된 경우 추가 처리가 필요하지 않습니다.
        }
        catch (IOException)
        {
            // 표준 입력 스트림이 먼저 닫힌 경우 종료 대기 단계에서 상태를 확인합니다.
        }
    }

    private async Task WaitForExitOrKillAsync(CancellationToken cancellationToken)
    {
        if (_process.HasExited)
        {
            return;
        }

        using var timeout = new CancellationTokenSource(StopTimeout);
        using var linkedToken = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

        try
        {
            await _process.WaitForExitAsync(linkedToken.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            KillProcessTree(_process);
            await WaitForExitAfterKillAsync(_process).ConfigureAwait(false);
        }
    }

    private async Task<string> ReadStandardErrorAsync()
    {
        try
        {
            await Task.WhenAll(_standardOutputTask, _standardErrorTask).ConfigureAwait(false);
            return _standardErrorTask.Result.Trim();
        }
        catch (ObjectDisposedException)
        {
            return string.Empty;
        }
        catch (InvalidOperationException)
        {
            return string.Empty;
        }
        catch (IOException)
        {
            return string.Empty;
        }
    }

    private async Task WriteFailureDiagnosticsAsync(int exitCode, string standardError)
    {
        if (_diagnosticsStore is null || _encodingOptions is null)
        {
            return;
        }

        try
        {
            await _diagnosticsStore.AddAsync(new FfmpegRecordingDiagnostics(
                DateTimeOffset.UtcNow,
                _encodingOptions.Profile,
                _encodingOptions.EncoderKind,
                _encodingOptions.RateControlMode,
                _encodingOptions.FrameRate,
                _encodingOptions.VideoBitrateBitsPerSecond,
                _encodingOptions.MaxVideoBitrateBitsPerSecond,
                _sourceRect.Width,
                _sourceRect.Height,
                exitCode,
                standardError)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 진단 기록 실패가 원래 FFmpeg 실패 원인을 가리면 안 됩니다.
        }
    }

    private static string BuildFailureMessage(int exitCode, string standardError)
    {
        var message = $"FFmpeg 녹화가 종료 코드 {exitCode}(으)로 실패했습니다.";

        if (string.IsNullOrWhiteSpace(standardError))
        {
            return message;
        }

        return $"{message}{Environment.NewLine}{standardError}";
    }

    private static void KillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // 프로세스가 이미 종료된 경우 추가 정리가 필요하지 않습니다.
        }
        catch (Win32Exception) when (process.HasExited)
        {
            // 종료 경합으로 Kill 호출이 실패했지만 이미 종료된 경우입니다.
        }
    }

    private static async Task WaitForExitAfterKillAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // 프로세스 핸들이 이미 닫힌 경우입니다.
        }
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
