using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace EzShot.App.Services;

public sealed class MainWindowVisibilityState
{
    private readonly Window? _window;
    private readonly bool _shouldRestore;
    private readonly PointInt32 _position;

    private MainWindowVisibilityState(Window? window, bool shouldRestore, PointInt32 position)
    {
        _window = window;
        _shouldRestore = shouldRestore;
        _position = position;
    }

    public static MainWindowVisibilityState Capture(Window? window, bool restoreWhenHidden = false)
    {
        if (window is null)
        {
            return new MainWindowVisibilityState(null, shouldRestore: false, default);
        }

        var hwnd = WindowNative.GetWindowHandle(window);
        return new MainWindowVisibilityState(window, restoreWhenHidden || IsWindowVisible(hwnd), window.AppWindow.Position);
    }

    public void RestoreIfNeeded()
    {
        if (_window is null)
        {
            return;
        }

        if (!_shouldRestore)
        {
            return;
        }

        _window.AppWindow.Move(_position);
        _window.AppWindow.Show(true);
        _window.Activate();
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);
}
