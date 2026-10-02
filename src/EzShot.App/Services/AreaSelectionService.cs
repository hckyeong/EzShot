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

    // 메인 창을 숨기고 데스크톱 합성 반영까지 기다립니다.
    public static async Task HideMainWindowForAreaSelectionAsync(Window? mainWindow)
    {
        if (mainWindow is null)
        {
            return;
        }

        mainWindow.AppWindow.Hide();
        await WaitForWindowToBecomeHiddenAsync(WindowNative.GetWindowHandle(mainWindow));
        await WaitForDesktopCompositionToSettleAsync();
    }

    // 선택 창의 숨김 또는 파괴를 확인한 뒤 합성 잔상이 사라질 때까지 기다립니다.
    internal static async Task WaitForSelectionOverlayToDisappearAsync(nint hwnd)
    {
        await WaitForWindowToBecomeHiddenAsync(hwnd);
        await WaitForDesktopCompositionToSettleAsync();
    }

    // 창 핸들의 파괴 또는 숨김 상태를 제한 시간 동안 확인합니다.
    private static async Task WaitForWindowToBecomeHiddenAsync(nint hwnd)
    {
        var maxAttempts = HideStateMaxWaitMilliseconds / HideStatePollIntervalMilliseconds;

        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            if (!IsWindow(hwnd) || !IsWindowVisible(hwnd))
            {
                return;
            }

            await Task.Delay(HideStatePollIntervalMilliseconds);
        }

        if (IsWindow(hwnd) && IsWindowVisible(hwnd))
        {
            throw new TimeoutException("창이 제한 시간 안에 숨겨지거나 닫히지 않았습니다.");
        }
    }

    private static async Task WaitForDesktopCompositionToSettleAsync()
    {
        FlushDesktopComposition();
        await Task.Delay(CompositionSettleDelayMilliseconds);
        FlushDesktopComposition();
    }

    // 데스크톱 합성 반영을 요청하고 실패하면 오류를 전달합니다.
    private static void FlushDesktopComposition()
    {
        var result = DwmFlush();
        if (result != 0)
        {
            var hresult = unchecked((uint)result);
            throw new InvalidOperationException(
                $"데스크톱 합성 반영에 실패했습니다. HRESULT: 0x{hresult:X8}");
        }
    }

    // 지정한 핸들이 현재 유효한 창인지 확인합니다.
    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmFlush();
}
