using System.Runtime.InteropServices;
using EzShot.App.Services;
using EzShot.Core.Capture;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace EzShot.App.Overlays;

public sealed partial class UnitRegionSelectionWindow : Window
{
    private const int BorderThickness = 4;
    private const int DwmColorNone = unchecked((int)0xFFFFFFFE);
    private const int DwmWindowAttributeWindowCornerPreference = 33;
    private const int DwmWindowAttributeBorderColor = 34;
    private const int DwmWindowCornerPreferenceDoNotRound = 1;
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const int HcAction = 0;
    private const int RgnDiff = 4;
    private const int RgnError = 0;
    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const nint HwndTopmost = -1;
    private const nint OverlayTransparentColorKey = 0;
    private const nint WmKeyDown = 0x0100;
    private const nint WmLbuttonDown = 0x0201;
    private const nint WmMouseMove = 0x0200;
    private const uint LwaColorKey = 0x00000001;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpShowWindow = 0x0040;
    private const nint WsBorder = 0x00800000;
    private const nint WsCaption = 0x00C00000;
    private const nint WsDlgFrame = 0x00400000;
    private const nint WsMaximizeBox = 0x00010000;
    private const nint WsMinimizeBox = 0x00020000;
    private const nint WsSysMenu = 0x00080000;
    private const nint WsThickFrame = 0x00040000;
    private const nint WsExLayered = 0x00080000;
    private const nint WsExNoActivate = 0x08000000;
    private const nint WsExToolWindow = 0x00000080;
    private const nint WsExTransparent = 0x00000020;
    private const nint FramelessStyleMask =
        WsBorder |
        WsCaption |
        WsDlgFrame |
        WsMaximizeBox |
        WsMinimizeBox |
        WsSysMenu |
        WsThickFrame;

    private readonly TaskCompletionSource<UnitRegionCandidate?> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly UnitRegionDetectionService _detectionService;
    private readonly HookProc _keyboardHookProc;
    private readonly HookProc _mouseHookProc;
    private readonly nint _hwnd;
    private nint _keyboardHookHandle;
    private nint _mouseHookHandle;
    private bool _isDetectionQueued;
    private UnitRegionCandidate? _currentCandidate;

    public UnitRegionSelectionWindow(UnitRegionDetectionService detectionService)
    {
        _detectionService = detectionService ?? throw new ArgumentNullException(nameof(detectionService));

        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        _mouseHookProc = MouseHookCallback;
        _keyboardHookProc = KeyboardHookCallback;

        ConfigureWindow();
        Closed += UnitRegionSelectionWindow_Closed;
    }

    public Task<UnitRegionCandidate?> SelectAsync()
    {
        InstallHooks();
        Activate();
        MoveToTopmost();
        UpdateCurrentCandidate();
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
        AppWindow.MoveAndResize(new RectInt32(-32000, -32000, 1, 1));

        var currentWindowStyle = GetWindowStyle(_hwnd);
        SetWindowStyle(_hwnd, currentWindowStyle & ~FramelessStyleMask);

        var currentExtendedStyle = GetExtendedWindowStyle(_hwnd);
        SetExtendedWindowStyle(
            _hwnd,
            currentExtendedStyle | WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate);
        _ = SetLayeredWindowAttributes(_hwnd, (uint)OverlayTransparentColorKey, 0, LwaColorKey);
        ApplyDwmVisualCleanup();
        ApplyWindowStyleChanges();
    }

    private void InstallHooks()
    {
        var moduleHandle = GetModuleHandle(null);
        _mouseHookHandle = SetWindowsHookEx(WhMouseLl, _mouseHookProc, moduleHandle, 0);
        if (_mouseHookHandle == nint.Zero)
        {
            throw new InvalidOperationException($"단위영역 마우스 훅을 등록하지 못했습니다. Win32 오류: {Marshal.GetLastWin32Error()}");
        }

        _keyboardHookHandle = SetWindowsHookEx(WhKeyboardLl, _keyboardHookProc, moduleHandle, 0);
        if (_keyboardHookHandle == nint.Zero)
        {
            UninstallHooks();
            throw new InvalidOperationException($"단위영역 키보드 훅을 등록하지 못했습니다. Win32 오류: {Marshal.GetLastWin32Error()}");
        }
    }

    private void UnitRegionSelectionWindow_Closed(object sender, WindowEventArgs args)
    {
        Closed -= UnitRegionSelectionWindow_Closed;
        UninstallHooks();
        _completion.TrySetResult(null);
    }

    private nint MouseHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode == HcAction)
        {
            if (wParam == WmMouseMove)
            {
                QueueCandidateDetection();
            }
            else if (wParam == WmLbuttonDown)
            {
                if (TryCompleteSelection())
                {
                    return 1;
                }
            }
        }

        return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
    }

    private void QueueCandidateDetection()
    {
        if (_isDetectionQueued)
        {
            return;
        }

        _isDetectionQueued = true;
        if (!DispatcherQueue.TryEnqueue(() =>
            {
                _isDetectionQueued = false;
                UpdateCurrentCandidate();
            }))
        {
            _isDetectionQueued = false;
        }
    }

    private nint KeyboardHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode == HcAction && wParam == WmKeyDown)
        {
            var virtualKey = Marshal.ReadInt32(lParam);
            if (virtualKey == (int)VirtualKey.Escape)
            {
                CancelSelection();
                return 1;
            }
        }

        return CallNextHookEx(_keyboardHookHandle, nCode, wParam, lParam);
    }

    private void UpdateCurrentCandidate()
    {
        try
        {
            var candidate = _detectionService.DetectAtCursor();
            _currentCandidate = candidate;
            UpdateCandidate(candidate);
        }
        catch
        {
            _currentCandidate = null;
            UpdateCandidate(null);
        }
    }

    private void UpdateCandidate(UnitRegionCandidate? candidate)
    {
        if (candidate is not { } currentCandidate)
        {
            UnitRegionRectangle.Visibility = Visibility.Collapsed;
            AppWindow.MoveAndResize(new RectInt32(-32000, -32000, 1, 1));
            return;
        }

        var outerBounds = CreateOuterBounds(currentCandidate.Bounds);
        AppWindow.MoveAndResize(outerBounds);
        ApplyWindowRegion(outerBounds);
        MoveToTopmost();

        UnitRegionRectangle.Width = outerBounds.Width;
        UnitRegionRectangle.Height = outerBounds.Height;
        UnitRegionRectangle.Visibility = Visibility.Visible;
        UnitRegionRectangle.Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 45, 140, 255));
    }

    private bool TryCompleteSelection()
    {
        if (_currentCandidate is null)
        {
            return false;
        }

        _completion.TrySetResult(_currentCandidate);
        Close();
        return true;
    }

    private void CancelSelection()
    {
        _completion.TrySetResult(null);
        Close();
    }

    private void UninstallHooks()
    {
        if (_mouseHookHandle != nint.Zero)
        {
            UnhookWindowsHookEx(_mouseHookHandle);
            _mouseHookHandle = nint.Zero;
        }

        if (_keyboardHookHandle != nint.Zero)
        {
            UnhookWindowsHookEx(_keyboardHookHandle);
            _keyboardHookHandle = nint.Zero;
        }
    }

    private static RectInt32 CreateOuterBounds(ScreenRect rect)
    {
        return new RectInt32(
            rect.X - BorderThickness,
            rect.Y - BorderThickness,
            rect.Width + (BorderThickness * 2),
            rect.Height + (BorderThickness * 2));
    }

    private static RectInt32 CreateInnerRegionBounds(RectInt32 outerBounds)
    {
        return new RectInt32(
            BorderThickness,
            BorderThickness,
            Math.Max(0, outerBounds.Width - (BorderThickness * 2)),
            Math.Max(0, outerBounds.Height - (BorderThickness * 2)));
    }

    private void ApplyWindowRegion(RectInt32 outerBounds)
    {
        var outerRegion = CreateRectRgn(0, 0, outerBounds.Width, outerBounds.Height);
        if (outerRegion == nint.Zero)
        {
            throw new InvalidOperationException("단위영역 선택 창의 외곽 영역을 만들지 못했습니다.");
        }

        var innerBounds = CreateInnerRegionBounds(outerBounds);
        var innerRegion = CreateRectRgn(
            innerBounds.X,
            innerBounds.Y,
            innerBounds.X + innerBounds.Width,
            innerBounds.Y + innerBounds.Height);

        if (innerRegion == nint.Zero)
        {
            DeleteObject(outerRegion);
            throw new InvalidOperationException("단위영역 선택 창의 내부 제외 영역을 만들지 못했습니다.");
        }

        if (CombineRgn(outerRegion, outerRegion, innerRegion, RgnDiff) == RgnError)
        {
            DeleteObject(innerRegion);
            DeleteObject(outerRegion);
            throw new InvalidOperationException("단위영역 선택 창의 사각형 테두리 영역을 만들지 못했습니다.");
        }

        DeleteObject(innerRegion);

        if (!SetWindowRgn(_hwnd, outerRegion, true))
        {
            DeleteObject(outerRegion);
            throw new InvalidOperationException("단위영역 선택 창의 사각형 테두리를 적용하지 못했습니다.");
        }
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

    private void ApplyWindowStyleChanges()
    {
        SetWindowPos(
            _hwnd,
            HwndTopmost,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    private void ApplyDwmVisualCleanup()
    {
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

    private delegate nint HookProc(int nCode, nint wParam, nint lParam);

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

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(nint hwnd, int index, int newLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hwnd, int index, nint newLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        nint hwnd,
        nint hwndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowRgn(nint hwnd, nint region, bool redraw);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int hookId, HookProc hookProc, nint moduleHandle, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(nint hookHandle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint CallNextHookEx(nint hookHandle, int nCode, nint wParam, nint lParam);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int CombineRgn(nint destinationRegion, nint sourceRegion1, nint sourceRegion2, int combineMode);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(nint graphicsObject);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        nint hwnd,
        int attribute,
        ref int attributeValue,
        int attributeSize);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", SetLastError = true)]
    private static extern nint GetModuleHandle(string? moduleName);
}
