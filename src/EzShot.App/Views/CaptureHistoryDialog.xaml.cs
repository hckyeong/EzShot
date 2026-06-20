using System.Runtime.InteropServices;
using EzShot.App.Services;
using EzShot.Core.Capture;
using EzShot.Core.Display;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
using Windows.System;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace EzShot.App.Views;

public sealed partial class CaptureHistoryDialog : Window
{
    private static readonly SizeInt32 InitialWindowSize = new SizeInt32(1040, 720);
    private static readonly Color TitleBarSurfaceColor = Color.FromArgb(255, 32, 32, 32);
    private static readonly Color TitleBarButtonForegroundColor = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color TitleBarButtonHoverBackgroundColor = Color.FromArgb(255, 45, 45, 45);
    private static readonly Color TitleBarButtonPressedBackgroundColor = Color.FromArgb(255, 58, 58, 58);
    private const nint HwndNotopmost = -2;
    private const nint HwndTopmost = -1;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private static CaptureHistoryDialog? _current;
    private static bool _isHiddenForCaptureOrRecording;
    private static PointInt32? _lastClosedPosition;
    private CursorPoint _windowDragStartCursorPosition;
    private PointInt32 _windowDragStartPosition;
    private readonly nint _hwnd;
    private bool _isClosed;
    private bool _isWindowDragging;

    private CaptureHistoryDialog()
    {
        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);
        ApplyIntegratedTitleBar();

        AppWindow.Resize(InitialWindowSize);
        RestoreLastClosedPosition();
        KeepWindowTopmost();
        HistoryWindowRoot.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(HistoryRoot_KeyDown), true);
        Closed += CaptureHistoryDialog_Closed;
        HistoryFrame.Navigate(typeof(HistoryPage));
    }

    public static Task OpenOrActivateAsync()
    {
        if (_current is not null)
        {
            _current.AppWindow.Show(true);
            _current.Activate();
            _current.KeepWindowTopmost();
            _isHiddenForCaptureOrRecording = false;
            return Task.CompletedTask;
        }

        _current = new CaptureHistoryDialog();
        _current.Activate();
        _current.KeepWindowTopmost();
        return Task.CompletedTask;
    }

    public static nint CurrentWindowHandle => _current?._hwnd ?? nint.Zero;

    public static IDisposable SuspendTopmostForModalDialog()
    {
        if (_current is not { } current)
        {
            return EmptyTopmostScope.Instance;
        }

        current.ClearWindowTopmost();
        return new TopmostRestoreScope(current);
    }

    public static bool HideForCaptureOrRecording()
    {
        if (_current is null)
        {
            return false;
        }

        _current.AppWindow.Hide();
        _isHiddenForCaptureOrRecording = true;
        return true;
    }

    public static void RestoreAfterCaptureOrRecording()
    {
        if (_current is null || !_isHiddenForCaptureOrRecording)
        {
            return;
        }

        _current.AppWindow.Show(true);
        _current.Activate();
        _current.KeepWindowTopmost();
        _isHiddenForCaptureOrRecording = false;
    }

    private void CaptureHistoryDialog_Closed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        SaveLastClosedPosition();
        HistoryWindowRoot.RemoveHandler(UIElement.KeyDownEvent, new KeyEventHandler(HistoryRoot_KeyDown));
        Closed -= CaptureHistoryDialog_Closed;
        CancelWindowDrag();
        if (ReferenceEquals(_current, this))
        {
            _current = null;
            _isHiddenForCaptureOrRecording = false;
        }
    }

    private void HistoryWindowRoot_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        StartWindowDrag(e);
    }

    private void HistoryWindowRoot_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        MoveWindowWithPointer(e);
    }

    private void HistoryWindowRoot_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        FinishWindowDrag(e);
    }

    private void HistoryWindowRoot_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        FinishWindowDrag(e);
    }

    private void HistoryWindowRoot_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _isWindowDragging = false;
    }

    private void HistoryRoot_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape)
        {
            return;
        }

        e.Handled = true;
        CancelWindowDrag();
        Close();
    }

    private void StartWindowDrag(PointerRoutedEventArgs e)
    {
        var pointerPoint = e.GetCurrentPoint(HistoryWindowRoot);
        if (!pointerPoint.Properties.IsLeftButtonPressed
            || !CanStartWindowDrag(e.OriginalSource as DependencyObject)
            || !TryGetCursorPosition(out var cursorPosition))
        {
            return;
        }

        _windowDragStartCursorPosition = cursorPosition;
        _windowDragStartPosition = AppWindow.Position;
        _isWindowDragging = true;
        HistoryWindowRoot.CapturePointer(e.Pointer);
        HistoryWindowRoot.Focus(FocusState.Programmatic);
        e.Handled = true;
    }

    private void MoveWindowWithPointer(PointerRoutedEventArgs e)
    {
        if (!_isWindowDragging)
        {
            return;
        }

        var pointerPoint = e.GetCurrentPoint(HistoryWindowRoot);
        if (!pointerPoint.Properties.IsLeftButtonPressed)
        {
            CancelWindowDrag();
            return;
        }

        if (!TryGetCursorPosition(out var cursorPosition))
        {
            return;
        }

        AppWindow.Move(new PointInt32(
            _windowDragStartPosition.X + cursorPosition.X - _windowDragStartCursorPosition.X,
            _windowDragStartPosition.Y + cursorPosition.Y - _windowDragStartCursorPosition.Y));
        e.Handled = true;
    }

    private void FinishWindowDrag(PointerRoutedEventArgs e)
    {
        if (!_isWindowDragging)
        {
            return;
        }

        CancelWindowDrag();
        e.Handled = true;
    }

    private void CancelWindowDrag()
    {
        if (!_isWindowDragging)
        {
            return;
        }

        _isWindowDragging = false;
        HistoryWindowRoot.ReleasePointerCaptures();
    }

    private void SaveLastClosedPosition()
    {
        _lastClosedPosition = AppWindow.Position;
    }

    private void RestoreLastClosedPosition()
    {
        if (_lastClosedPosition is null)
        {
            return;
        }

        MoveToResolvedLastClosedPosition(_lastClosedPosition.Value, InitialWindowSize);
    }

    private void MoveToResolvedLastClosedPosition(PointInt32 savedPosition, SizeInt32 windowSize)
    {
        try
        {
            var requestedBounds = new ScreenRect(
                savedPosition.X,
                savedPosition.Y,
                windowSize.Width,
                windowSize.Height);
            var resolvedBounds = WindowPlacementPolicy.ResolveVisibleBounds(
                requestedBounds,
                AppServices.DisplayMonitors.GetMonitors());

            AppWindow.Move(new PointInt32(resolvedBounds.X, resolvedBounds.Y));
        }
        catch (InvalidOperationException)
        {
            AppWindow.Move(savedPosition);
        }
    }

    private void ApplyIntegratedTitleBar()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(WindowTitleBar);
        ApplyTitleBarColors(AppWindow.TitleBar);
    }

    private static void ApplyTitleBarColors(AppWindowTitleBar titleBar)
    {
        titleBar.BackgroundColor = TitleBarSurfaceColor;
        titleBar.InactiveBackgroundColor = TitleBarSurfaceColor;
        titleBar.ButtonBackgroundColor = TitleBarSurfaceColor;
        titleBar.ButtonForegroundColor = TitleBarButtonForegroundColor;
        titleBar.ButtonInactiveBackgroundColor = TitleBarSurfaceColor;
        titleBar.ButtonInactiveForegroundColor = TitleBarButtonForegroundColor;
        titleBar.ButtonHoverBackgroundColor = TitleBarButtonHoverBackgroundColor;
        titleBar.ButtonHoverForegroundColor = TitleBarButtonForegroundColor;
        titleBar.ButtonPressedBackgroundColor = TitleBarButtonPressedBackgroundColor;
        titleBar.ButtonPressedForegroundColor = TitleBarButtonForegroundColor;
    }

    private bool CanStartWindowDrag(DependencyObject? source)
    {
        var current = source;
        while (current is not null && !ReferenceEquals(current, HistoryWindowRoot))
        {
            if (current is FrameworkElement element && IsInteractiveElement(element))
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return true;
    }

    private static bool IsInteractiveElement(FrameworkElement element)
    {
        return element is ButtonBase
            or Selector
            or Slider
            or MediaPlayerElement
            or TextBox
            or RichEditBox
            or ScrollViewer
            or ScrollBar
            or ListViewBase
            or ListViewItem
            || element.Name is "PreviewSurface" or "PreviewViewport" or "PreviewPlayer";
    }

    private static bool TryGetCursorPosition(out CursorPoint point)
    {
        return GetCursorPos(out point);
    }

    private void KeepWindowTopmost()
    {
        TrySetWindowTopmost(HwndTopmost);
    }

    private void ClearWindowTopmost()
    {
        TrySetWindowTopmost(HwndNotopmost);
    }

    private void TrySetWindowTopmost(nint insertAfter)
    {
        if (SetWindowPos(
            _hwnd,
            insertAfter,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoActivate))
        {
            return;
        }

        var error = Marshal.GetLastWin32Error();
        throw new InvalidOperationException($"창 topmost 상태를 변경하지 못했습니다. Win32 오류: {error}.");
    }

    private void RestoreTopmostAfterModalDialog()
    {
        if (!_isClosed)
        {
            KeepWindowTopmost();
        }
    }

    private sealed class TopmostRestoreScope : IDisposable
    {
        private CaptureHistoryDialog? _dialog;

        public TopmostRestoreScope(CaptureHistoryDialog dialog)
        {
            _dialog = dialog;
        }

        public void Dispose()
        {
            _dialog?.RestoreTopmostAfterModalDialog();
            _dialog = null;
        }
    }

    private sealed class EmptyTopmostScope : IDisposable
    {
        public static readonly EmptyTopmostScope Instance = new();

        private EmptyTopmostScope()
        {
        }

        public void Dispose()
        {
        }
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CursorPoint point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        nint hwnd,
        nint hwndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CursorPoint
    {
        public readonly int X;
        public readonly int Y;
    }
}
