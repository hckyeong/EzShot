using EzShot.App.Services;
using EzShot.Core.Capture;
using EzShot.Core.Display;
using EzShot.Core.History;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace EzShot.App.Views;

public sealed partial class CapturePage : Page
{
    private bool _openHistoryAfterCapture;
    private bool _isCaptureBusy;
    private bool _shouldRestoreImageEditorAfterCapture;
    // [상세 진단 UI 복원] 마지막 진단 보관 필드와 표시 선택 필드를 다시 활성화합니다.
    // private static ScrollCaptureDiagnosticSnapshot? _lastScrollDiagnostics;
    private static ScrollCaptureDiagnosticSession? _activeScrollDiagnostics;
    // private static bool _showScrollDiagnostics;
    private ScreenshotHistoryItem? _scrollResultItem;

    // 캡처 화면을 구성하며 사용자 요청으로 상세 진단 UI 연결은 주석으로 보관합니다.
    public CapturePage()
    {
        InitializeComponent();
        // [상세 진단 UI 복원] XAML 복원 후 토글 상태와 이벤트 연결 및 아래 표시 호출을 활성화합니다.
        // ScrollDiagnosticToggleSwitch.IsOn = _showScrollDiagnostics;
        // ScrollDiagnosticToggleSwitch.Toggled += ScrollDiagnosticToggleSwitch_Toggled;
        LoadMonitorList();
        // UpdateScrollDiagnosticDisplay();
    }

    private async void AreaCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteDirectCaptureAsync(restoreMainWindowAfterCapture: true);
    }

    private async void UnitRegionCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteUnitRegionCaptureAsync(restoreMainWindowAfterCapture: true);
    }

    private async void FixedRectangleCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteRegionCaptureAsync(restoreMainWindowAfterCapture: true);
    }

    private async void FullScreenCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteFullScreenCaptureAsync(restoreMainWindowAfterCapture: true);
    }

    private async void ScrollCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteScrollCaptureAsync(restoreMainWindowAfterCapture: true);
    }

    private async void MonitorCaptureButton_Click(object sender, RoutedEventArgs e)
    {
        await ExecuteMonitorCaptureAsync(restoreMainWindowAfterCapture: true);
    }

    public Task ExecuteDirectCaptureAsync()
    {
        return ExecuteDirectCaptureAsync(restoreMainWindowAfterCapture: false);
    }

    private Task ExecuteDirectCaptureAsync(bool restoreMainWindowAfterCapture)
    {
        return RunCaptureAsync(async () =>
        {
            var selection = await SelectCaptureRegionAsync();
            if (selection is null)
            {
                SetStatus("직접 지정이 취소되었습니다.");
                return;
            }

            AppServices.LastCaptureRect = selection.SelectedRect;
            await CaptureAndStoreSnapshotSelectionAsync("직접 지정", selection);
        }, restoreMainWindowAfterCapture: restoreMainWindowAfterCapture);
    }

    public Task ExecuteRegionCaptureAsync()
    {
        return ExecuteRegionCaptureAsync(restoreMainWindowAfterCapture: false);
    }

    private Task ExecuteRegionCaptureAsync(bool restoreMainWindowAfterCapture)
    {
        return RunCaptureAsync(async () =>
        {
            var selection = await SelectCaptureRegionAsync(AppServices.LastCaptureRect);
            if (selection is null)
            {
                SetStatus("영역 캡처가 취소되었습니다.");
                return;
            }

            AppServices.LastCaptureRect = selection.SelectedRect;
            await CaptureAndStoreSnapshotSelectionAsync("영역 캡처", selection);
        }, restoreMainWindowAfterCapture: restoreMainWindowAfterCapture);
    }

    public Task ExecuteUnitRegionCaptureAsync()
    {
        return ExecuteUnitRegionCaptureAsync(restoreMainWindowAfterCapture: false);
    }

    private Task ExecuteUnitRegionCaptureAsync(bool restoreMainWindowAfterCapture)
    {
        return RunCaptureAsync(async () =>
        {
            SetStatus("캡처할 단위영역을 선택하세요.");

            var candidate = await UnitRegionSelectionService.SelectAsync();
            if (candidate is null)
            {
                SetStatus("단위영역 캡처가 취소되었습니다.");
                return;
            }

            AppServices.LastCaptureRect = candidate.Bounds;
            await CaptureAndStoreAsync("단위영역 캡처", candidate.Bounds);
        }, restoreMainWindowAfterCapture: restoreMainWindowAfterCapture);
    }

    public Task ExecuteScrollCaptureAsync()
    {
        return ExecuteScrollCaptureAsync(restoreMainWindowAfterCapture: false);
    }

    // 안내창 없이 단위영역을 자동 캡처하고 수집 중단과 추정 연결을 구분해 기록합니다.
    private async Task ExecuteScrollCaptureAsync(bool restoreMainWindowAfterCapture)
    {
        if (_isCaptureBusy || _activeScrollDiagnostics is not null)
        {
            SetStatus("캡처가 이미 진행 중입니다.");
            return;
        }

        var assembly = typeof(CapturePage).Assembly;
        var diagnostics = new ScrollCaptureDiagnosticSession(
            $"{assembly.GetName().Version} · {assembly.ManifestModule.ModuleVersionId:D}");
        _activeScrollDiagnostics = diagnostics;
        _scrollResultItem = null;
        try
        {
            await RunCaptureAsync(async () =>
            {
                diagnostics.EnterStage(ScrollCaptureStage.Selecting, "단위영역 탐색 시작");
                SetStatus("기존 단위영역 테두리가 표시되면 클릭하세요. Esc로 취소");
                var selection = await UnitRegionSelectionService.SelectWithTargetAsync(diagnostics);
                if (selection is null)
                {
                    diagnostics.Cancel();
                    SetStatus("스크롤 캡처가 취소되었습니다.");
                    return;
                }

                diagnostics.SetTarget(selection.Candidate.Bounds, selection.WindowHandle,
                    selection.RootWindowHandle, selection.WindowProcessId, selection.RootProcessId,
                    selection.InputPoint.X, selection.InputPoint.Y);
                diagnostics.MarkStageSucceeded(ScrollCaptureStage.Confirming);
                diagnostics.EnterStage(ScrollCaptureStage.Preparing, "스크롤 촬영 준비");
                var options = new ScrollCaptureSessionOptions
                {
                    SessionId = diagnostics.SessionId,
                    Diagnostics = diagnostics
                };
                BrowserScrollCaptureResult result;
                try
                {
                    result = await AppServices.BrowserScrollCapture.CaptureAsync(selection, options);
                }
                catch (OperationCanceledException)
                {
                    diagnostics.Cancel();
                    throw;
                }
                diagnostics.EnterStage(ScrollCaptureStage.Stitching, "PNG 기록 추가");
                diagnostics.RecordMeasurement("PNG 생성", "완료");
                if (result.IsPartial) diagnostics.MarkPartialResult();
                var captureName = result.IsTruncated
                    ? $"스크롤 부분 캡처 · {(result.FrameCount == 1 ? "첫 화면만" : $"{result.FrameCount}개 화면")} · {result.StopReason}"
                    : "스크롤 캡처";
                if (result.HasEstimatedJoins)
                    captureName += $" · 추정 연결 포함 · {result.EstimatedJoinCount}개 이음새";
                _scrollResultItem = await AddHistoryAsync(captureName, result.PngBytes);
            }, restoreMainWindowAfterCapture: restoreMainWindowAfterCapture, scrollDiagnostics: diagnostics);
        }
        catch (Exception exception)
        {
            diagnostics.Fail("SC-UNKNOWN", exception);
        }
        finally
        {
            _isCaptureBusy = false;
            SetButtonsEnabled(true);
            var snapshot = diagnostics.GetSnapshot();
            if (!snapshot.IsFailure && !snapshot.IsCanceled)
            {
                diagnostics.Complete();
            }
            // [상세 진단 UI 복원] 마지막 진단 저장과 아래 표시·자동 노출 호출을 활성화합니다.
            // _lastScrollDiagnostics = diagnostics.GetSnapshot();
            _activeScrollDiagnostics = null;
            _scrollResultItem = null;
            // UpdateScrollDiagnosticDisplay();
            // RevealScrollDiagnosticIfNeeded(diagnostics);
        }
    }

    public Task ExecuteFullScreenCaptureAsync()
    {
        return ExecuteFullScreenCaptureAsync(restoreMainWindowAfterCapture: false);
    }

    private Task ExecuteFullScreenCaptureAsync(bool restoreMainWindowAfterCapture)
    {
        return RunCaptureAsync(() =>
        {
            var pngBytes = AppServices.ScreenshotCapture.CaptureFullScreenPng();
            return AddHistoryAsync("전체 화면 캡처", pngBytes);
        }, hideMainWindowBeforeAction: true, restoreMainWindowAfterCapture: restoreMainWindowAfterCapture);
    }

    public Task ExecuteMonitorCaptureAsync()
    {
        return ExecuteMonitorCaptureAsync(restoreMainWindowAfterCapture: false);
    }

    private Task ExecuteMonitorCaptureAsync(bool restoreMainWindowAfterCapture)
    {
        return RunCaptureAsync(async () =>
        {
            if (CaptureMonitorComboBox.SelectedItem is not DisplayMonitor monitor)
            {
                SetStatus("캡처할 모니터를 선택하세요.");
                return;
            }

            await CaptureAndStoreAsync("선택 모니터 캡처", monitor.Bounds);
        }, hideMainWindowBeforeAction: true, restoreMainWindowAfterCapture: restoreMainWindowAfterCapture);
    }

    private async void OpenCaptureHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenHistoryDialogAsync();
    }

    public async Task OpenHistoryDialogAsync()
    {
        try
        {
            await CaptureHistoryDialog.OpenOrActivateAsync();
        }
        catch (Exception ex)
        {
            SetStatus($"캡처 기록창을 열 수 없습니다. {ex.Message}");
        }
    }

    private void LoadMonitorList()
    {
        try
        {
            var monitors = AppServices.DisplayMonitors.GetMonitors();
            CaptureMonitorComboBox.ItemsSource = monitors;

            if (monitors.Count > 0)
            {
                CaptureMonitorComboBox.IsEnabled = true;
                MonitorCaptureButton.IsEnabled = true;
                CaptureMonitorComboBox.SelectedIndex = 0;
                return;
            }

            CaptureMonitorComboBox.IsEnabled = false;
            MonitorCaptureButton.IsEnabled = false;
            SetStatus("검색된 모니터가 없습니다.");
        }
        catch (InvalidOperationException ex)
        {
            CaptureMonitorComboBox.ItemsSource = Array.Empty<DisplayMonitor>();
            CaptureMonitorComboBox.IsEnabled = false;
            MonitorCaptureButton.IsEnabled = false;
            SetStatus($"모니터 목록을 불러올 수 없습니다. {ex.Message}");
        }
    }

    private static async Task<CaptureSelectionResult?> SelectCaptureRegionAsync(ScreenRect? initialRect = null)
    {
        return await AreaSelectionService.SelectAsync(initialRect);
    }

    // 공통 캡처 수명을 유지하며 스크롤 세션의 첫 실패와 결과창 표시를 끝까지 확인합니다.
    private async Task RunCaptureAsync(Func<Task> captureAction, bool hideMainWindowBeforeAction = false,
        bool restoreMainWindowAfterCapture = false, ScrollCaptureDiagnosticSession? scrollDiagnostics = null)
    {
        if (_isCaptureBusy || (_activeScrollDiagnostics is not null
            && !ReferenceEquals(_activeScrollDiagnostics, scrollDiagnostics)))
        {
            SetStatus("캡처가 이미 진행 중입니다.");
            return;
        }

        _isCaptureBusy = true;
        SetButtonsEnabled(false);
        SetStatus("캡처 준비 중입니다.");
        _openHistoryAfterCapture = false;

        MainWindowVisibilityState? mainWindowState = null;
        var shouldOpenHistory = false;
        var shouldRestoreHistory = false;

        try
        {
            try
            {
                scrollDiagnostics?.EnterStage(ScrollCaptureStage.Selecting, "기존 캡처 창 숨김");
                mainWindowState = MainWindowVisibilityState.Capture(AppServices.MainWindow,
                    restoreWhenHidden: restoreMainWindowAfterCapture);
                shouldRestoreHistory = CaptureHistoryDialog.HideForCaptureOrRecording();
                HideImageEditorForCapture();
                if (hideMainWindowBeforeAction)
                {
                    await AreaSelectionService.HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);
                }

                await captureAction();
            }
            catch (Exception ex)
            {
                if (scrollDiagnostics is not null)
                {
                    if (ex is OperationCanceledException) scrollDiagnostics.Cancel();
                    else scrollDiagnostics.Fail(
                        scrollDiagnostics.GetSnapshot().Stage == ScrollCaptureStage.Stitching ? "SC-RESULT" : "SC-UNKNOWN", ex);
                }
                SetStatus(scrollDiagnostics is not null && ex is OperationCanceledException
                    && !scrollDiagnostics.GetSnapshot().IsFailure
                    ? "스크롤 캡처가 취소되었습니다."
                    : $"캡처에 실패했습니다. {ex.Message}");
            }
            finally
            {
                SetButtonsEnabled(true);

                if (_openHistoryAfterCapture)
                {
                    _openHistoryAfterCapture = false;
                    shouldOpenHistory = true;
                }
            }
        }
        finally
        {
            _isCaptureBusy = false;
        }

        if (scrollDiagnostics is not null)
        {
            await FinishScrollCaptureWindowsAsync(scrollDiagnostics, mainWindowState, shouldOpenHistory, shouldRestoreHistory);
            return;
        }

        mainWindowState?.RestoreIfNeeded();

        if (shouldOpenHistory)
        {
            _ = OpenHistoryDialogAsync();
        }
        else if (shouldRestoreHistory)
        {
            CaptureHistoryDialog.RestoreAfterCaptureOrRecording();
        }

        RestoreImageEditorAfterCapture();
    }

    // 결과창 표시를 기다리고 복원 오류를 최초 캡처 실패와 별도로 보존합니다.
    private async Task FinishScrollCaptureWindowsAsync(ScrollCaptureDiagnosticSession diagnostics,
        MainWindowVisibilityState? mainWindowState, bool shouldOpenHistory, bool shouldRestoreHistory)
    {
        if (mainWindowState is not null) TryRestoreScrollCaptureWindow(mainWindowState.RestoreIfNeeded, diagnostics);
        if (shouldOpenHistory)
        {
            diagnostics.EnterStage(ScrollCaptureStage.Stitching, "PNG 결과창 표시");
            try
            {
                if (_scrollResultItem is null)
                    throw new InvalidOperationException("표시할 스크롤 캡처 기록을 확인하지 못했습니다.");
                if (!await CaptureHistoryDialog.OpenAndConfirmImageAsync(_scrollResultItem))
                {
                    diagnostics.Cancel();
                    SetStatus("PNG는 기록에 추가되었으며 결과 이미지 전환은 취소되었습니다.");
                }
                else
                {
                    diagnostics.MarkStageSucceeded(ScrollCaptureStage.Stitching);
                }
            }
            catch (Exception exception)
            {
                diagnostics.Fail("SC-RESULT", exception,
                    "PNG는 생성되었지만 캡처 결과창을 표시하지 못했습니다.",
                    "기록 보기에서 생성한 이미지를 확인해 주세요.");
            }
        }
        else if (shouldRestoreHistory)
        {
            TryRestoreScrollCaptureWindow(CaptureHistoryDialog.RestoreAfterCaptureOrRecording, diagnostics);
        }
        TryRestoreScrollCaptureWindow(RestoreImageEditorAfterCapture, diagnostics);
    }

    // 창 복원 실패가 기존 오류를 덮거나 다른 창의 정리를 막지 않도록 분리합니다.
    private static void TryRestoreScrollCaptureWindow(Action restore, ScrollCaptureDiagnosticSession diagnostics)
    {
        try
        {
            restore();
        }
        catch (Exception exception)
        {
            diagnostics.AddCleanupFailure(exception);
        }
    }

    /* [상세 진단 UI 복원] XAML·필드·호출부와 함께 이 메서드 블록의 주석을 해제합니다.
    // 사용자가 토글을 켰을 때만 보관된 마지막 진단을 표시하고 끄면 상세 영역을 숨깁니다.
    private void UpdateScrollDiagnosticDisplay()
    {
        var snapshot = _lastScrollDiagnostics;
        var showDetails = _showScrollDiagnostics && snapshot is not null;
        ScrollDiagnosticInfoBar.IsOpen = showDetails;
        ScrollDiagnosticInfoBar.Visibility = showDetails ? Visibility.Visible : Visibility.Collapsed;
        ScrollDiagnosticCopyStatusText.Text = string.Empty;
        if (!showDetails || snapshot is null)
        {
            ScrollDiagnosticInfoBar.Message = string.Empty;
            ScrollDiagnosticDetailsText.Text = string.Empty;
            return;
        }
        ScrollDiagnosticInfoBar.Severity = snapshot.IsFailure ? InfoBarSeverity.Error
            : snapshot.IsPartial || snapshot.CleanupFailures.Length > 0 ? InfoBarSeverity.Warning
            : snapshot.IsCompleted ? InfoBarSeverity.Success : InfoBarSeverity.Informational;
        ScrollDiagnosticInfoBar.Message = ScrollCaptureDiagnosticFormatter.FormatSummary(snapshot);
        ScrollDiagnosticDetailsText.Text = ScrollCaptureDiagnosticFormatter.FormatDetails(snapshot);
    }

    // 앱 실행 중 토글 선택을 유지하고 마지막 캡처의 상세 메시지를 즉시 갱신합니다.
    private void ScrollDiagnosticToggleSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        _showScrollDiagnostics = ScrollDiagnosticToggleSwitch.IsOn;
        UpdateScrollDiagnosticDisplay();
    }

    // 상세 메시지를 켠 경우에만 실패 진단을 위해 캡처 화면을 노출합니다.
    private void RevealScrollDiagnosticIfNeeded(ScrollCaptureDiagnosticSession diagnostics)
    {
        if (!_showScrollDiagnostics) return;
        var snapshot = diagnostics.GetSnapshot();
        if (!snapshot.IsFailure && snapshot.CleanupFailures.Length == 0
            && !(snapshot.IsCanceled && snapshot.SelectionUnavailableReason is not null)) return;
        try
        {
            if (AppServices.MainWindow is MainWindow mainWindow) mainWindow.ShowCapturePage();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_showScrollDiagnostics && ScrollDiagnosticInfoBar.IsOpen && ScrollDiagnosticInfoBar.IsLoaded)
                    ScrollDiagnosticInfoBar.StartBringIntoView();
            });
        }
        catch (Exception exception)
        {
            diagnostics.AddCleanupFailure(exception);
            _lastScrollDiagnostics = diagnostics.GetSnapshot();
            UpdateScrollDiagnosticDisplay();
        }
    }

    // 사용자가 요청한 마지막 진단 텍스트만 클립보드로 복사하고 복사 결과를 따로 안내합니다.
    private void CopyScrollDiagnosticButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lastScrollDiagnostics is not { } snapshot) return;
        try
        {
            var package = new DataPackage();
            package.SetText(ScrollCaptureDiagnosticFormatter.FormatDetails(snapshot));
            Clipboard.SetContent(package);
            Clipboard.Flush();
            ScrollDiagnosticCopyStatusText.Text = "진단 내용을 복사했습니다.";
        }
        catch (Exception)
        {
            ScrollDiagnosticCopyStatusText.Text = "복사하지 못했습니다. 상세 진단의 텍스트를 선택해 복사해 주세요.";
        }
    }

    */

    private Task CaptureAndStoreAsync(string captureMode, ScreenRect rect)
    {
        var pngBytes = AppServices.ScreenshotCapture.CaptureRegionPng(rect);
        return AddHistoryAsync(captureMode, pngBytes);
    }

    private Task CaptureAndStoreSnapshotSelectionAsync(string captureMode, CaptureSelectionResult selection)
    {
        var pngBytes = AppServices.ScreenshotCapture.CropRegionFromSnapshotPng(
            selection.SnapshotPng,
            selection.SnapshotBounds,
            selection.SelectedRect);
        return AddHistoryAsync(captureMode, pngBytes);
    }

    // 생성한 PNG를 한 번 기록하고 표시 완료 확인에 사용할 동일 기록을 반환합니다.
    private async Task<ScreenshotHistoryItem> AddHistoryAsync(string captureMode, byte[] pngBytes)
    {
        var clipboardCopied = await AppServices.Clipboard.CopyPngAsync(pngBytes);
        var item = ScreenshotHistoryItem.Create(captureMode, pngBytes, clipboardCopied, DateTimeOffset.Now);
        AppServices.History.Add(item);

        var status = clipboardCopied
            ? $"{captureMode} 완료: 클립보드에 복사되었습니다."
            : $"{captureMode} 완료: 클립보드 복사에는 실패했지만 기록에 저장되었습니다.";
        SetStatus(status);
        _openHistoryAfterCapture = true;
        return item;
    }

    private void SetButtonsEnabled(bool isEnabled)
    {
        AreaCaptureButton.IsEnabled = isEnabled;
        UnitRegionCaptureButton.IsEnabled = isEnabled;
        FixedRectangleCaptureButton.IsEnabled = isEnabled;
        ScrollCaptureButton.IsEnabled = isEnabled;
        FullScreenCaptureButton.IsEnabled = isEnabled;
        MonitorCaptureButton.IsEnabled = isEnabled && CaptureMonitorComboBox.SelectedItem is not null;
        OpenCaptureHistoryButton.IsEnabled = isEnabled;
    }

    private void SetStatus(string message)
    {
        CaptureStatusText.Text = message;
    }

    private void HideImageEditorForCapture()
    {
        var wasHidden = ImageEditorWindow.HideForCaptureOrRecording();
        if (wasHidden)
        {
            _shouldRestoreImageEditorAfterCapture = true;
        }
    }

    private void RestoreImageEditorAfterCapture()
    {
        if (!_shouldRestoreImageEditorAfterCapture)
        {
            return;
        }

        ImageEditorWindow.RestoreAfterCaptureOrRecording();
        _shouldRestoreImageEditorAfterCapture = false;
    }
}
