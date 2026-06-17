using System.Runtime.InteropServices;
using EzShot.Core.Capture;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using WinRT.Interop;

namespace EzShot.App.Overlays;

public sealed partial class RecordingOverlayWindow : Window
{
    private const int GwlExStyle = -20;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const uint WmNchittest = 0x0084;
    private const nint HwndTopmost = -1;
    private const nint HtTransparent = -1;
    private const nint OverlaySubclassId = 1;
    private const nint WsExLayered = 0x00080000;
    private const nint WsExTransparent = 0x00000020;
    private const nint WsExToolWindow = 0x00000080;
    private const nint WsExNoActivate = 0x08000000;

    private readonly SubclassProc _subclassProc;
    private readonly nint _hwnd;
    private RectInt32 _overlayBounds;
    private ScreenRect _region;

    public RecordingOverlayWindow(ScreenRect rect)
    {
        InitializeComponent();

        _region = rect;
        _subclassProc = OverlaySubclassProc;
        _hwnd = WindowNative.GetWindowHandle(this);
        _overlayBounds = GetVirtualScreenBounds();

        ConfigureWindow();

        OverlayCanvas.Loaded += OverlayCanvas_Loaded;
        Closed += RecordingOverlayWindow_Closed;
    }

    public void SetRegion(ScreenRect rect)
    {
        _region = rect;

        if (OverlayCanvas.XamlRoot is null)
        {
            return;
        }

        ApplyRegion();
    }

    private void ApplyRegion()
    {
        _overlayBounds = GetVirtualScreenBounds();
        AppWindow.MoveAndResize(_overlayBounds);
        MoveToTopmost();

        var scale = GetRasterizationScale();
        Canvas.SetLeft(RecordingRectangle, (_region.X - _overlayBounds.X) / scale);
        Canvas.SetTop(RecordingRectangle, (_region.Y - _overlayBounds.Y) / scale);
        RecordingRectangle.Width = _region.Width / scale;
        RecordingRectangle.Height = _region.Height / scale;
    }

    private void ConfigureWindow()
    {
        ExtendsContentIntoTitleBar = true;

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsResizable = false;
        }

        AppWindow.IsShownInSwitchers = false;
        AppWindow.MoveAndResize(_overlayBounds);

        var currentStyle = GetExtendedWindowStyle(_hwnd);
        SetExtendedWindowStyle(_hwnd, currentStyle | WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate);

        if (!SetWindowSubclass(_hwnd, _subclassProc, OverlaySubclassId, 0))
        {
            throw new InvalidOperationException("녹화 영역 오버레이를 클릭 통과 창으로 설정하지 못했습니다.");
        }

        if (!SetWindowDisplayAffinity(_hwnd, WdaExcludeFromCapture))
        {
            throw new InvalidOperationException("녹화 영역 오버레이를 캡처 제외 창으로 설정하지 못했습니다.");
        }
    }

    private void OverlayCanvas_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyRegion();
    }

    private void RecordingOverlayWindow_Closed(object sender, WindowEventArgs args)
    {
        OverlayCanvas.Loaded -= OverlayCanvas_Loaded;
        Closed -= RecordingOverlayWindow_Closed;
        RemoveWindowSubclass(_hwnd, _subclassProc, OverlaySubclassId);
    }

    private nint OverlaySubclassProc(
        nint hwnd,
        uint message,
        nint wParam,
        nint lParam,
        nint subclassId,
        nint refData)
    {
        if (message == WmNchittest)
        {
            return HtTransparent;
        }

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private double GetRasterizationScale()
    {
        return OverlayCanvas.XamlRoot?.RasterizationScale ?? 1d;
    }

    private void MoveToTopmost()
    {
        SetWindowPos(
            _hwnd,
            HwndTopmost,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
    }

    private static RectInt32 GetVirtualScreenBounds()
    {
        return new RectInt32(
            GetSystemMetrics(SmXVirtualScreen),
            GetSystemMetrics(SmYVirtualScreen),
            GetSystemMetrics(SmCxVirtualScreen),
            GetSystemMetrics(SmCyVirtualScreen));
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private delegate nint SubclassProc(
        nint hwnd,
        uint message,
        nint wParam,
        nint lParam,
        nint subclassId,
        nint refData);

    private static nint GetExtendedWindowStyle(nint hwnd)
    {
        return nint.Size == 8
            ? GetWindowLongPtr(hwnd, GwlExStyle)
            : GetWindowLong(hwnd, GwlExStyle);
    }

    private static void SetExtendedWindowStyle(nint hwnd, nint style)
    {
        if (nint.Size == 8)
        {
            SetWindowLongPtr(hwnd, GwlExStyle, style);
            return;
        }

        SetWindowLong(hwnd, GwlExStyle, style.ToInt32());
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(nint hwnd, int index, int newLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hwnd, int index, nint newLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        nint hwnd,
        nint hwndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint flags);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(
        nint hwnd,
        SubclassProc subclassProc,
        nint subclassId,
        nint refData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(
        nint hwnd,
        SubclassProc subclassProc,
        nint subclassId);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nint wParam, nint lParam);
}
