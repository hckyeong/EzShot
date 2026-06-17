using System.Runtime.InteropServices;
using EzShot.Core.Capture;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace EzShot.App.Overlays;

public sealed partial class CaptureOverlayWindow : Window
{
    private const int MinimumSelectionPixels = 8;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const uint SwpShowWindow = 0x0040;
    private static readonly nint HwndTopmost = new(-1);

    private readonly TaskCompletionSource<ScreenRect?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SelectionSession _selectionSession = new();
    private readonly nint _hwnd;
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
        _overlayBounds = GetVirtualScreenBounds();

        ConfigureWindow();

        OverlayPage.Loaded += OverlayPage_Loaded;
        Closed += CaptureOverlayWindow_Closed;
    }

    public Task<ScreenRect?> SelectAsync()
    {
        Activate();
        MoveToTopmost();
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
    }

    private void OverlayPage_Loaded(object sender, RoutedEventArgs e)
    {
        ShowSelectedRect();
        _ = OverlayPage.Focus(FocusState.Programmatic);
    }

    private void OverlayPage_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = ToScreenPoint(e);
        _selectionSession.Begin(point.X, point.Y);
        _isSelecting = true;

        OverlayPage.CapturePointer(e.Pointer);
        SelectionRectangle.Visibility = Visibility.Visible;
        UpdateSelectionRectangle(_selectionSession.CurrentRect);
    }

    private void OverlayPage_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isSelecting)
        {
            return;
        }

        var point = ToScreenPoint(e);
        _selectionSession.Update(point.X, point.Y);
        UpdateSelectionRectangle(_selectionSession.CurrentRect);
    }

    private void OverlayPage_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isSelecting)
        {
            return;
        }

        var point = ToScreenPoint(e);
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

        _selectionSession.Cancel();
        _completion.TrySetResult(null);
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
    }

    private ScreenPoint ToScreenPoint(PointerRoutedEventArgs e)
    {
        var position = e.GetCurrentPoint(OverlayPage).Position;
        var scale = GetRasterizationScale();

        return new ScreenPoint(
            _overlayBounds.X + (int)Math.Round(position.X * scale),
            _overlayBounds.Y + (int)Math.Round(position.Y * scale));
    }

    private double GetRasterizationScale()
    {
        return OverlayPage.XamlRoot?.RasterizationScale ?? 1d;
    }

    private void MoveToTopmost()
    {
        _overlayBounds = GetVirtualScreenBounds();
        AppWindow.MoveAndResize(_overlayBounds);
        SetWindowPos(
            _hwnd,
            HwndTopmost,
            _overlayBounds.X,
            _overlayBounds.Y,
            _overlayBounds.Width,
            _overlayBounds.Height,
            SwpShowWindow);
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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        nint hwnd,
        nint hwndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint flags);

    private readonly record struct ScreenPoint(int X, int Y);
}
