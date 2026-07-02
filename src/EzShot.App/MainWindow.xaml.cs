using EzShot.App.Services;
using EzShot.App.Views;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;
using WinRT.Interop;

namespace EzShot.App;

public sealed partial class MainWindow : Window
{
    private const int WmHotkey = 0x0312;

    private readonly HotkeyRegistrationManager _hotkeyRegistrationManager;
    private readonly SubclassProc _subclassProc;
    private readonly TrayService _trayService;
    private Type? _currentPageType;
    private nint _windowHandle;

    public MainWindow()
    {
        InitializeComponent();
        AppServices.MainWindow = this;
        _subclassProc = WindowSubclassProc;
        _hotkeyRegistrationManager = new HotkeyRegistrationManager(QueueHotkeyCommand);
        _windowHandle = WindowNative.GetWindowHandle(this);
        SetWindowSubclass(_windowHandle, _subclassProc, 1, nint.Zero);
        _trayService = new TrayService(this);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.Resize(WindowSizingPolicy.GetMainWindowSize(AppWindow));
        AppWindow.SetIcon(GetAppIconPath());
        AppWindow.Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;

        RootNavigation.SelectedItem = CaptureNavigationItem;
        NavigateToPage(typeof(CapturePage));
        RefreshGlobalHotkeys();
    }

    public IReadOnlyList<HotkeyRegistrationFailure> RefreshGlobalHotkeys()
    {
        if (_windowHandle == nint.Zero)
        {
            return Array.Empty<HotkeyRegistrationFailure>();
        }

        return _hotkeyRegistrationManager.RegisterAll(_windowHandle, AppServices.CurrentSettings);
    }

    public void ShowFromExternalActivation()
    {
        RestoreMainWindowForExternalActivation();
        AppWindow.Show(true);
        Activate();
        if (_windowHandle != nint.Zero)
        {
            SetForegroundWindow(_windowHandle);
        }
    }

    private void RestoreMainWindowForExternalActivation()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter
            && presenter.State == OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }
    }

    public void ShowCapturePage()
    {
        AppWindow.Show(true);
        Activate();
        RootNavigation.SelectedItem = CaptureNavigationItem;
        NavigateToPage(typeof(CapturePage));
    }

    private void RootNavigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item || item.Tag is not string tag)
        {
            return;
        }

        NavigateToPage(GetPageType(tag));
    }

    private static Type GetPageType(string tag)
    {
        return tag switch
        {
            "capture" => typeof(CapturePage),
            "recording" => typeof(RecordingPage),
            "settings" => typeof(SettingsPage),
            _ => typeof(CapturePage)
        };
    }

    private void NavigateToPage(Type pageType)
    {
        var navigationItem = GetNavigationItemForPage(pageType);
        if (!ReferenceEquals(RootNavigation.SelectedItem, navigationItem))
        {
            RootNavigation.SelectedItem = navigationItem;
        }

        if (_currentPageType == pageType)
        {
            return;
        }

        ContentFrame.Navigate(pageType);
        _currentPageType = pageType;
    }

    private NavigationViewItem GetNavigationItemForPage(Type pageType)
    {
        if (pageType == typeof(RecordingPage))
        {
            return RecordingNavigationItem;
        }

        if (pageType == typeof(SettingsPage))
        {
            return SettingsNavigationItem;
        }

        return CaptureNavigationItem;
    }

    private async Task ExecuteCommandAsync(AppCommandKind commandKind)
    {
        switch (commandKind)
        {
            case AppCommandKind.DirectCapture:
                await ExecuteCaptureCommandAsync(page => page.ExecuteDirectCaptureAsync());
                break;
            case AppCommandKind.RegionCapture:
                await ExecuteCaptureCommandAsync(page => page.ExecuteRegionCaptureAsync());
                break;
            case AppCommandKind.FullscreenCapture:
                await ExecuteCaptureCommandAsync(page => page.ExecuteFullScreenCaptureAsync());
                break;
            case AppCommandKind.MonitorCapture:
                await ExecuteCaptureCommandAsync(page => page.ExecuteMonitorCaptureAsync());
                break;
            case AppCommandKind.UnitRegionCapture:
                await ExecuteCaptureCommandAsync(page => page.ExecuteUnitRegionCaptureAsync());
                break;
            case AppCommandKind.AreaRecording:
                await ExecuteRecordingCommandAsync(page => page.StartAreaRecordingAsync());
                break;
            case AppCommandKind.UnitRegionRecording:
                await ExecuteRecordingCommandAsync(page => page.StartUnitRegionRecordingAsync());
                break;
            case AppCommandKind.MonitorRecording:
                await ExecuteRecordingCommandAsync(page => page.StartMonitorRecordingAsync());
                break;
            case AppCommandKind.CaptureHistory:
                await ExecuteCaptureCommandAsync(page => page.OpenHistoryDialogAsync());
                break;
            case AppCommandKind.ShowMainWindow:
                ShowFromExternalActivation();
                break;
        }
    }

    private async Task ExecuteHotkeyCommandAsync(AppCommandKind commandKind)
    {
        try
        {
            await ExecuteCommandAsync(commandKind);
        }
        catch (Exception)
        {
            // 전역 단축키 실행 예외가 UI 스레드 밖으로 전파되어 앱이 종료되지 않도록 막습니다.
        }
    }

    private async Task ExecuteCaptureCommandAsync(Func<CapturePage, Task> action)
    {
        NavigateToPage(typeof(CapturePage));
        if (ContentFrame.Content is CapturePage page)
        {
            await action(page);
        }
    }

    private async Task ExecuteRecordingCommandAsync(Func<RecordingPage, Task> action)
    {
        NavigateToPage(typeof(RecordingPage));
        if (ContentFrame.Content is RecordingPage page)
        {
            await action(page);
        }
    }

    private void QueueHotkeyCommand(AppCommandKind commandKind)
    {
        _ = DispatcherQueue.TryEnqueue(async () => await ExecuteHotkeyCommandAsync(commandKind));
    }

    private nint WindowSubclassProc(
        nint hwnd,
        uint message,
        nint wParam,
        nint lParam,
        nuint subclassId,
        nint refData)
    {
        if (message == WmHotkey
            && _hotkeyRegistrationManager.TryGetCommand(wParam.ToInt32(), out var commandKind))
        {
            QueueHotkeyCommand(commandKind);
            return nint.Zero;
        }

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private void MainWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_trayService.IsExitRequested)
        {
            return;
        }

        args.Cancel = true;
        _trayService.HideWindow();
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        AppWindow.Closing -= MainWindow_Closing;
        Closed -= MainWindow_Closed;
        _hotkeyRegistrationManager.Dispose();
        if (_windowHandle != nint.Zero)
        {
            RemoveWindowSubclass(_windowHandle, _subclassProc, 1);
            _windowHandle = nint.Zero;
        }

        AppServices.History.Clear();
        AppServices.MainWindow = null;
        _trayService.Dispose();
    }

    private static string GetAppIconPath()
    {
        return Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
    }

    private delegate nint SubclassProc(
        nint hwnd,
        uint message,
        nint wParam,
        nint lParam,
        nuint subclassId,
        nint refData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(
        nint hwnd,
        SubclassProc subclassProc,
        nuint subclassId,
        nint refData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(
        nint hwnd,
        SubclassProc subclassProc,
        nuint subclassId);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);
}
