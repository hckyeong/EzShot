using System.ComponentModel;
using System.Runtime.InteropServices;
using EzShot.Core.Capture;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace EzShot.App.Overlays;

public sealed partial class RecordingOverlayWindow : Window
{
    private const int BorderThickness = 6;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const int DwmColorNone = unchecked((int)0xFFFFFFFE);
    private const int DwmWindowAttributeWindowCornerPreference = 33;
    private const int DwmWindowAttributeBorderColor = 34;
    private const int DwmWindowCornerPreferenceDoNotRound = 1;
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpShowWindow = 0x0040;
    private const uint WmNchittest = 0x0084;
    private const nint HwndTopmost = -1;
    private const nint HtTransparent = -1;
    private const nint OverlaySubclassId = 1;
    private const int RgnDiff = 4;
    private const int RgnError = 0;
    private const double PulseDurationMilliseconds = 650d;
    private const nint WsBorder = 0x00800000;
    private const nint WsCaption = 0x00C00000;
    private const nint WsDlgFrame = 0x00400000;
    private const nint WsMaximizeBox = 0x00010000;
    private const nint WsMinimizeBox = 0x00020000;
    private const nint WsSysMenu = 0x00080000;
    private const nint WsThickFrame = 0x00040000;
    private const nint WsExToolWindow = 0x00000080;
    private const nint WsExNoActivate = 0x08000000;
    private const nint FramelessStyleMask =
        WsBorder |
        WsCaption |
        WsDlgFrame |
        WsMaximizeBox |
        WsMinimizeBox |
        WsSysMenu |
        WsThickFrame;
    private static readonly Color PulseBrightColor = Color.FromArgb(255, 255, 0, 0);
    private static readonly Color PulseDimColor = Color.FromArgb(255, 176, 0, 0);
    private static readonly TimeSpan PulseFrameInterval = TimeSpan.FromMilliseconds(16);

    private readonly DispatcherQueueTimer _pulseTimer;
    private readonly SubclassProc _subclassProc;
    private readonly nint _hwnd;
    private readonly DateTimeOffset _pulseStartedAt;

    // 캡처에서 제외한 안내 테두리를 녹화 영역 안쪽에 구성합니다.
    public RecordingOverlayWindow(ScreenRect rect)
    {
        InitializeComponent();

        _subclassProc = OverlaySubclassProc;
        _hwnd = WindowNative.GetWindowHandle(this);
        _pulseTimer = DispatcherQueue.CreateTimer();
        _pulseStartedAt = DateTimeOffset.UtcNow;

        Closed += RecordingOverlayWindow_Closed;
        try
        {
            ConfigureWindow();
            SetRegion(rect);

            _pulseTimer.Interval = PulseFrameInterval;
            _pulseTimer.Tick += PulseTimer_Tick;
            _pulseTimer.Start();
        }
        catch
        {
            Close();
            throw;
        }
    }

    public void ShowOverlay()
    {
        Activate();

        MoveToTopmost();
        ApplyPulseColor(CreateEasedPulseColor(DateTimeOffset.UtcNow));
    }

    public void SetRegion(ScreenRect rect)
    {
        var outerBounds = CreateOuterBounds(rect);

        AppWindow.MoveAndResize(outerBounds);
        ApplyWindowRegion(outerBounds);
        MoveToTopmost();
        ApplyPulseColor(CreateEasedPulseColor(DateTimeOffset.UtcNow));
    }

    // 비활성 입력 통과 창에 캡처 제외 속성을 적용한 뒤 표시를 준비합니다.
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

        var currentWindowStyle = GetWindowStyle(_hwnd);
        SetWindowStyle(_hwnd, currentWindowStyle & ~FramelessStyleMask);

        var currentStyle = GetExtendedWindowStyle(_hwnd);
        SetExtendedWindowStyle(_hwnd, currentStyle | WsExToolWindow | WsExNoActivate);
        ApplyDwmVisualCleanup();
        ExcludeFromCapture();
        ApplyWindowStyleChanges();

        if (!SetWindowSubclass(_hwnd, _subclassProc, OverlaySubclassId, 0))
        {
            throw new InvalidOperationException("녹화 영역 표시 창을 마우스 입력 통과 창으로 설정하지 못했습니다.");
        }
    }

    // 제외 설정이 실패하면 테두리가 녹화 영상에 섞이기 전에 시작을 중단합니다.
    private void ExcludeFromCapture()
    {
        if (!SetWindowDisplayAffinity(_hwnd, WdaExcludeFromCapture))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "녹화 영역 표시 테두리를 캡처에서 제외하지 못했습니다.");
        }
    }

    private void PulseTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        ApplyPulseColor(CreateEasedPulseColor(DateTimeOffset.UtcNow));
    }

    private void RecordingOverlayWindow_Closed(object sender, WindowEventArgs args)
    {
        _pulseTimer.Stop();
        _pulseTimer.Tick -= PulseTimer_Tick;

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

    // 창 경계를 녹화 영역과 일치시켜 화면 가장자리에서도 테두리가 안쪽에 보이게 합니다.
    private static RectInt32 CreateOuterBounds(ScreenRect rect)
    {
        return new RectInt32(
            rect.X,
            rect.Y,
            rect.Width,
            rect.Height);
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
            throw new InvalidOperationException("녹화 영역 표시 창의 외곽 영역을 만들지 못했습니다.");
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
            throw new InvalidOperationException("녹화 영역 표시 창의 내부 제외 영역을 만들지 못했습니다.");
        }

        if (CombineRgn(outerRegion, outerRegion, innerRegion, RgnDiff) == RgnError)
        {
            DeleteObject(innerRegion);
            DeleteObject(outerRegion);
            throw new InvalidOperationException("녹화 영역 표시 창의 사각형 테두리 영역을 만들지 못했습니다.");
        }

        DeleteObject(innerRegion);

        if (!SetWindowRgn(_hwnd, outerRegion, true))
        {
            DeleteObject(outerRegion);
            throw new InvalidOperationException("녹화 영역 표시 창의 사각형 테두리를 적용하지 못했습니다.");
        }
    }

    private Color CreateEasedPulseColor(DateTimeOffset timestamp)
    {
        var elapsedMilliseconds = Math.Max(0d, (timestamp - _pulseStartedAt).TotalMilliseconds);
        var cycleProgress = (elapsedMilliseconds % (PulseDurationMilliseconds * 2d)) / PulseDurationMilliseconds;
        var linearProgress = cycleProgress <= 1d ? cycleProgress : 2d - cycleProgress;
        var easedProgress = EaseInOutPulseProgress(linearProgress);

        return InterpolatePulseColor(PulseBrightColor, PulseDimColor, easedProgress);
    }

    private static double EaseInOutPulseProgress(double progress)
    {
        var clampedProgress = Math.Clamp(progress, 0d, 1d);
        return clampedProgress * clampedProgress * (3d - (2d * clampedProgress));
    }

    private static Color InterpolatePulseColor(Color from, Color to, double progress)
    {
        var clampedProgress = Math.Clamp(progress, 0d, 1d);
        return Color.FromArgb(
            InterpolatePulseChannel(from.A, to.A, clampedProgress),
            InterpolatePulseChannel(from.R, to.R, clampedProgress),
            InterpolatePulseChannel(from.G, to.G, clampedProgress),
            InterpolatePulseChannel(from.B, to.B, clampedProgress));
    }

    private static byte InterpolatePulseChannel(byte from, byte to, double progress)
    {
        return (byte)Math.Clamp(
            (int)Math.Round(from + ((to - from) * progress), MidpointRounding.AwayFromZero),
            byte.MinValue,
            byte.MaxValue);
    }

    private void ApplyPulseColor(Color color)
    {
        RecordingBorderSegment.Fill = new SolidColorBrush(color);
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
            SwpNoMove | SwpNoSize | SwpNoActivate | SwpFrameChanged);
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

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(nint hwnd, int index, int newLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hwnd, int index, nint newLong);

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

    // 화면에는 안내 창을 표시하고 운영체제 캡처에서는 그 뒤의 내용을 사용합니다.
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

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
