using System.Runtime.InteropServices;
using EzShot.Core.Capture;
using EzShot.Core.Display;

namespace EzShot.App.Services;

public sealed class DisplayMonitorService
{
    private const uint MonitorInfoPrimary = 0x00000001;

    public IReadOnlyList<DisplayMonitor> GetMonitors()
    {
        var monitors = new List<DisplayMonitor>();

        try
        {
            MonitorEnumProc callback = (monitorHandle, _, _, _) =>
            {
                var info = new MonitorInfo
                {
                    Size = Marshal.SizeOf<MonitorInfo>()
                };

                if (!GetMonitorInfo(monitorHandle, ref info))
                {
                    return true;
                }

                var monitorRect = info.Monitor;
                var bounds = new ScreenRect(
                    monitorRect.Left,
                    monitorRect.Top,
                    monitorRect.Right - monitorRect.Left,
                    monitorRect.Bottom - monitorRect.Top);
                var isPrimary = (info.Flags & MonitorInfoPrimary) == MonitorInfoPrimary;

                monitors.Add(new DisplayMonitor(
                    DisplayMonitor.CreateDisplayName(monitors.Count),
                    bounds,
                    isPrimary));

                return true;
            };

            return EnumDisplayMonitors(nint.Zero, nint.Zero, callback, nint.Zero)
                ? monitors
                : Array.Empty<DisplayMonitor>();
        }
        catch (Exception)
        {
            return Array.Empty<DisplayMonitor>();
        }
    }

    private delegate bool MonitorEnumProc(nint monitorHandle, nint deviceContext, nint clipRect, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(
        nint deviceContext,
        nint clipRect,
        MonitorEnumProc callback,
        nint data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitorHandle, ref MonitorInfo monitorInfo);
}
