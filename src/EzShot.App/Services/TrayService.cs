using System.Drawing;
using System.Windows.Forms;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace EzShot.App.Services;

public sealed class TrayService : IDisposable
{
    private readonly Window _window;
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly Icon _icon;
    private readonly ContextMenuStrip _contextMenu;
    private readonly NotifyIcon _notifyIcon;
    private bool _disposed;
    private bool _isExitRequested;

    public TrayService(Window window)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _dispatcherQueue = window.DispatcherQueue;
        _icon = LoadTrayIcon();
        _contextMenu = BuildMenu();
        _notifyIcon = new NotifyIcon
        {
            Text = "EzShot",
            Icon = _icon,
            ContextMenuStrip = _contextMenu,
            Visible = true
        };

        _notifyIcon.DoubleClick += NotifyIcon_DoubleClick;
    }

    public bool IsExitRequested => _isExitRequested;

    public void HideWindow()
    {
        RunOnUiThread(() => _window.AppWindow.Hide());
    }

    public void ShowWindow()
    {
        RunOnUiThread(() =>
        {
            if (_window is MainWindow mainWindow)
            {
                mainWindow.ShowFromExternalActivation();
                return;
            }

            _window.AppWindow.Show(true);
            _window.Activate();
        });
    }

    private static Icon LoadTrayIcon()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(iconPath))
        {
            return new Icon(iconPath);
        }

        return (Icon)SystemIcons.Application.Clone();
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("열기", null, (_, _) => ShowWindow());
        menu.Items.Add("종료", null, (_, _) => RequestExit());
        return menu;
    }

    private void NotifyIcon_DoubleClick(object? sender, EventArgs e)
    {
        ShowWindow();
    }

    private void RequestExit()
    {
        RunOnUiThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            _isExitRequested = true;
            _notifyIcon.Visible = false;
            _window.Close();
        });
    }

    private void RunOnUiThread(DispatcherQueueHandler action)
    {
        if (_dispatcherQueue.HasThreadAccess)
        {
            action();
            return;
        }

        _dispatcherQueue.TryEnqueue(action);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.DoubleClick -= NotifyIcon_DoubleClick;
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip = null;
        _notifyIcon.Dispose();
        _contextMenu.Dispose();
        _icon.Dispose();
    }
}
