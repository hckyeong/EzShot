using System.Runtime.InteropServices;
using EzShot.App.Services;
using EzShot.Core.Capture;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Storage.Streams;
using Windows.System;
using WinRT.Interop;

namespace EzShot.App.Overlays;

public sealed partial class CaptureOverlayWindow : Window
{
    private const int DwmColorNone = unchecked((int)0xFFFFFFFE);
    private const int DwmWindowAttributeWindowCornerPreference = 33;
    private const int DwmWindowAttributeBorderColor = 34;
    private const int DwmWindowCornerPreferenceDoNotRound = 1;
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const int IdcCross = 32515;
    private const int MinimumSelectionPixels = 8;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const double TopmostReinforcementDurationMilliseconds = 500d;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpShowWindow = 0x0040;
    private const uint WmSetCursor = 0x0020;
    private const nint OverlaySubclassId = 2;
    private const nint WsBorder = 0x00800000;
    private const nint WsCaption = 0x00C00000;
    private const nint WsDlgFrame = 0x00400000;
    private const nint WsMaximizeBox = 0x00010000;
    private const nint WsMinimizeBox = 0x00020000;
    private const nint WsSysMenu = 0x00080000;
    private const nint WsThickFrame = 0x00040000;
    private const nint WsExToolWindow = 0x00000080;
    private static readonly TimeSpan TopmostReinforcementInterval = TimeSpan.FromMilliseconds(50);
    private const nint FramelessStyleMask =
        WsBorder |
        WsCaption |
        WsDlgFrame |
        WsMaximizeBox |
        WsMinimizeBox |
        WsSysMenu |
        WsThickFrame;
    private static readonly nint HwndTopmost = new(-1);

    private readonly TaskCompletionSource<ScreenRect?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SelectionSession _selectionSession = new();
    private readonly SubclassProc _subclassProc;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _topmostReinforcementTimer;
    private readonly nint _crossCursor;
    private readonly byte[] _desktopSnapshotPng;
    private readonly nint _hwnd;
    private DateTimeOffset _topmostReinforcementStartedAt;
    private RectInt32 _overlayBounds;
    private ScreenRect? _selectedRect;
    private bool _isSelecting;

    public CaptureOverlayWindow(ScreenRect? initialRect = null)
    {
        InitializeComponent();

        if (initialRect is { } rect && !rect.IsTooSmall(MinimumSelectionPixels))
        {
            _selectedRect = rect;
        }

        _hwnd = WindowNative.GetWindowHandle(this);
        _crossCursor = LoadCursor(nint.Zero, (nint)IdcCross);
        _desktopSnapshotPng = AppServices.ScreenshotCapture.CaptureFullScreenPng();
        _subclassProc = CaptureOverlaySubclassProc;
        _overlayBounds = GetVirtualScreenBounds();
        _topmostReinforcementTimer = DispatcherQueue.CreateTimer();
        _topmostReinforcementTimer.Interval = TopmostReinforcementInterval;
        _topmostReinforcementTimer.IsRepeating = true;
        _topmostReinforcementTimer.Tick += TopmostReinforcementTimer_Tick;

        ConfigureWindow();

        OverlayPage.Loaded += OverlayPage_Loaded;
        Closed += CaptureOverlayWindow_Closed;
    }

    public Task<ScreenRect?> SelectAsync()
    {
        Activate();
        MoveToTopmost();
        StartTopmostReinforcement();
        _ = OverlayPage.Focus(FocusState.Programmatic);
        return _completion.Task;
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

        var currentWindowStyle = GetWindowStyle(_hwnd);
        SetWindowStyle(_hwnd, currentWindowStyle & ~FramelessStyleMask);

        SetExtendedWindowStyle(_hwnd, GetExtendedWindowStyle(_hwnd) | WsExToolWindow);
        TryApplyDwmVisualCleanup();
        SetWindowPos(
            _hwnd,
            nint.Zero,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);

        if (!SetWindowSubclass(_hwnd, _subclassProc, OverlaySubclassId, 0))
        {
            throw new InvalidOperationException("Capture overlay cursor setup failed.");
        }
    }

    private void TryApplyDwmVisualCleanup()
    {
        // DWM 시각 정리는 실패해도 캡처 좌표에는 영향을 주지 않습니다.
        var noBorderColor = DwmColorNone;
        _ = DwmSetWindowAttribute(
            _hwnd,
            DwmWindowAttributeBorderColor,
            ref noBorderColor,
            Marshal.SizeOf<int>());

        var cornerPreference = DwmWindowCornerPreferenceDoNotRound;
        _ = DwmSetWindowAttribute(
            _hwnd,
            DwmWindowAttributeWindowCornerPreference,
            ref cornerPreference,
            Marshal.SizeOf<int>());
    }

    private void OverlayPage_Loaded(object sender, RoutedEventArgs e)
    {
        _ = LoadDesktopSnapshotAsync();
        UpdateOverlayMask(_selectedRect);
        ShowSelectedRect();
        _ = OverlayPage.Focus(FocusState.Programmatic);
    }

    private void OverlayPage_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var position = e.GetCurrentPoint(OverlayPage).Position;
        UpdateCrosshair(position);
        SetCrossCursor();

        var point = ToScreenPoint(position);
        _selectionSession.Begin(point.X, point.Y);
        _isSelecting = true;

        OverlayPage.CapturePointer(e.Pointer);
        SelectionRectangle.Visibility = Visibility.Visible;
        UpdateSelectionRectangle(_selectionSession.CurrentRect);
    }

    private void OverlayPage_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var position = e.GetCurrentPoint(OverlayPage).Position;
        UpdateCrosshair(position);
        SetCrossCursor();

        if (!_isSelecting)
        {
            return;
        }

        var point = ToScreenPoint(position);
        _selectionSession.Update(point.X, point.Y);
        UpdateSelectionRectangle(_selectionSession.CurrentRect);
    }

    private void OverlayPage_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isSelecting)
        {
            return;
        }

        var position = e.GetCurrentPoint(OverlayPage).Position;
        UpdateCrosshair(position);

        var point = ToScreenPoint(position);
        _selectionSession.Update(point.X, point.Y);
        var rect = _selectionSession.Complete(MinimumSelectionPixels);
        _isSelecting = false;

        OverlayPage.ReleasePointerCapture(e.Pointer);

        if (rect is not null)
        {
            _selectedRect = rect;
        }

        CompleteSelection(rect ?? _selectedRect);
    }

    private void OverlayPage_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CancelSelection();
            return;
        }

        if (e.Key == VirtualKey.Enter && _selectedRect is { } rect)
        {
            e.Handled = true;
            CompleteSelection(rect);
        }
    }

    private void OverlayPage_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        CancelActiveSelection();
    }

    private void OverlayPage_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        CancelActiveSelection();
    }

    private void CaptureOverlayWindow_Closed(object sender, WindowEventArgs args)
    {
        Closed -= CaptureOverlayWindow_Closed;
        OverlayPage.Loaded -= OverlayPage_Loaded;
        _topmostReinforcementTimer.Stop();
        _topmostReinforcementTimer.Tick -= TopmostReinforcementTimer_Tick;

        _selectionSession.Cancel();
        RemoveWindowSubclass(_hwnd, _subclassProc, OverlaySubclassId);
        _completion.TrySetResult(null);
    }

    private void OverlayPage_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        var position = e.GetCurrentPoint(OverlayPage).Position;
        UpdateCrosshair(position);
        SetCrossCursor();
    }

    private void OverlayPage_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_isSelecting)
        {
            return;
        }

        HorizontalCrosshairLine.Visibility = Visibility.Collapsed;
        VerticalCrosshairLine.Visibility = Visibility.Collapsed;
    }

    private void CancelSelection()
    {
        _selectionSession.Cancel();
        _isSelecting = false;
        SelectionRectangle.Visibility = Visibility.Collapsed;
        CompleteSelection(null);
    }

    private void CancelActiveSelection()
    {
        if (!_isSelecting)
        {
            return;
        }

        CancelSelection();
    }

    private void CompleteSelection(ScreenRect? rect)
    {
        _completion.TrySetResult(rect);
        Close();
    }

    private void ShowSelectedRect()
    {
        if (_selectedRect is not { } rect)
        {
            return;
        }

        SelectionRectangle.Visibility = Visibility.Visible;
        UpdateSelectionRectangle(rect);
    }

    private void UpdateSelectionRectangle(ScreenRect rect)
    {
        var scale = GetRasterizationScale();
        Canvas.SetLeft(SelectionRectangle, (rect.X - _overlayBounds.X) / scale);
        Canvas.SetTop(SelectionRectangle, (rect.Y - _overlayBounds.Y) / scale);
        SelectionRectangle.Width = rect.Width / scale;
        SelectionRectangle.Height = rect.Height / scale;
        UpdateOverlayMask(rect);
    }

    private async Task LoadDesktopSnapshotAsync()
    {
        using var stream = new InMemoryRandomAccessStream();
        using var writer = new DataWriter(stream);
        writer.WriteBytes(_desktopSnapshotPng);
        await writer.StoreAsync();
        await writer.FlushAsync();
        writer.DetachStream();
        stream.Seek(0);

        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        DesktopSnapshotImage.Source = bitmap;
    }

    private void UpdateOverlayMask(ScreenRect? rect)
    {
        var scale = GetRasterizationScale();
        var canvasWidth = _overlayBounds.Width / scale;
        var canvasHeight = _overlayBounds.Height / scale;

        if (rect is not { } selectedRect || selectedRect.Width <= 0 || selectedRect.Height <= 0)
        {
            SetRectangleBounds(TopMaskRectangle, 0, 0, canvasWidth, canvasHeight);
            SetRectangleBounds(LeftMaskRectangle, 0, 0, 0, 0);
            SetRectangleBounds(RightMaskRectangle, 0, 0, 0, 0);
            SetRectangleBounds(BottomMaskRectangle, 0, 0, 0, 0);
            return;
        }

        var left = Math.Clamp((selectedRect.X - _overlayBounds.X) / scale, 0, canvasWidth);
        var top = Math.Clamp((selectedRect.Y - _overlayBounds.Y) / scale, 0, canvasHeight);
        var right = Math.Clamp((selectedRect.X + selectedRect.Width - _overlayBounds.X) / scale, 0, canvasWidth);
        var bottom = Math.Clamp((selectedRect.Y + selectedRect.Height - _overlayBounds.Y) / scale, 0, canvasHeight);
        var selectionHeight = Math.Max(0, bottom - top);

        SetRectangleBounds(TopMaskRectangle, 0, 0, canvasWidth, top);
        SetRectangleBounds(LeftMaskRectangle, 0, top, left, selectionHeight);
        SetRectangleBounds(RightMaskRectangle, right, top, canvasWidth - right, selectionHeight);
        SetRectangleBounds(BottomMaskRectangle, 0, bottom, canvasWidth, canvasHeight - bottom);
    }

    private void UpdateCrosshair(Point position)
    {
        var scale = GetRasterizationScale();
        var canvasWidth = _overlayBounds.Width / scale;
        var canvasHeight = _overlayBounds.Height / scale;
        var x = Math.Clamp(position.X, 0, canvasWidth);
        var y = Math.Clamp(position.Y, 0, canvasHeight);

        HorizontalCrosshairLine.X1 = 0;
        HorizontalCrosshairLine.Y1 = y;
        HorizontalCrosshairLine.X2 = canvasWidth;
        HorizontalCrosshairLine.Y2 = y;
        HorizontalCrosshairLine.Visibility = Visibility.Visible;

        VerticalCrosshairLine.X1 = x;
        VerticalCrosshairLine.Y1 = 0;
        VerticalCrosshairLine.X2 = x;
        VerticalCrosshairLine.Y2 = canvasHeight;
        VerticalCrosshairLine.Visibility = Visibility.Visible;
    }

    private void SetCrossCursor()
    {
        if (_crossCursor != nint.Zero)
        {
            SetCursor(_crossCursor);
        }
    }

    private nint CaptureOverlaySubclassProc(
        nint hwnd,
        uint message,
        nint wParam,
        nint lParam,
        nint subclassId,
        nint refData)
    {
        if (message == WmSetCursor && _crossCursor != nint.Zero)
        {
            SetCursor(_crossCursor);
            return 1;
        }

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private static void SetRectangleBounds(Rectangle rectangle, double left, double top, double width, double height)
    {
        var safeWidth = Math.Max(0, width);
        var safeHeight = Math.Max(0, height);

        Canvas.SetLeft(rectangle, left);
        Canvas.SetTop(rectangle, top);
        rectangle.Width = safeWidth;
        rectangle.Height = safeHeight;
        rectangle.Visibility = safeWidth <= 0 || safeHeight <= 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private ScreenPoint ToScreenPoint(Point position)
    {
        var scale = GetRasterizationScale();

        return new ScreenPoint(
            _overlayBounds.X + (int)Math.Round(position.X * scale),
            _overlayBounds.Y + (int)Math.Round(position.Y * scale));
    }

    private double GetRasterizationScale()
    {
        return OverlayPage.XamlRoot?.RasterizationScale ?? 1d;
    }

    private void StartTopmostReinforcement()
    {
        _topmostReinforcementStartedAt = DateTimeOffset.UtcNow;
        KeepWindowTopmost();
        _topmostReinforcementTimer.Start();
    }

    private void TopmostReinforcementTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        KeepWindowTopmost();

        if ((DateTimeOffset.UtcNow - _topmostReinforcementStartedAt).TotalMilliseconds >= TopmostReinforcementDurationMilliseconds)
        {
            _topmostReinforcementTimer.Stop();
        }
    }

    private void MoveToTopmost()
    {
        _overlayBounds = GetVirtualScreenBounds();
        AppWindow.MoveAndResize(_overlayBounds);
        UpdateOverlayMask(_selectedRect);
        KeepWindowTopmost();
    }

    private void KeepWindowTopmost()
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

    private static nint GetWindowStyle(nint hwnd)
    {
        return nint.Size == 8
            ? GetWindowLongPtr(hwnd, GwlStyle)
            : GetWindowLong(hwnd, GwlStyle);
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

    private static void SetWindowStyle(nint hwnd, nint style)
    {
        if (nint.Size == 8)
        {
            SetWindowLongPtr(hwnd, GwlStyle, style);
            return;
        }

        SetWindowLong(hwnd, GwlStyle, style.ToInt32());
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(nint hwnd, int index, int newLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hwnd, int index, nint newLong);

    [DllImport("user32.dll", EntryPoint = "LoadCursorW", SetLastError = true)]
    private static extern nint LoadCursor(nint hInstance, nint lpCursorName);

    [DllImport("user32.dll")]
    private static extern nint SetCursor(nint cursor);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        nint hwnd,
        nint hwndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint flags);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        nint hwnd,
        int attribute,
        ref int attributeValue,
        int attributeSize);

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

    private readonly record struct ScreenPoint(int X, int Y);
}
