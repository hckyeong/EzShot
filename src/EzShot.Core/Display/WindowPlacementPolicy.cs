using EzShot.Core.Capture;

namespace EzShot.Core.Display;

public static class WindowPlacementPolicy
{
    private const int MinimumVisiblePixels = 80;

    public static ScreenRect ResolveVisibleBounds(
        ScreenRect requestedWindowBounds,
        IReadOnlyList<DisplayMonitor> monitors)
    {
        if (requestedWindowBounds.Width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedWindowBounds), "창 너비는 0보다 커야 합니다.");
        }

        if (requestedWindowBounds.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedWindowBounds), "창 높이는 0보다 커야 합니다.");
        }

        if (monitors.Count == 0 || HasMinimumVisibleArea(requestedWindowBounds, monitors))
        {
            return requestedWindowBounds;
        }

        var targetMonitor = monitors.FirstOrDefault(monitor => monitor.IsPrimary) ?? monitors[0];
        return CenterInside(requestedWindowBounds, targetMonitor.Bounds);
    }

    private static bool HasMinimumVisibleArea(ScreenRect windowBounds, IReadOnlyList<DisplayMonitor> monitors)
    {
        return monitors.Any(monitor =>
        {
            var intersectionWidth = GetIntersectionLength(
                windowBounds.X,
                windowBounds.X + windowBounds.Width,
                monitor.Bounds.X,
                monitor.Bounds.X + monitor.Bounds.Width);
            var intersectionHeight = GetIntersectionLength(
                windowBounds.Y,
                windowBounds.Y + windowBounds.Height,
                monitor.Bounds.Y,
                monitor.Bounds.Y + monitor.Bounds.Height);

            return intersectionWidth >= MinimumVisiblePixels && intersectionHeight >= MinimumVisiblePixels;
        });
    }

    private static int GetIntersectionLength(int firstStart, int firstEnd, int secondStart, int secondEnd)
    {
        return Math.Max(0, Math.Min(firstEnd, secondEnd) - Math.Max(firstStart, secondStart));
    }

    private static ScreenRect CenterInside(ScreenRect windowBounds, ScreenRect monitorBounds)
    {
        var x = monitorBounds.X + Math.Max(0, (monitorBounds.Width - windowBounds.Width) / 2);
        var y = monitorBounds.Y + Math.Max(0, (monitorBounds.Height - windowBounds.Height) / 2);

        return new ScreenRect(x, y, windowBounds.Width, windowBounds.Height);
    }
}
