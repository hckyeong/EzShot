using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;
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

    // 직접 창을 파괴하지 않고 종료 이벤트를 거쳐 진행 중 녹화의 정리를 기다립니다.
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
            RequestWindowClose(_window);
        });
    }

    // 현재 앱 창에 종료 메시지를 보내 AppWindow.Closing의 취소·대기 처리를 허용합니다.
    internal static void RequestWindowClose(Window window) =>
        SendMessage(WinRT.Interop.WindowNative.GetWindowHandle(window), 0x0010, nint.Zero, nint.Zero);

    // 사용자 입력을 바꾸지 않고 소유 창에만 종료 메시지를 전달합니다.
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);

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
