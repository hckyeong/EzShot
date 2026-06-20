using System.Runtime.InteropServices;
using EzShot.Core.Capture;
using Windows.Graphics;

namespace EzShot.App.Services;

public sealed class UnitRegionDetectionService
{
    private const int DwmWindowAttributeExtendedFrameBounds = 9;
    private const int MinimumHwndCandidateWidth = 96;
    private const int MinimumHwndCandidateHeight = 48;
    private const uint GaRoot = 2;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    private readonly int _currentProcessId = Environment.ProcessId;

    public UnitRegionCandidate? DetectAtCursor()
    {
        if (!GetCursorPos(out var point))
        {
            return null;
        }

        var virtualScreenBounds = GetVirtualScreenBounds();
        return TryDetectWindow(point, virtualScreenBounds);
    }

    private UnitRegionCandidate? TryDetectWindow(PointInt32 point, ScreenRect virtualScreenBounds)
    {
        var hwnd = WindowFromPoint(point);
        if (hwnd == nint.Zero)
        {
            return null;
        }

        var directCandidate = TryCreateWindowCandidate(hwnd, UnitRegionSource.Window, virtualScreenBounds);
        if (directCandidate is not null && IsLargeEnoughHwndCandidate(directCandidate.Bounds))
        {
            return directCandidate;
        }

        var rootHwnd = GetAncestor(hwnd, GaRoot);
        if (rootHwnd == nint.Zero || rootHwnd == hwnd)
        {
            return directCandidate;
        }

        return TryCreateWindowCandidate(rootHwnd, UnitRegionSource.Fallback, virtualScreenBounds)
            ?? directCandidate;
    }

    private UnitRegionCandidate? TryCreateWindowCandidate(
        nint hwnd,
        UnitRegionSource source,
        ScreenRect virtualScreenBounds)
    {
        if (IsCurrentProcessWindow(hwnd)
            || !IsWindowVisible(hwnd)
            || !IsWindowEnabled(hwnd)
            || !TryGetVisibleWindowBounds(hwnd, out var bounds))
        {
            return null;
        }

        return UnitRegionCandidate.TryCreate(
            bounds,
            source,
            GetWindowTitle(hwnd),
            virtualScreenBounds,
            out var candidate)
            ? candidate
            : null;
    }

    private static bool IsLargeEnoughHwndCandidate(ScreenRect bounds)
    {
        return bounds.Width >= MinimumHwndCandidateWidth
            && bounds.Height >= MinimumHwndCandidateHeight;
    }

    private bool IsCurrentProcessWindow(nint hwnd)
    {
        _ = GetWindowThreadProcessId(hwnd, out var processId);
        return processId == _currentProcessId;
    }

    private static bool TryGetVisibleWindowBounds(nint hwnd, out ScreenRect bounds)
    {
        if (DwmGetWindowAttribute(
                hwnd,
                DwmWindowAttributeExtendedFrameBounds,
                out var extendedFrameBounds,
                Marshal.SizeOf<NativeRect>()) == 0
            && extendedFrameBounds.Width > 0
            && extendedFrameBounds.Height > 0)
        {
            bounds = extendedFrameBounds.ToScreenRect();
            return true;
        }

        if (GetWindowRect(hwnd, out var windowRect)
            && windowRect.Width > 0
            && windowRect.Height > 0)
        {
            bounds = windowRect.ToScreenRect();
            return true;
        }

        bounds = default;
        return false;
    }

    private static string? GetWindowTitle(nint hwnd)
    {
        var length = GetWindowTextLength(hwnd);
        if (length <= 0)
        {
            return null;
        }

        var buffer = new char[length + 1];
        var copied = GetWindowText(hwnd, buffer, buffer.Length);
        return copied <= 0 ? null : new string(buffer, 0, copied);
    }

    private static ScreenRect GetVirtualScreenBounds()
    {
        return new ScreenRect(
            GetSystemMetrics(SmXVirtualScreen),
            GetSystemMetrics(SmYVirtualScreen),
            GetSystemMetrics(SmCxVirtualScreen),
            GetSystemMetrics(SmCyVirtualScreen));
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out PointInt32 point);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(PointInt32 point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out int processId);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW", SetLastError = true)]
    private static extern int GetWindowTextLength(nint hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", SetLastError = true)]
    private static extern int GetWindowText(nint hwnd, [Out] char[] text, int maxCount);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmGetWindowAttribute(
        nint hwnd,
        int attribute,
        out NativeRect rect,
        int attributeSize);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeRect
    {
        public readonly int Left;
        public readonly int Top;
        public readonly int Right;
        public readonly int Bottom;

        public int Width => Right - Left;

        public int Height => Bottom - Top;

        public ScreenRect ToScreenRect()
        {
            return new ScreenRect(Left, Top, Width, Height);
        }
    }
}
