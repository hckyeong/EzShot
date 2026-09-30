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

    public RecordingPage()
    {
        InitializeComponent();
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

    private async Task StartRecordingAsync(ScreenRect rect, string modeName)
    {
        var recorder = AppServices.CreateScreenRecorder();
        if (recorder is null)
        {
            throw new InvalidOperationException("FFmpeg 실행 파일을 찾을 수 없습니다.");
        }

        var videoPath = AppServices.RecordingStore.CreateEncodedVideoPath();
        WasapiLoopbackRecordingSession? systemAudioSession = null;

        try
        {
            var encodingOptions = await AppServices.CreateRealtimeEncodingOptionsAsync(
                rect,
                AppServices.CurrentSettings.RecordingFrameRate,
                CancellationToken.None);

            EnableRecordingEscapeStop();

            _recordingOverlay = new RecordingOverlayWindow(rect);
            _recordingOverlay.ShowOverlay();

            if (AppServices.CurrentSettings.IncludeSystemAudio)
            {
                systemAudioSession = await StartSystemAudioRecordingAsync(CancellationToken.None);
            }

            _recordingSession = recorder.StartEncodedVideoRecording(
                videoPath,
                rect,
                encodingOptions,
                drawMouse: true);
            _systemAudioSession = systemAudioSession;
            systemAudioSession = null;

            SetStatus($"{modeName} 중입니다. 중지하면 저장 옵션을 선택합니다.");
            SetControls(isRecording: true, isBusy: false);
        }
        catch
        {
            if (_recordingSession is not null)
            {
                await _recordingSession.DisposeAsync();
                _recordingSession = null;
            }

            await StopSystemAudioRecordingBestEffortAsync(systemAudioSession);
            DeleteSystemAudioIfExists(systemAudioSession?.WavPath);
            DisableRecordingEscapeStop();
            CloseRecordingOverlay();
            AppServices.RecordingStore.DeleteIfExists(videoPath);
            throw;
        }
    }

    private void HideCaptureHistoryForRecording()
    {
        if (CaptureHistoryDialog.HideForCaptureOrRecording())
        {
            _shouldRestoreCaptureHistoryAfterRecording = true;
        }
    }

    private void RestoreCaptureHistoryAfterRecording()
    {
        if (!_shouldRestoreCaptureHistoryAfterRecording)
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
        VideoEditorWindow.RestoreAfterRecording();
        if (!_shouldRestoreImageEditorAfterRecording)
        {
            return;
        }

        ImageEditorWindow.RestoreAfterCaptureOrRecording();
        _shouldRestoreImageEditorAfterRecording = false;
    }

    private void RestoreMainWindowAfterRecording()
    {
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

    // 정상 녹화와 오디오를 등록한 뒤 임시 파일을 정리하고 빈 타임라인에는 첫 캡처를 배치합니다.
    private async Task StopRecordingAsync()
    {
        if (_isBusy || _recordingSession is null)
        {
            return;
        }

        var session = _recordingSession;
        _recordingSession = null;
        var systemAudioSession = _systemAudioSession;
        _systemAudioSession = null;
        var systemAudioPath = systemAudioSession?.WavPath;
        var systemAudioStartOffset = systemAudioSession is null
            ? TimeSpan.Zero
            : systemAudioSession.StartedAtUtc - session.StartedAtUtc;

        DisableRecordingEscapeStop();
        CloseRecordingOverlay();
        SetControls(isRecording: true, isBusy: true);
        SetStatus("녹화를 중지하는 중입니다.");

        try
        {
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
            await VideoEditorWindow.ShowAsync(asset.Id, insertIntoEmptyTimeline: true);
            SetStatus("영상 목록에 보관했습니다. 영상 편집창에서 편집할 수 있습니다.");
        }
        catch (Exception ex)
        {
            await StopSystemAudioRecordingBestEffortAsync(systemAudioSession);
            SetStatus($"녹화 등록을 완료하지 못했습니다. 원본은 삭제하지 않았습니다. {ex.Message}");
        }
        finally
        {
            await session.DisposeAsync();
            _isEscapeStopQueued = false;
            SetControls(isRecording: false, isBusy: false);
            RestoreCaptureHistoryAfterRecording();
            RestoreImageEditorAfterRecording();
            RestoreMainWindowAfterRecording();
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

    private bool TryStopRecordingFromEscape()
    {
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
