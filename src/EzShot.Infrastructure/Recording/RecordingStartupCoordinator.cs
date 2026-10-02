using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Infrastructure.Recording;

public sealed record RecordingStartupAttemptContext(bool UsedRememberedEncoder, bool IsRetry, string? FfmpegIdentity);

public sealed class RecordingStartupCoordinator
{
    private static readonly AsyncLocal<RecordingStartupAttemptContext?> AttemptContext = new();
    private readonly Func<CancellationToken, Task<IReadOnlySet<RealtimeRecordingEncoderKind>>> _readAvailable;
    private readonly Func<ScreenRect, RealtimeRecordingEncodingOptions, CancellationToken, Task<RecordingEncoderProbeResult>> _validate;
    private readonly Func<CancellationToken, Task<RealtimeRecordingEncoderKind?>> _load;
    private readonly Func<RealtimeRecordingEncoderKind, CancellationToken, Task> _save;
    private readonly FfmpegRecordingDiagnosticsStore? _diagnostics;
    private readonly TimeSpan _preparationTimeout;
    private readonly string? _ffmpegIdentity;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private bool _loaded;
    private RealtimeRecordingEncoderKind? _preferred;

    // 디스패처 경계를 넘기 전에 현재 시도의 진단 문맥을 읽어 명시적으로 전달합니다.
    public static RecordingStartupAttemptContext? CurrentAttemptContext => AttemptContext.Value;

    // 실제 시작에 성공한 인코더를 기억하며 첫 녹화의 저장 검사를 연결합니다.
    public RecordingStartupCoordinator(string ffmpegPath, FfmpegEncoderCapabilityProbe probe,
        RecordingEncoderPreferenceStore preferenceStore, FfmpegRecordingDiagnosticsStore? diagnostics = null)
        : this(ct => probe.ReadAvailableEncodersAsync(ffmpegPath, ct),
            (rect, options, ct) => probe.ValidateAsync(ffmpegPath, rect, options, ct),
            preferenceStore.LoadAsync, preferenceStore.SaveAsync, diagnostics, TimeSpan.FromSeconds(60))
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpegPath);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(preferenceStore);
        _ffmpegIdentity = ReadFfmpegIdentity(ffmpegPath);
    }

    // 외부 프로세스 없이 선택 순서와 제한 시간을 검증할 의존성을 주입합니다.
    internal RecordingStartupCoordinator(
        Func<CancellationToken, Task<IReadOnlySet<RealtimeRecordingEncoderKind>>> readAvailable,
        Func<ScreenRect, RealtimeRecordingEncodingOptions, CancellationToken, Task<RecordingEncoderProbeResult>> validate,
        Func<CancellationToken, Task<RealtimeRecordingEncoderKind?>> load,
        Func<RealtimeRecordingEncoderKind, CancellationToken, Task> save,
        FfmpegRecordingDiagnosticsStore? diagnostics = null, TimeSpan? preparationTimeout = null,
        string? ffmpegIdentity = null)
    {
        _readAvailable = readAvailable;
        _validate = validate;
        _load = load;
        _save = save;
        _diagnostics = diagnostics;
        _preparationTimeout = preparationTimeout ?? TimeSpan.FromSeconds(60);
        _ffmpegIdentity = ffmpegIdentity;
    }

    // 기억한 후보는 곧바로 시작하고 출력 전 초기화 실패에만 나머지 후보를 검사합니다.
    public async Task<T> StartAsync<T>(ScreenRect rect, int frameRate, RecordingQualityProfile profile,
        Func<RealtimeRecordingEncodingOptions, CancellationToken, Task<T>> startAttempt,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(startAttempt);
        cancellationToken.ThrowIfCancellationRequested();
        if (!await _startGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("녹화 시작 준비가 이미 진행 중입니다.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_preparationTimeout);
        var ct = deadline.Token;
        try
        {
            if (!_loaded)
            {
                _preferred = await _load(ct).ConfigureAwait(false);
                _loaded = true;
            }

            IReadOnlySet<RealtimeRecordingEncoderKind>? available = null;
            Exception? lastFailure = null;
            var attemptedCandidate = false;
            foreach (var encoder in RecordingEncoderSelectionPolicy.GetCandidates(_preferred))
            {
                ct.ThrowIfCancellationRequested();
                var options = RealtimeRecordingProfilePolicy.CreateOptionsForEncoder(rect, frameRate, profile, encoder);
                var context = new RecordingStartupAttemptContext(encoder == _preferred, attemptedCandidate, _ffmpegIdentity);
                if (encoder != _preferred)
                {
                    available ??= await _readAvailable(ct).ConfigureAwait(false);
                    if (!available.Contains(encoder))
                        continue;

                    attemptedCandidate = true;
                    progress?.Report($"{GetEncoderName(encoder)} 인코더의 저장 가능 여부를 확인하고 있습니다.");
                    var probe = await _validate(rect, options, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if (!probe.Success)
                    {
                        await RecordFailureAsync(rect, options, probe.ExitCode ?? -1,
                            $"{probe.FailureKind}\n{probe.Output}", probe.Stage, context, ct).ConfigureAwait(false);
                        lastFailure = new InvalidOperationException(
                            $"{GetEncoderName(encoder)} 인코더의 {probe.Stage} 검사에 실패했습니다. {probe.Output}");
                        if (probe.FailureKind == RecordingEncoderProbeFailureKind.CommonEnvironment)
                            throw lastFailure;
                        continue;
                    }
                }

                progress?.Report($"{GetEncoderName(encoder)} 인코더로 녹화를 시작하고 있습니다.");
                T started;
                attemptedCandidate = true;
                var previousContext = AttemptContext.Value;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    AttemptContext.Value = context;
                    started = await startAttempt(options, ct).ConfigureAwait(false);
                }
                catch (FfmpegRecordingStartupException exception) when (
                    exception.CanRetryWithAnotherEncoder && !exception.HasOutputFrames && !exception.PreserveOutput)
                {
                    lastFailure = new InvalidOperationException(
                        $"{GetEncoderName(encoder)} 인코더의 실제 녹화 시작에 실패했습니다. {exception.Message}", exception);
                    continue;
                }
                finally
                {
                    AttemptContext.Value = previousContext;
                }

                // 준비 완료 뒤의 설정 저장 실패나 취소로 이미 시작한 세션을 잃지 않습니다.
                _preferred = encoder;
                try
                {
                    await _save(encoder, ct).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OperationCanceledException)
                {
                    await RecordFailureAsync(rect, options, -1,
                        exception.Message, "PreferenceSave", context, CancellationToken.None).ConfigureAwait(false);
                }
                return started;
            }

            ct.ThrowIfCancellationRequested();
            var reason = lastFailure?.Message ?? "현재 FFmpeg에서 지원하는 후보 인코더가 없습니다.";
            throw new InvalidOperationException($"사용 가능한 녹화 인코더를 찾지 못했습니다.\n{reason}", lastFailure);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new TimeoutException("녹화 시작 준비 제한 시간을 초과했습니다.", exception);
        }
        finally
        {
            _startGate.Release();
        }
    }

    // 사용자에게 현재 검사하거나 시작하는 인코더 이름을 표시합니다.
    private static string GetEncoderName(RealtimeRecordingEncoderKind encoder) => encoder switch
    {
        RealtimeRecordingEncoderKind.NvidiaH264 => "NVIDIA",
        RealtimeRecordingEncoderKind.AmdH264 => "AMD",
        RealtimeRecordingEncoderKind.IntelQuickSyncH264 => "Intel QSV",
        RealtimeRecordingEncoderKind.MediaFoundationH264 => "MF 소프트웨어",
        _ => encoder.ToString()
    };

    // 경로 노출이나 프로세스 실행 없이 실행 파일 메타데이터를 진단 식별자로 만듭니다.
    private static string ReadFfmpegIdentity(string ffmpegPath)
    {
        var name = Path.GetFileName(ffmpegPath);
        try
        {
            var file = new FileInfo(ffmpegPath);
            return file.Exists ? $"{name};{file.Length};{file.LastWriteTimeUtc:O}" : name;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return name;
        }
    }

    // 검사와 선호 저장 실패를 기록하되 진단 파일 오류로 녹화 흐름을 중단하지 않습니다.
    private async Task RecordFailureAsync(ScreenRect rect, RealtimeRecordingEncodingOptions options,
        int exitCode, string output, string stage, RecordingStartupAttemptContext context,
        CancellationToken cancellationToken)
    {
        if (_diagnostics is null)
            return;
        try
        {
            await _diagnostics.AddAsync(new FfmpegRecordingDiagnostics(DateTimeOffset.UtcNow,
                options.Profile, options.EncoderKind, options.RateControlMode, options.FrameRate,
                options.VideoBitrateBitsPerSecond, options.MaxVideoBitrateBitsPerSecond,
                rect.Width, rect.Height, exitCode, output)
            {
                Stage = stage,
                UseHardwareEncoding = options.UseHardwareEncoding,
                Container = "mkv",
                UsedRememberedEncoder = context.UsedRememberedEncoder,
                IsRetry = context.IsRetry,
                FfmpegIdentity = context.FfmpegIdentity
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or OperationCanceledException)
        {
            // 진단 저장은 녹화 성공 여부를 바꾸지 않습니다.
        }
    }
}
