using EzShot.App.Overlays;
using EzShot.App.Services;
using EzShot.Core.Capture;
using EzShot.Core.Display;
using EzShot.Core.Recording;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Recording;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace EzShot.App.Views;

public sealed partial class RecordingPage : Page
{
    private const string CannotOverwriteInputVideoMessage = "원본 영상 파일과 같은 경로로 저장할 수 없습니다. 다른 파일 이름을 선택해 주세요.";

    private FfmpegRecordingSession? _recordingSession;
    private WasapiLoopbackRecordingSession? _systemAudioSession;
    private RecordingOverlayWindow? _recordingOverlay;
    private RecordingEscapeStopHook? _escapeStopHook;
    private bool _isBusy;
    private bool _isEscapeStopQueued;
    private bool _isMonitorListAvailable;
    private bool _shouldRestoreCaptureHistoryAfterRecording;
    private bool _shouldRestoreImageEditorAfterRecording;
    private MainWindowVisibilityState? _mainWindowStateBeforeRecording;
    private CancellationTokenSource? _recordingPreparation;
    private string? _preservedPreparationVideoPath;
    private TaskCompletionSource? _preparationFinished;
    private TaskCompletionSource? _stopFinished;
    private Microsoft.UI.Xaml.Window? _recordingOwner;
    private AppWindow? _recordingOwnerAppWindow;
    private bool _isRecordingOwnerClosing;

    // 화면을 왕복해도 같은 녹화 상태를 사용하여 단축키의 중복 시작을 막습니다.
    public RecordingPage()
    {
        InitializeComponent();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        LoadMonitorList();
        InitializeRecordingState();
    }

    private void InitializeRecordingState()
    {
        if (AppServices.FfmpegPath is null)
        {
            SetStatus(@"FFmpeg 실행 파일을 찾을 수 없습니다. 설치 폴더의 tools\ffmpeg\ffmpeg.exe가 누락되었거나 PATH에서 FFmpeg를 찾을 수 없습니다.");
            SetControls(isRecording: false, isBusy: false);
            return;
        }

        SetStatus("녹화할 대상을 선택하세요.");
        SetControls(isRecording: false, isBusy: false);
    }

    private async void AreaRecordingButton_Click(object sender, RoutedEventArgs e)
    {
        await StartAreaRecordingAsync(restoreMainWindowAfterRecording: true);
    }

    private async void UnitRegionRecordingButton_Click(object sender, RoutedEventArgs e)
    {
        await StartUnitRegionRecordingAsync(restoreMainWindowAfterRecording: true);
    }

    private async void FullScreenRecordingButton_Click(object sender, RoutedEventArgs e)
    {
        await StartFullScreenRecordingAsync(restoreMainWindowAfterRecording: true);
    }

    private async void MonitorRecordingButton_Click(object sender, RoutedEventArgs e)
    {
        await StartMonitorRecordingAsync(restoreMainWindowAfterRecording: true);
    }

    private void OpenSaveFolderButton_Click(object sender, RoutedEventArgs e)
    {
        OpenRecordingSaveFolder(showMissingStatus: true);
    }

    private async void OpenExistingVideoEditButton_Click(object sender, RoutedEventArgs e)
    {
        await EditExistingMp4Async();
    }

    // 외부 MP4를 라이브러리에 등록하고 현재 영상 편집본을 유지한 채 엽니다.
    private async Task EditExistingMp4Async()
    {
        if (_isBusy || _recordingSession is not null)
        {
            return;
        }

        var probe = AppServices.CreateMediaMetadataProbe();
        if (probe is null)
        {
            SetStatus("FFmpeg 실행 파일을 찾을 수 없어 영상 파일을 편집할 수 없습니다.");
            return;
        }

        try
        {
            SetControls(isRecording: false, isBusy: true);

            var inputPath = await PickExistingMp4PathAsync();
            if (inputPath is null)
            {
                SetStatus("영상 파일 편집이 취소되었습니다.");
                return;
            }

            SetStatus("영상 파일 정보를 확인하는 중입니다.");
            var asset = await VideoEditorWindow.ReadExternalAssetAsync(inputPath);
            await AppServices.VideoLibrary.AddExternalAsync(asset);
            await VideoEditorWindow.ShowAsync(asset.Id);
            SetStatus("영상 목록에 추가했습니다. 타임라인으로 끌어 놓아 편집하세요.");
        }
        catch (Exception ex)
        {
            SetStatus($"영상 파일을 편집할 수 없습니다. {ex.Message}");
        }
        finally
        {
            SetControls(isRecording: false, isBusy: false);
        }
    }

    // 녹화하지 않아도 기존 영상 목록과 저장한 타임라인을 엽니다.
    private async void OpenVideoEditorButton_Click(object sender, RoutedEventArgs e)
    {
        try { await VideoEditorWindow.ShowAsync(); }
        catch (Exception ex) { SetStatus($"영상 편집창을 열 수 없습니다. {ex.Message}"); }
    }

    private async Task<string?> PickExistingMp4PathAsync()
    {
        if (AppServices.MainWindow is not { } ownerWindow)
        {
            return null;
        }

        var picker = new FileOpenPicker(ownerWindow.AppWindow.Id)
        {
            SuggestedStartLocation = PickerLocationId.VideosLibrary
        };
        picker.FileTypeFilter.Add(".mp4");

        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    public async Task StartAreaRecordingAsync()
    {
        await StartAreaRecordingAsync(restoreMainWindowAfterRecording: false);
    }

    private async Task StartAreaRecordingAsync(bool restoreMainWindowAfterRecording)
    {
        if (_isBusy || _recordingSession is not null)
        {
            return;
        }

        SetControls(isRecording: false, isBusy: true);
        SetStatus("녹화 영역을 선택하세요.");

        var mainWindow = AppServices.MainWindow;
        _mainWindowStateBeforeRecording = MainWindowVisibilityState.Capture(mainWindow, restoreWhenHidden: restoreMainWindowAfterRecording);
        HideCaptureHistoryForRecording();
        HideImageEditorForRecording();

        try
        {
            await AreaSelectionService.HideMainWindowForAreaSelectionAsync(mainWindow);
            var selection = await AreaSelectionService.SelectAsync();
            if (selection is null)
            {
                SetStatus("영역 녹화가 취소되었습니다.");
                return;
            }

            AppServices.LastCaptureRect = selection.SelectedRect;
            await StartRecordingAsync(selection.SelectedRect, "영역 녹화");
        }
        catch (Exception ex)
        {
            SetStatus($"녹화를 시작하지 못했습니다. {ex.Message}");
        }
        finally
        {
            if (_recordingSession is null)
            {
                RestoreMainWindowAfterRecording();
                RestoreCaptureHistoryAfterRecording();
                RestoreImageEditorAfterRecording();
                SetControls(isRecording: false, isBusy: false);
            }
        }
    }

    private async Task StartFullScreenRecordingAsync(bool restoreMainWindowAfterRecording)
    {
        if (_isBusy || _recordingSession is not null)
        {
            return;
        }

        var mainWindow = AppServices.MainWindow;
        _mainWindowStateBeforeRecording = MainWindowVisibilityState.Capture(mainWindow, restoreWhenHidden: restoreMainWindowAfterRecording);
        HideCaptureHistoryForRecording();
        HideImageEditorForRecording();

        try
        {
            SetControls(isRecording: false, isBusy: true);
            HideMainWindowForRecording(mainWindow);
            await Task.Delay(120);

            var rect = AppServices.ScreenshotCapture.GetVirtualScreenBounds();
            await StartRecordingAsync(rect, "전체 화면 녹화");
        }
        catch (Exception ex)
        {
            SetStatus($"녹화를 시작하지 못했습니다. {ex.Message}");
            RestoreMainWindowAfterRecording();
            RestoreCaptureHistoryAfterRecording();
            RestoreImageEditorAfterRecording();
            SetControls(isRecording: false, isBusy: false);
        }
    }

    public async Task StartUnitRegionRecordingAsync()
    {
        await StartUnitRegionRecordingAsync(restoreMainWindowAfterRecording: false);
    }

    private async Task StartUnitRegionRecordingAsync(bool restoreMainWindowAfterRecording)
    {
        if (_isBusy || _recordingSession is not null)
        {
            return;
        }

        SetControls(isRecording: false, isBusy: true);
        SetStatus("녹화할 단위영역을 선택하세요.");

        var mainWindow = AppServices.MainWindow;
        _mainWindowStateBeforeRecording = MainWindowVisibilityState.Capture(mainWindow, restoreWhenHidden: restoreMainWindowAfterRecording);
        HideCaptureHistoryForRecording();
        HideImageEditorForRecording();

        try
        {
            HideMainWindowForRecording(mainWindow);
            var candidate = await UnitRegionSelectionService.SelectAsync();
            if (candidate is null)
            {
                SetStatus("단위영역 녹화가 취소되었습니다.");
                return;
            }

            AppServices.LastCaptureRect = candidate.Bounds;
            await StartRecordingAsync(candidate.Bounds, "단위영역 녹화");
        }
        catch (Exception ex)
        {
            SetStatus($"녹화를 시작하지 못했습니다. {ex.Message}");
        }
        finally
        {
            if (_recordingSession is null)
            {
                RestoreMainWindowAfterRecording();
                RestoreCaptureHistoryAfterRecording();
                RestoreImageEditorAfterRecording();
                SetControls(isRecording: false, isBusy: false);
            }
        }
    }

    public async Task StartMonitorRecordingAsync()
    {
        await StartMonitorRecordingAsync(restoreMainWindowAfterRecording: false);
    }

    private async Task StartMonitorRecordingAsync(bool restoreMainWindowAfterRecording)
    {
        if (_isBusy || _recordingSession is not null)
        {
            return;
        }

        if (RecordingMonitorComboBox.SelectedItem is not DisplayMonitor monitor)
        {
            SetStatus("녹화할 모니터를 선택하세요.");
            return;
        }

        var mainWindow = AppServices.MainWindow;
        _mainWindowStateBeforeRecording = MainWindowVisibilityState.Capture(mainWindow, restoreWhenHidden: restoreMainWindowAfterRecording);
        HideCaptureHistoryForRecording();
        HideImageEditorForRecording();

        try
        {
            SetControls(isRecording: false, isBusy: true);
            HideMainWindowForRecording(mainWindow);
            await Task.Delay(120);

            await StartRecordingAsync(monitor.Bounds, "선택 모니터 녹화");
        }
        catch (Exception ex)
        {
            SetStatus($"녹화를 시작하지 못했습니다. {ex.Message}");
            RestoreMainWindowAfterRecording();
            RestoreCaptureHistoryAfterRecording();
            RestoreImageEditorAfterRecording();
            SetControls(isRecording: false, isBusy: false);
        }
    }

    // 성공한 인코더를 우선 사용하고 실제 프레임 확인 뒤에만 녹화 중으로 전환합니다.
    private async Task StartRecordingAsync(ScreenRect rect, string modeName)
    {
        var recorder = AppServices.CreateScreenRecorder();
        if (recorder is null)
        {
            throw new InvalidOperationException("FFmpeg 실행 파일을 찾을 수 없습니다.");
        }

        AppServices.VerifyRecordingStorageAccess();
        var settings = AppServices.CurrentSettings;
        using var preparation = new CancellationTokenSource();
        _recordingPreparation = preparation;
        _preparationFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _preservedPreparationVideoPath = null;
        StartedRecording? started = null;

        try
        {
            AttachRecordingOwner();
            EnableRecordingEscapeStop();
            SetControls(isRecording: false, isBusy: true);
            SetStatus("녹화를 준비하는 중입니다. Esc로 취소할 수 있습니다.");
            var progress = new Progress<string>(message =>
            {
                if (ReferenceEquals(_recordingPreparation, preparation))
                    SetStatus($"{message} Esc로 취소할 수 있습니다.");
            });
            started = await AppServices.CreateRecordingStartupCoordinator().StartAsync(
                rect, settings.RecordingFrameRate, settings.RecordingQualityProfile,
                (options, token) => StartRecordingAttemptOnDispatcherAsync(
                    recorder, rect, options, settings.IncludeSystemAudio, token,
                    RecordingStartupCoordinator.CurrentAttemptContext),
                progress, preparation.Token);
            preparation.Token.ThrowIfCancellationRequested();
            _recordingSession = started.Session;
            _systemAudioSession = started.Audio;
            SetStatus($"{modeName} 중입니다. Esc를 누르면 종료하고 영상 목록에 보관합니다.");
            SetControls(isRecording: true, isBusy: false);
            _ = ObserveRecordingCompletionAsync(started.Session);
        }
        catch (OperationCanceledException) when (preparation.IsCancellationRequested)
        {
            if (started is not null)
                await CleanupRecordingAttemptAsync(started.Session, started.Audio, started.Session.VideoPath, preserveOutput: true);
            SetStatus("녹화 준비가 취소되었습니다." + PreservedPreparationMessage());
            RestoreMainWindowAfterRecording();
            RestoreCaptureHistoryAfterRecording();
            RestoreImageEditorAfterRecording();
            SetControls(isRecording: false, isBusy: false);
        }
        catch (Exception error)
        {
            if (_preservedPreparationVideoPath is not null)
                throw new InvalidOperationException(error.Message + PreservedPreparationMessage(), error);
            throw;
        }
        finally
        {
            try
            {
                _recordingPreparation = null;
                _isEscapeStopQueued = false;
                if (_recordingSession is null)
                {
                    DisableRecordingEscapeStop();
                    CloseRecordingOverlay();
                    DetachRecordingOwner();
                }
            }
            finally { _preparationFinished.TrySetResult(); }
        }
    }

    // 이벤트를 등록한 창 객체를 보관해 메모리 회수 뒤에도 같은 객체에서 감시를 해제합니다.
    private void AttachRecordingOwner()
    {
        var owner = AppServices.MainWindow;
        if (ReferenceEquals(_recordingOwner, owner) && _recordingOwnerAppWindow is not null) return;
        DetachRecordingOwner();
        if (owner is null) return;
        _recordingOwner = owner;
        _recordingOwnerAppWindow = owner.AppWindow;
        _recordingOwnerAppWindow.Closing += RecordingOwner_Closing;
    }

    // 등록 당시의 창 객체에서 감시를 해제한 뒤 소유 참조를 함께 비웁니다.
    private void DetachRecordingOwner()
    {
        if (_recordingOwnerAppWindow is not null)
            _recordingOwnerAppWindow.Closing -= RecordingOwner_Closing;
        _recordingOwnerAppWindow = null;
        _recordingOwner = null;
    }

    // 실제 녹화 작업이 남은 경우에만 닫기를 보류하고 정리가 끝나면 소유 창을 닫습니다.
    private async void RecordingOwner_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (args.Cancel || _recordingOwner is not { } owner || _recordingOwnerAppWindow is null) return;
        if (_recordingSession is null &&
            _preparationFinished?.Task.IsCompleted != false && _stopFinished?.Task.IsCompleted != false)
        {
            DetachRecordingOwner();
            return;
        }
        args.Cancel = true;
        if (_isRecordingOwnerClosing) return;
        _isRecordingOwnerClosing = true;
        try
        {
            _recordingPreparation?.Cancel();
            if (_preparationFinished is not null) await _preparationFinished.Task;
            if (_recordingSession is not null) await StopRecordingAsync();
            if (_stopFinished is not null) await _stopFinished.Task;
        }
        catch (Exception error)
        {
            SetStatus($"종료 중 녹화 정리를 완료하지 못했습니다. 생성된 파일은 삭제하지 않습니다. {error.Message}");
        }
        finally
        {
            try
            {
                DisableRecordingEscapeStop();
                CloseRecordingOverlay();
            }
            finally
            {
                DetachRecordingOwner();
                owner.Close();
            }
        }
    }

    // 백그라운드 후보 검사에서 호출되더라도 녹화 안내 창은 UI 스레드에서 다룹니다.
    private Task<StartedRecording> StartRecordingAttemptOnDispatcherAsync(FfmpegScreenRecorder recorder,
        ScreenRect rect, RealtimeRecordingEncodingOptions options, bool includeAudio, CancellationToken token,
        RecordingStartupAttemptContext? attemptContext)
    {
        if (DispatcherQueue.HasThreadAccess)
            return StartRecordingAttemptAsync(recorder, rect, options, includeAudio, token, attemptContext);
        var completion = new TaskCompletionSource<StartedRecording>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            try { completion.TrySetResult(await StartRecordingAttemptAsync(recorder, rect, options, includeAudio, token, attemptContext)); }
            catch (OperationCanceledException) { completion.TrySetCanceled(token); }
            catch (Exception error) { completion.TrySetException(error); }
        })) completion.TrySetException(new InvalidOperationException("녹화 창이 종료되어 준비를 계속할 수 없습니다."));
        return completion.Task;
    }

    // 각 후보에 독립된 영상과 오디오를 만들고 시작 실패 시 해당 시도의 자원을 정리합니다.
    private async Task<StartedRecording> StartRecordingAttemptAsync(FfmpegScreenRecorder recorder,
        ScreenRect rect, RealtimeRecordingEncodingOptions options, bool includeAudio, CancellationToken token,
        RecordingStartupAttemptContext? attemptContext)
    {
        token.ThrowIfCancellationRequested();
        var videoPath = AppServices.RecordingStore.CreateEncodedVideoPath();
        FfmpegRecordingSession? session = null;
        WasapiLoopbackRecordingSession? audio = null;
        try
        {
            CloseRecordingOverlay();
            _recordingOverlay = new RecordingOverlayWindow(rect);
            _recordingOverlay.ShowOverlay();
            if (includeAudio) audio = await StartSystemAudioRecordingAsync(token);
            token.ThrowIfCancellationRequested();
            session = recorder.StartEncodedVideoRecording(videoPath, rect, options, drawMouse: true, attemptContext);
            await session.WaitForStartedAsync(TimeSpan.FromSeconds(10), token);
            token.ThrowIfCancellationRequested();
            if (!session.IsRunning)
                throw new FfmpegRecordingStartupException("첫 프레임 확인 직후 녹화가 종료되었습니다.",
                    "UnexpectedExit", "Startup", null, string.Empty, session.HasOutputFrames,
                    canRetryWithAnotherEncoder: false, preserveOutput: true);
            return new StartedRecording(session, audio);
        }
        catch (Exception error)
        {
            var preserve = session is not null &&
                (session.HasOutputFrames || error is not FfmpegRecordingStartupException failure || failure.PreserveOutput);
            await CleanupRecordingAttemptAsync(session, audio, videoPath, preserve);
            CloseRecordingOverlay();
            throw;
        }
    }

    // 실패한 시도의 영상·오디오를 종료하고 출력이 없다고 확정된 파일만 삭제합니다.
    private async Task CleanupRecordingAttemptAsync(FfmpegRecordingSession? session,
        WasapiLoopbackRecordingSession? audio, string videoPath, bool preserveOutput)
    {
        await StopSystemAudioRecordingBestEffortAsync(audio);
        if (session is not null)
        {
            try
            {
                if (session.IsRunning) await session.StopAsync(CancellationToken.None);
            }
            catch (Exception) { /* 원래 시작 실패를 유지하고 생성된 결과는 아래에서 보존합니다. */ }
            finally
            {
                preserveOutput |= session.HasOutputFrames;
                await session.DisposeAsync();
            }
        }
        if (preserveOutput && File.Exists(videoPath))
            _preservedPreparationVideoPath = videoPath;
        else
        {
            TryDeleteTempVideo(videoPath);
            DeleteSystemAudioIfExists(audio?.WavPath);
        }
    }

    // 준비 도중 일부 출력이 생긴 경우 실제 유효성 확인 전에도 원본의 위치를 알립니다.
    private string PreservedPreparationMessage() => _preservedPreparationVideoPath is null
        ? string.Empty : $" 생성 중이던 원본은 보존했습니다: {_preservedPreparationVideoPath}";

    // 중지 버튼을 기다리지 않고 녹화 프로세스의 예기치 않은 종료를 UI에 반영합니다.
    private async Task ObserveRecordingCompletionAsync(FfmpegRecordingSession session)
    {
        var completion = await session.Completion.ConfigureAwait(false);
        if (!completion.Unexpected) return;
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (ReferenceEquals(_recordingSession, session))
                await StopRecordingAsync(unexpectedExit: true);
        });
    }

    private sealed record StartedRecording(FfmpegRecordingSession Session, WasapiLoopbackRecordingSession? Audio);

    private void HideCaptureHistoryForRecording()
    {
        if (CaptureHistoryDialog.HideForCaptureOrRecording())
        {
            _shouldRestoreCaptureHistoryAfterRecording = true;
        }
    }

    // 앱 종료 중에는 창을 다시 열지 않고 일반 중지 때만 캡처 목록을 복원합니다.
    private void RestoreCaptureHistoryAfterRecording()
    {
        if (_isRecordingOwnerClosing || !_shouldRestoreCaptureHistoryAfterRecording)
        {
            return;
        }

        CaptureHistoryDialog.RestoreAfterCaptureOrRecording();
        _shouldRestoreCaptureHistoryAfterRecording = false;
    }

    // 녹화 결과에 이미지·영상 편집창이 포함되지 않도록 함께 숨깁니다.
    private void HideImageEditorForRecording()
    {
        VideoEditorWindow.HideForRecording();
        var wasHidden = ImageEditorWindow.HideForCaptureOrRecording();
        if (wasHidden)
        {
            _shouldRestoreImageEditorAfterRecording = true;
        }
    }

    // 녹화 전 보이던 편집창을 각자의 표시 상태에 따라 복원합니다.
    private void RestoreImageEditorAfterRecording()
    {
        if (_isRecordingOwnerClosing) return;
        VideoEditorWindow.RestoreAfterRecording();
        if (!_shouldRestoreImageEditorAfterRecording)
        {
            return;
        }

        ImageEditorWindow.RestoreAfterCaptureOrRecording();
        _shouldRestoreImageEditorAfterRecording = false;
    }

    // 일반 중지 때만 녹화 전 메인 창 표시 상태를 복원합니다.
    private void RestoreMainWindowAfterRecording()
    {
        if (_isRecordingOwnerClosing) return;
        _mainWindowStateBeforeRecording?.RestoreIfNeeded();
        _mainWindowStateBeforeRecording = null;
    }

    private void LoadMonitorList()
    {
        try
        {
            var monitors = AppServices.DisplayMonitors.GetMonitors();
            RecordingMonitorComboBox.ItemsSource = monitors;
            _isMonitorListAvailable = monitors.Count > 0;

            if (_isMonitorListAvailable)
            {
                RecordingMonitorComboBox.IsEnabled = true;
                MonitorRecordingButton.IsEnabled = true;
                RecordingMonitorComboBox.SelectedIndex = 0;
                return;
            }

            RecordingMonitorComboBox.IsEnabled = false;
            MonitorRecordingButton.IsEnabled = false;
            SetStatus("검색된 모니터가 없습니다.");
        }
        catch (InvalidOperationException ex)
        {
            RecordingMonitorComboBox.ItemsSource = Array.Empty<DisplayMonitor>();
            RecordingMonitorComboBox.IsEnabled = false;
            MonitorRecordingButton.IsEnabled = false;
            _isMonitorListAvailable = false;
            SetStatus($"모니터 목록을 불러올 수 없습니다. {ex.Message}");
        }
    }

    // 한 번만 세션 소유권을 가져와 정상 중지와 예기치 않은 종료의 결과를 처리합니다.
    private async Task StopRecordingAsync(bool unexpectedExit = false)
    {
        if (_isBusy || _recordingSession is null)
        {
            return;
        }

        var session = _recordingSession;
        _stopFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _recordingSession = null;
        var systemAudioSession = _systemAudioSession;
        _systemAudioSession = null;
        var systemAudioPath = systemAudioSession?.WavPath;
        var systemAudioStartOffset = systemAudioSession is null
            ? TimeSpan.Zero
            : systemAudioSession.StartedAtUtc - session.StartedAtUtc;

        try
        {
            DisableRecordingEscapeStop();
            CloseRecordingOverlay();
            SetControls(isRecording: true, isBusy: true);
            SetStatus("녹화를 중지하는 중입니다.");
            var segment = await session.StopAsync(CancellationToken.None);
            await StopSystemAudioRecordingAsync(systemAudioSession, CancellationToken.None);
            RestoreMainWindowAfterRecording();

            if (segment.Duration < RecordingTrimRange.MinimumDuration)
            {
                SetStatus("녹화 시간이 너무 짧아 저장할 수 없습니다.");
                AppServices.RecordingStore.DeleteIfExists(segment.VideoPath);
                DeleteSystemAudioIfExists(systemAudioPath);
                return;
            }

            var recordedAudioPath = systemAudioSession?.GetRecordedAudioPath();
            var metadata = await (AppServices.CreateMediaMetadataProbe()
                ?? throw new InvalidOperationException("FFmpeg를 찾을 수 없습니다."))
                .ReadRecordingAsync(segment.VideoPath, CancellationToken.None);
            var asset = await AppServices.VideoLibrary.ImportRecordingAsync(new VideoAsset
            {
                Id = Guid.NewGuid(), VideoPath = segment.VideoPath, Duration = metadata.Duration,
                Width = metadata.Width, Height = metadata.Height,
                FrameRateNumerator = segment.FrameRate, FrameRateDenominator = 1,
                Name = $"캡처 {DateTime.Now:MM-dd HH:mm:ss}", CreatedAt = DateTimeOffset.Now,
                Ownership = VideoAssetOwnership.Managed,
                AudioKind = recordedAudioPath is null ? VideoAudioKind.None : VideoAudioKind.Sidecar,
                AudioPath = recordedAudioPath,
                AudioOffset = recordedAudioPath is null ? TimeSpan.Zero : systemAudioStartOffset
            });
            AppServices.RecordingStore.DeleteIfExists(segment.VideoPath);
            DeleteSystemAudioIfExists(systemAudioPath);
            if (!_isRecordingOwnerClosing)
                await VideoEditorWindow.ShowAsync(asset.Id, insertIntoEmptyTimeline: true);
            SetStatus(unexpectedExit
                ? "녹화가 예기치 않게 종료되어 확보한 영상을 목록에 보관했습니다."
                : "영상 목록에 보관했습니다. 영상 편집창에서 편집할 수 있습니다.");
        }
        catch (Exception ex)
        {
            await StopSystemAudioRecordingBestEffortAsync(systemAudioSession);
            var outputDescription = session.HasOutputFrames
                ? "확보한 원본은 삭제하지 않았습니다."
                : "정상 영상 생성 여부를 확인하지 못했습니다. 생성 중이던 파일은 보존했습니다.";
            SetStatus($"녹화 등록을 완료하지 못했습니다. {outputDescription} {ex.Message}");
        }
        finally
        {
            try
            {
                try { await session.DisposeAsync(); }
                catch (Exception error) { SetStatus($"녹화 자원 정리를 완료하지 못했습니다. {error.Message}"); }
                _isEscapeStopQueued = false;
                SetControls(isRecording: false, isBusy: false);
                RestoreCaptureHistoryAfterRecording();
                RestoreImageEditorAfterRecording();
                RestoreMainWindowAfterRecording();
            }
            finally
            {
                try { DetachRecordingOwner(); }
                finally { _stopFinished.TrySetResult(); }
            }
        }
    }

    // 확정한 배속의 출력 길이로 진행률을 보고하고 변환 실패에 적용 배속을 함께 안내합니다.
    private async Task SaveVideoEditSourceAsync(
        VideoEditSource source,
        string? systemAudioPath,
        TimeSpan systemAudioStartOffset)
    {
        PreparedRecordingSave? preparedSave = null;
        RecordingSaveProgressWindow? progressWindow = null;

        try
        {
            preparedSave = await PrepareVideoEditSaveAsync(source, systemAudioPath, systemAudioStartOffset);
            if (preparedSave is null)
            {
                if (source.DeleteVideoAfterWorkflow)
                {
                    AppServices.RecordingStore.DeleteIfExists(source.VideoPath);
                }

                return;
            }

            SetStatus("영상 파일을 저장하는 중입니다.");
            var runner = new FfmpegProcessRunner(AppServices.FfmpegPath!);
            progressWindow = ShowSaveProgressWindow();
            var progress = new Progress<FfmpegProgress>(progress => progressWindow.UpdateProgress(progress));
            try
            {
                await runner.RunAsync(preparedSave.FfmpegArguments, preparedSave.ActualDuration, progress, CancellationToken.None);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var speed = RecordingPlaybackSpeedPolicy.Format(preparedSave.Selection.PlaybackSpeed);
                throw new InvalidOperationException(
                    $"배속 {speed}배 영상·오디오 변환에 실패했습니다. {exception.Message}", exception);
            }

            if (source.DeleteVideoAfterWorkflow)
            {
                AppServices.RecordingStore.DeleteIfExists(source.VideoPath);
            }

            DeletePreviewIfExists(preparedSave.PreviewPath);
            UpdateLastRecordingSaveDirectory(preparedSave.OutputPath);
            SetStatus($"영상 저장 완료: {preparedSave.OutputPath}");
            OpenRecordingSaveFolder(showMissingStatus: false);
        }
        catch
        {
            if (source.DeleteVideoAfterWorkflow)
            {
                TryDeleteTempVideo(source.VideoPath);
            }

            DeletePreviewIfExists(preparedSave?.PreviewPath);
            throw;
        }
        finally
        {
            CloseSaveProgressWindow(progressWindow);
        }
    }

    // 편집 배속과 트림을 확정하고 원본을 보호하는 저장 경로와 결과 길이를 준비합니다.
    private async Task<PreparedRecordingSave?> PrepareVideoEditSaveAsync(
        VideoEditSource source,
        string? systemAudioPath,
        TimeSpan systemAudioStartOffset)
    {
        var dialog = new RecordingSaveDialog(
            source,
            cancellationToken => CreateRecordingPreviewAsync(
                source.VideoPath,
                source.SourceRect,
                source.SourceFrameRate,
                cancellationToken));

        while (true)
        {
            var shouldSave = await dialog.ShowSaveWindowAsync();
            if (!shouldSave)
            {
                DeletePreviewIfExists(dialog.PreviewPath);
                RecordingStatusText.Text = "영상 저장이 취소되었습니다.";
                return null;
            }

            try
            {
                var selection = dialog.CreateSelection();
                var outputPath = await PickSavePathAsync(
                    selection,
                    dialog,
                    source.SuggestedFileName,
                    source.VideoPath);
                if (outputPath is null)
                {
                    dialog.RestoreAfterCanceledSavePathPicker();
                    RecordingStatusText.Text = "영상 저장 위치 선택이 취소되었습니다.";
                    continue;
                }

                dialog.CloseAfterSavePathPicker();
                var ffmpegArguments = BuildFfmpegArguments(
                    source,
                    outputPath,
                    selection,
                    systemAudioPath,
                    systemAudioStartOffset);
                return new PreparedRecordingSave(
                    outputPath,
                    selection,
                    source.SourceFrameRate,
                    selection.OutputDuration,
                    ffmpegArguments,
                    dialog.PreviewPath);
            }
            catch (InvalidOperationException ex) when (ex.Message == CannotOverwriteInputVideoMessage)
            {
                dialog.RestoreAfterCanceledSavePathPicker();
                RecordingStatusText.Text = ex.Message;
                continue;
            }
            catch
            {
                dialog.CloseAfterSavePathPicker();
                DeletePreviewIfExists(dialog.PreviewPath);
                throw;
            }
        }
    }

    private static async Task<string> CreateRecordingPreviewAsync(
        string videoPath,
        ScreenRect sourceRect,
        int sourceFrameRate,
        CancellationToken cancellationToken)
    {
        var previewService = AppServices.CreateRecordingPreviewService()
            ?? throw new InvalidOperationException("FFmpeg 실행 파일을 찾을 수 없어 미리보기를 생성할 수 없습니다.");

        return await previewService.CreatePreviewAsync(
            videoPath,
            sourceRect,
            sourceFrameRate,
            cancellationToken);
    }

    private static async Task<WasapiLoopbackRecordingSession> StartSystemAudioRecordingAsync(CancellationToken cancellationToken)
    {
        var wavPath = AppServices.CreateSystemAudioWavPath();
        var recorder = AppServices.CreateSystemAudioRecorder();

        try
        {
            return await Task.Run(() => recorder.StartRecording(wavPath), cancellationToken);
        }
        catch
        {
            DeleteSystemAudioIfExists(wavPath);
            throw;
        }
    }

    private static async Task StopSystemAudioRecordingAsync(
        WasapiLoopbackRecordingSession? session,
        CancellationToken cancellationToken)
    {
        if (session is null)
        {
            return;
        }

        await session.StopAsync(cancellationToken);
    }

    private static async Task StopSystemAudioRecordingBestEffortAsync(WasapiLoopbackRecordingSession? session)
    {
        if (session is null)
        {
            return;
        }

        try
        {
            await session.StopAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            // 저장 흐름의 주 오류를 유지하기 위해 시스템 오디오 중지 실패는 무시합니다.
        }
    }

    private async Task<string?> PickSavePathAsync(
        RecordingSaveSelection selection,
        Window ownerWindow,
        string suggestedFileName,
        string inputPath)
    {
        var picker = new FileSavePicker(ownerWindow.AppWindow.Id)
        {
            SuggestedStartLocation = PickerLocationId.VideosLibrary,
            SuggestedFileName = suggestedFileName
        };
        picker.FileTypeChoices.Add(selection.FileTypeDescription, new List<string> { selection.FileExtension });

        var pickedPath = ownerWindow is RecordingSaveDialog recordingSaveDialog
            ? await PickSavePathWithTopmostSuspendedAsync(picker, recordingSaveDialog)
            : (await picker.PickSaveFileAsync())?.Path;

        if (pickedPath is null)
        {
            return null;
        }

        if (string.Equals(
            Path.GetFullPath(pickedPath),
            Path.GetFullPath(inputPath),
            StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(CannotOverwriteInputVideoMessage);
        }

        return pickedPath;
    }

    private static async Task<string?> PickSavePathWithTopmostSuspendedAsync(
        FileSavePicker picker,
        RecordingSaveDialog recordingSaveDialog)
    {
        using (recordingSaveDialog.SuspendTopmostForModalDialog())
        {
            var pickedFile = await picker.PickSaveFileAsync();
            return pickedFile?.Path;
        }
    }

    // 같은 배속을 GIF와 외부 MP4 또는 녹화 영상의 최종 저장 명령에 전달합니다.
    private static string BuildFfmpegArguments(
        VideoEditSource source,
        string outputPath,
        RecordingSaveSelection selection,
        string? systemAudioPath,
        TimeSpan systemAudioStartOffset)
    {
        if (selection.Format == RecordingSaveFormat.Gif)
        {
            return FfmpegCommandBuilder.BuildGifFromEncodedInputArgs(
                source.VideoPath,
                outputPath,
                source.SourceRect,
                selection.GifQuality,
                selection.TrimRange,
                playbackSpeed: selection.PlaybackSpeed);
        }

        if (!source.DeleteVideoAfterWorkflow)
        {
            return FfmpegCommandBuilder.BuildMp4FromMediaInputArgs(
                source.VideoPath,
                outputPath,
                source.SourceRect,
                selection.Mp4Quality,
                selection.TrimRange,
                includeInputAudio: source.IncludeAudio,
                playbackSpeed: selection.PlaybackSpeed);
        }

        return BuildRecordingMp4Arguments(
            source.VideoPath,
            outputPath,
            source.SourceRect,
            selection,
            systemAudioPath,
            systemAudioStartOffset);
    }

    private static string BuildRecordingMp4Arguments(
        string videoPath,
        string outputPath,
        ScreenRect sourceRect,
        RecordingSaveSelection selection,
        string? systemAudioPath,
        TimeSpan systemAudioStartOffset)
    {
        return BuildMp4Arguments(
            videoPath,
            outputPath,
            sourceRect,
            selection,
            systemAudioPath,
            systemAudioStartOffset);
    }

    // 시스템 오디오 유무와 관계없이 확정 배속을 녹화 영상 인코딩에 적용합니다.
    private static string BuildMp4Arguments(
        string videoPath,
        string outputPath,
        ScreenRect sourceRect,
        RecordingSaveSelection selection,
        string? systemAudioPath,
        TimeSpan systemAudioStartOffset)
    {
        var includeSystemAudio = selection.Mp4Quality.IncludeSystemAudio
            && !string.IsNullOrWhiteSpace(systemAudioPath);

        if (!includeSystemAudio)
        {
            return FfmpegCommandBuilder.BuildMp4FromEncodedInputArgs(
                videoPath,
                outputPath,
                sourceRect,
                selection.Mp4Quality,
                selection.TrimRange,
                playbackSpeed: selection.PlaybackSpeed);
        }

        return FfmpegCommandBuilder.BuildMp4FromEncodedInputArgs(
            videoPath,
            outputPath,
            sourceRect,
            selection.Mp4Quality,
            selection.TrimRange,
            playbackSpeed: selection.PlaybackSpeed,
            systemAudioPath: systemAudioPath,
            systemAudioStartOffset: systemAudioStartOffset);
    }

    private static RecordingSaveProgressWindow ShowSaveProgressWindow()
    {
        var progressWindow = new RecordingSaveProgressWindow();
        progressWindow.Activate();
        return progressWindow;
    }

    private static void CloseSaveProgressWindow(RecordingSaveProgressWindow? progressWindow)
    {
        progressWindow?.Close();
    }

    private void CloseRecordingOverlay()
    {
        _recordingOverlay?.Close();
        _recordingOverlay = null;
    }

    private void EnableRecordingEscapeStop()
    {
        _escapeStopHook ??= new RecordingEscapeStopHook(TryStopRecordingFromEscape);
    }

    private void DisableRecordingEscapeStop()
    {
        _escapeStopHook?.Dispose();
        _escapeStopHook = null;
    }

    // 준비 중에는 후보 검사를 취소하고 녹화 중에는 기존 중지 절차를 한 번만 예약합니다.
    private bool TryStopRecordingFromEscape()
    {
        if (_recordingPreparation is { } preparation)
        {
            if (_isEscapeStopQueued) return true;
            _isEscapeStopQueued = true;
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                if (ReferenceEquals(_recordingPreparation, preparation)) preparation.Cancel();
            })) _isEscapeStopQueued = false;
            return _isEscapeStopQueued;
        }
        if (_recordingSession is null || _isBusy || _isEscapeStopQueued)
        {
            return false;
        }

        _isEscapeStopQueued = true;
        var queued = DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await StopRecordingAsync();
            }
            finally
            {
                _isEscapeStopQueued = false;
            }
        });

        if (!queued)
        {
            _isEscapeStopQueued = false;
        }

        return queued;
    }

    private static void HideMainWindowForRecording(Window? mainWindow)
    {
        if (mainWindow is null)
        {
            return;
        }

        mainWindow.AppWindow.Hide();
    }

    private static void TryDeleteTempVideo(string videoPath)
    {
        try
        {
            AppServices.RecordingStore.DeleteIfExists(videoPath);
        }
        catch (Exception)
        {
            // 저장 실패 후 임시 파일 정리에 실패해도 원래 오류 메시지를 유지합니다.
        }
    }

    private static void DeletePreviewIfExists(string? previewPath)
    {
        if (string.IsNullOrWhiteSpace(previewPath))
        {
            return;
        }

        try
        {
            AppServices.RecordingStore.DeleteIfExists(previewPath);
        }
        catch (Exception)
        {
            // 저장 흐름의 주 오류를 유지하기 위해 미리보기 정리 실패는 무시합니다.
        }
    }

    private static void DeleteSystemAudioIfExists(string? systemAudioPath)
    {
        if (string.IsNullOrWhiteSpace(systemAudioPath))
        {
            return;
        }

        try
        {
            AppServices.RecordingStore.DeleteIfExists(systemAudioPath);
        }
        catch (Exception)
        {
            // 저장 흐름의 주 오류를 유지하기 위해 시스템 오디오 정리 실패는 무시합니다.
        }
    }

    private static void UpdateLastRecordingSaveDirectory(string outputPath)
    {
        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            AppServices.LastRecordingSaveDirectory = directory;
        }
    }

    private static bool CanOpenRecordingSaveFolder()
    {
        return !string.IsNullOrWhiteSpace(AppServices.LastRecordingSaveDirectory)
            && Directory.Exists(AppServices.LastRecordingSaveDirectory);
    }

    private void OpenRecordingSaveFolder(bool showMissingStatus)
    {
        if (!CanOpenRecordingSaveFolder())
        {
            if (showMissingStatus)
            {
                SetStatus("저장 폴더가 없습니다.");
                OpenSaveFolderButton.IsEnabled = false;
            }

            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = AppServices.LastRecordingSaveDirectory!,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            SetStatus($"저장은 완료됐지만 저장 폴더를 열 수 없습니다. {ex.Message}");
        }
    }

    // 녹화와 파일 작업 중에는 충돌할 수 있는 새 입력을 비활성화합니다.
    private void SetControls(bool isRecording, bool isBusy)
    {
        _isBusy = isBusy;

        var canStart = !isBusy && !isRecording && AppServices.FfmpegPath is not null;
        AreaRecordingButton.IsEnabled = canStart;
        UnitRegionRecordingButton.IsEnabled = canStart;
        FullScreenRecordingButton.IsEnabled = canStart;
        MonitorRecordingButton.IsEnabled = canStart && _isMonitorListAvailable && RecordingMonitorComboBox.SelectedItem is not null;
        RecordingMonitorComboBox.IsEnabled = canStart && _isMonitorListAvailable;
        OpenExistingVideoEditButton.IsEnabled = canStart;
        OpenVideoEditorButton.IsEnabled = canStart;
        OpenSaveFolderButton.IsEnabled = !isBusy && CanOpenRecordingSaveFolder();
    }

    private void SetStatus(string message)
    {
        RecordingStatusText.Text = message;
    }

    private sealed class RecordingEscapeStopHook : IDisposable
    {
        private const int HcAction = 0;
        private const int VkEscape = 0x1B;
        private const int WhKeyboardLl = 13;
        private const nint WmKeyDown = 0x0100;
        private const nint WmSysKeyDown = 0x0104;

        private readonly HookProc _hookProc;
        private readonly Func<bool> _onEscapePressed;
        private nint _hookHandle;

        public RecordingEscapeStopHook(Func<bool> onEscapePressed)
        {
            _onEscapePressed = onEscapePressed;
            _hookProc = HookCallback;

            var moduleHandle = GetModuleHandle(null);
            _hookHandle = SetWindowsHookEx(WhKeyboardLl, _hookProc, moduleHandle, 0);
            if (_hookHandle == nint.Zero)
            {
                throw new InvalidOperationException($"Esc 녹화 중지 훅을 등록하지 못했습니다. Win32 오류: {Marshal.GetLastWin32Error()}");
            }
        }

        public void Dispose()
        {
            if (_hookHandle != nint.Zero)
            {
                UnhookWindowsHookEx(_hookHandle);
                _hookHandle = nint.Zero;
            }
        }

        private nint HookCallback(int nCode, nint wParam, nint lParam)
        {
            if (nCode == HcAction && (wParam == WmKeyDown || wParam == WmSysKeyDown))
            {
                var virtualKey = Marshal.ReadInt32(lParam);
                if (virtualKey == VkEscape && _onEscapePressed())
                {
                    return 1;
                }
            }

            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        private delegate nint HookProc(int nCode, nint wParam, nint lParam);

        [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
        private static extern nint SetWindowsHookEx(int idHook, HookProc hookProc, nint moduleHandle, uint threadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(nint hookHandle);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern nint CallNextHookEx(nint hookHandle, int nCode, nint wParam, nint lParam);

        [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", SetLastError = true)]
        private static extern nint GetModuleHandle(string? moduleName);
    }

}

internal sealed record PreparedRecordingSave(
    string OutputPath,
    RecordingSaveSelection Selection,
    int SourceFrameRate,
    TimeSpan ActualDuration,
    string FfmpegArguments,
    string? PreviewPath);
