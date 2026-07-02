using System.Runtime.InteropServices;
using EzShot.App.Overlays;
using EzShot.Core.Capture;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace EzShot.App.Services;

public static class AreaSelectionService
{
    private const int HideStatePollIntervalMilliseconds = 16;
    private const int HideStateMaxWaitMilliseconds = 2000;
    private const int CompositionSettleDelayMilliseconds = 150;

    public static async Task<CaptureSelectionResult?> SelectAsync(ScreenRect? initialRect = null)
    {
        var shouldHideMainWindow = IsMainWindowVisible(AppServices.MainWindow);
        if (shouldHideMainWindow)
        {
            await HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);
        }

        var snapshotBounds = AppServices.ScreenshotCapture.GetVirtualScreenBounds();
        var desktopSnapshotPng = AppServices.ScreenshotCapture.CaptureRegionPng(snapshotBounds);
        await ShellFlyoutDismissalService.DismissIfForegroundShellFlyoutAsync();
        var overlay = new CaptureOverlayWindow(snapshotBounds, desktopSnapshotPng, initialRect);
        return await overlay.SelectAsync();
    }

    private static bool IsMainWindowVisible(Window? mainWindow)
    {
        if (mainWindow is null)
        {
            return false;
        }

        var hwnd = WindowNative.GetWindowHandle(mainWindow);
        return IsWindowVisible(hwnd);
    }

    public static async Task HideMainWindowForAreaSelectionAsync(Window? mainWindow)
    {
        if (mainWindow is null)
        {
            return;
        }

        mainWindow.AppWindow.Hide();
        await WaitForWindowToBecomeHiddenAsync(mainWindow);
        await WaitForDesktopCompositionToSettleAsync();
    }

    private static async Task WaitForWindowToBecomeHiddenAsync(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        var maxAttempts = HideStateMaxWaitMilliseconds / HideStatePollIntervalMilliseconds;

        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            if (!IsWindowVisible(hwnd))
            {
                return;
            }

            await Task.Delay(HideStatePollIntervalMilliseconds);
        }

        if (IsWindowVisible(hwnd))
        {
            throw new TimeoutException("Main window did not finish hiding before area selection overlay creation.");
        }
    }

    private static async Task WaitForDesktopCompositionToSettleAsync()
    {
        FlushDesktopComposition();
        await Task.Delay(CompositionSettleDelayMilliseconds);
        FlushDesktopComposition();
    }

    private static void FlushDesktopComposition()
    {
        var result = DwmFlush();
        if (result != 0)
        {
            var hresult = unchecked((uint)result);
            throw new InvalidOperationException(
                $"Desktop composition flush failed before area selection overlay creation. HRESULT: 0x{hresult:X8}");
        }
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmFlush();
}
