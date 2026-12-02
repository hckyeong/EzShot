using System.Diagnostics;
using System.Text.Json;
using EzShot.Core.Capture;
using EzShot.Core.Recording;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Recording;

namespace EzShot.DesktopHost;

public sealed partial class DesktopBackend
{
    private readonly object _recordingSync = new();
    private CancellationTokenSource? _preparation;
    private ActiveRecording? _recording;
    private Task<RecordingResult>? _stopping;
    private RecordingResult _recordingResult = new("idle", "녹화할 대상을 선택하세요.");
    private RecordingStartupCoordinator? _recordingStartup;

    private sealed record ActiveRecording(NativeScreenRecordingSession Video, WasapiLoopbackRecordingSession? Audio, TempRecordingStore Temporary);
    private sealed record RecordingResult(string State, string Message, Guid? AssetId = null);

    // 창 요청은 세션 상태, 시작·중지, 현재 관리 보관소 열기로만 제한합니다.
    private async Task<HostResponse> HandleRecordingAsync(string method, JsonElement args, CancellationToken token)
    {
        switch (method)
        {
            case "recording.status":
                lock (_recordingSync) return new(_recordingResult);
            case "recording.bounds":
                return new(CaptureBounds(args).Rectangle);
            case "recording.start":
                return new(await StartRecordingAsync(args, token).ConfigureAwait(false));
            case "recording.stop":
                return new(await StopRecordingAsync().ConfigureAwait(false));
            case "recording.openFolder":
                await VideoLibrary.LoadAsync(token).ConfigureAwait(false);
                var directory = VideoLibrary.CurrentRecordingDirectory;
                Directory.CreateDirectory(directory);
                Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true })?.Dispose();
                return new(null);
            default:
                throw new ArgumentException("지원하지 않는 녹화 요청입니다.");
        }
    }

    // 첫 출력이 확인되기 전에는 기존 인코더 후보 선택과 준비 취소 정책을 적용합니다.
    private async Task<RecordingResult> StartRecordingAsync(JsonElement args, CancellationToken token)
    {
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (_recordingSync)
        {
            if (_preparation is not null || _recording is not null || _stopping is not null)
                throw new InvalidOperationException("다른 녹화가 진행 중입니다.");
            _preparation = preparation;
            _recordingResult = new("preparing", "녹화를 준비하는 중입니다. Esc로 취소할 수 있습니다.");
        }
        ActiveRecording? session = null;
        try
        {
            var (rectangle, _) = CaptureBounds(args);
            var settings = CurrentSettings;
            var diagnostics = new FfmpegRecordingDiagnosticsStore(Path.Combine(WorkspaceRoot, "recording-diagnostics.json"));
            var recorder = new NativeScreenRecorder(diagnostics);
            var temporary = new TempRecordingStore(Path.Combine(WorkspaceRoot, "Recordings"));
            _recordingStartup ??= new RecordingStartupCoordinator(new NativeRecordingEncoderProbe(),
                new RecordingEncoderPreferenceStore(_paths.FilePath("recording-encoder-preference.json")), diagnostics);
            session = await _recordingStartup.StartAsync(rectangle, settings.RecordingFrameRate, settings.RecordingQualityProfile,
                (options, cancellation) => StartRecordingAttemptAsync(recorder, rectangle, options, temporary, settings.IncludeSystemAudio, cancellation),
                new Progress<string>(message =>
                {
                    lock (_recordingSync)
                        if (ReferenceEquals(_preparation, preparation) && _recording is null) _recordingResult = new("preparing", message);
                }), preparation.Token).ConfigureAwait(false);
            lock (_recordingSync)
            {
                preparation.Token.ThrowIfCancellationRequested();
                _recording = session;
                _recordingResult = new("running", "녹화 중입니다. Esc를 누르면 종료하고 영상 목록에 보관합니다.");
                _ = ObserveRecordingAsync(session);
                return _recordingResult;
            }
        }
        catch (OperationCanceledException)
        {
            if (session is not null) await ReleaseRecordingAsync(session).ConfigureAwait(false);
            lock (_recordingSync)
                return _recordingResult = new("idle", "녹화 준비가 취소되었습니다.");
        }
        catch (Exception error)
        {
            lock (_recordingSync)
                return _recordingResult = new("error", $"녹화 시작에 실패했습니다. {error.Message}");
        }
        finally
        {
            lock (_recordingSync) _preparation = null;
        }
    }

    // 영상과 선택적 시스템 오디오를 같은 시도의 고유 임시 경로에서 시작합니다.
    private static async Task<ActiveRecording> StartRecordingAttemptAsync(NativeScreenRecorder recorder, ScreenRect rectangle,
        RealtimeRecordingEncodingOptions options, TempRecordingStore temporary, bool includeAudio, CancellationToken token)
    {
        var path = temporary.CreateEncodedVideoPath();
        NativeScreenRecordingSession? video = null;
        WasapiLoopbackRecordingSession? audio = null;
        try
        {
            if (includeAudio)
                audio = await Task.Run(() => new WasapiLoopbackRecorder().StartRecording(path[..^".capture.mkv".Length] + ".system.wav"), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            video = recorder.StartEncodedVideoRecording(path, rectangle, options, attemptContext: RecordingStartupCoordinator.CurrentAttemptContext);
            await video.WaitForStartedAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
            if (!video.IsRunning)
                throw new FfmpegRecordingStartupException("첫 프레임 확인 직후 녹화가 종료되었습니다.",
                    "UnexpectedExit", "Startup", null, string.Empty, video.HasOutputFrames, false, true);
            return new(video, audio, temporary);
        }
        catch (Exception error)
        {
            if (video is not null) await ReleaseRecordingAsync(new(video, audio, temporary)).ConfigureAwait(false);
            else if (audio is not null) await audio.DisposeAsync().ConfigureAwait(false);
            if (video?.HasOutputFrames != true && error is not OperationCanceledException &&
                error is not FfmpegRecordingStartupException { PreserveOutput: true })
            {
                temporary.DeleteIfExists(path);
                if (audio is not null) temporary.DeleteIfExists(audio.WavPath);
            }
            throw;
        }
    }

    // 예기치 않은 종료에서도 확보한 녹화 파일을 같은 완료 흐름에서 확인합니다.
    private async Task ObserveRecordingAsync(ActiveRecording current)
    {
        var completion = await current.Video.Completion.ConfigureAwait(false);
        if (!completion.Unexpected) return;
        lock (_recordingSync)
        {
            if (!ReferenceEquals(_recording, current)) return;
        }
        await StopRecordingAsync().ConfigureAwait(false);
    }

    // 준비 중에는 취소하고 실제 종료와 파일 확정은 한 작업으로 공유합니다.
    private Task<RecordingResult> StopRecordingAsync()
    {
        lock (_recordingSync)
        {
            if (_stopping is not null) return _stopping;
            if (_recording is { } current)
            {
                _recording = null;
                _recordingResult = new("stopping", "녹화를 중지하는 중입니다.");
                return _stopping = Task.Run(() => FinishRecordingAsync(current));
            }
            _preparation?.Cancel();
            return Task.FromResult(_recordingResult);
        }
    }

    // 성공한 녹화를 기존 관리 라이브러리에 등록한 뒤 이 작업의 임시 파일만 삭제합니다.
    private async Task<RecordingResult> FinishRecordingAsync(ActiveRecording current)
    {
        RecordingResult result;
        try
        {
            var video = current.Video;
            var audio = current.Audio;
            var segment = await video.StopAsync(CancellationToken.None).ConfigureAwait(false);
            if (audio is not null) await audio.StopAsync().ConfigureAwait(false);
            if (segment.Duration < RecordingTrimRange.MinimumDuration)
            {
                RemoveRecordingTemporaries(current);
                result = new("idle", "녹화 시간이 너무 짧아 저장할 수 없습니다.");
            }
            else
            {
                var metadata = await new FfmpegMediaMetadataProbe().ReadRecordingAsync(segment.VideoPath, CancellationToken.None).ConfigureAwait(false);
                var audioPath = audio?.GetRecordedAudioPath();
                await VideoLibrary.LoadAsync().ConfigureAwait(false);
                var asset = await VideoLibrary.ImportRecordingAsync(new VideoAsset
                {
                    Id = Guid.NewGuid(), VideoPath = segment.VideoPath, Duration = metadata.Duration,
                    Width = metadata.Width, Height = metadata.Height, FrameRateNumerator = segment.FrameRate,
                    Name = $"캡처 {DateTime.Now:MM-dd HH:mm:ss}", CreatedAt = DateTimeOffset.Now, Ownership = VideoAssetOwnership.Managed,
                    AudioKind = audioPath is null ? VideoAudioKind.None : VideoAudioKind.Sidecar, AudioPath = audioPath,
                    AudioOffset = audioPath is not null && audio is not null ? audio.StartedAtUtc - video.StartedAtUtc : TimeSpan.Zero
                }).ConfigureAwait(false);
                RemoveRecordingTemporaries(current);
                result = new("saved", "영상 목록에 보관했습니다. 영상 편집창에서 편집할 수 있습니다.", asset.Id);
            }
        }
        catch (Exception error)
        {
            result = new("error", $"녹화 등록을 완료하지 못했습니다. 생성 중이던 원본은 보존했습니다. {error.Message}");
        }
        finally
        {
            await ReleaseRecordingAsync(current).ConfigureAwait(false);
        }
        lock (_recordingSync)
        {
            _stopping = null;
            return _recordingResult = result;
        }
    }

    // 녹화 등록 후 정의된 전용 폴더 내 파일만 회수합니다.
    private static void RemoveRecordingTemporaries(ActiveRecording current)
    {
        current.Temporary.DeleteIfExists(current.Video.VideoPath);
        if (current.Audio is not null) current.Temporary.DeleteIfExists(current.Audio.WavPath);
    }

    // 오류 정리에서도 오디오와 영상의 네이티브 세션을 각각 확실히 반환합니다.
    private static async Task ReleaseRecordingAsync(ActiveRecording current)
    {
        try
        {
            if (current.Audio is not null) await current.Audio.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException) { }
        finally
        {
            await current.Video.DisposeAsync().ConfigureAwait(false);
        }
    }

    // 호스트가 닫힐 때 같은 기록 확정 경로를 끝까지 기다립니다.
    private void DisposeRecording() => _ = StopRecordingAsync().GetAwaiter().GetResult();
}
