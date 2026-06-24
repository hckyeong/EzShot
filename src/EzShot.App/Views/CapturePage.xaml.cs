using EzShot.App.Overlays;
using EzShot.App.Services;
using EzShot.Core.Capture;
using EzShot.Core.Display;
using EzShot.Core.History;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class CapturePage : Page
{
    private bool _openHistoryAfterCapture;
    private bool _isCaptureBusy;
    private bool _shouldRestoreImageEditorAfterCapture;

    public CapturePage()
    {
        InitializeComponent();
        LoadMonitorList();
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

    private async Task RunCaptureAsync(Func<Task> captureAction, bool hideMainWindowBeforeAction = false, bool restoreMainWindowAfterCapture = false)
    {
        if (_isCaptureBusy)
        {
            SetStatus("캡처가 이미 진행 중입니다.");
            return;
        }

        _isCaptureBusy = true;
        SetButtonsEnabled(false);
        SetStatus("캡처 준비 중입니다.");
        _openHistoryAfterCapture = false;

        var mainWindowState = MainWindowVisibilityState.Capture(AppServices.MainWindow, restoreWhenHidden: restoreMainWindowAfterCapture);
        var shouldOpenHistory = false;
        var shouldRestoreHistory = CaptureHistoryDialog.HideForCaptureOrRecording();
        HideImageEditorForCapture();

        try
        {
            try
            {
                if (hideMainWindowBeforeAction)
                {
                    await AreaSelectionService.HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);
                }

                await captureAction();
            }
            catch (Exception ex)
            {
                SetStatus($"캡처에 실패했습니다. {ex.Message}");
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

        mainWindowState.RestoreIfNeeded();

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

    private async Task AddHistoryAsync(string captureMode, byte[] pngBytes)
    {
        var clipboardCopied = await AppServices.Clipboard.CopyPngAsync(pngBytes);
        var item = ScreenshotHistoryItem.Create(captureMode, pngBytes, clipboardCopied, DateTimeOffset.Now);
        AppServices.History.Add(item);

        var status = clipboardCopied
            ? $"{captureMode} 완료: 클립보드에 복사되었습니다."
            : $"{captureMode} 완료: 클립보드 복사에는 실패했지만 기록에 저장되었습니다.";
        SetStatus(status);
        _openHistoryAfterCapture = true;
    }

    private void SetButtonsEnabled(bool isEnabled)
    {
        AreaCaptureButton.IsEnabled = isEnabled;
        UnitRegionCaptureButton.IsEnabled = isEnabled;
        FixedRectangleCaptureButton.IsEnabled = isEnabled;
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
