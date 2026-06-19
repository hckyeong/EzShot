namespace EzShot.Core.Capture;

public enum UnitRegionSource
{
    AutomationElement,
    Window,
    Fallback
}

public sealed record UnitRegionCandidate(ScreenRect Bounds, UnitRegionSource Source, string? Name)
{
    private const int MinimumCandidatePixels = 2;

    public static bool TryCreate(
        ScreenRect bounds,
        UnitRegionSource source,
        string? name,
        ScreenRect virtualScreenBounds,
        out UnitRegionCandidate? candidate)
    {
        candidate = null;

        if (bounds.Width < MinimumCandidatePixels || bounds.Height < MinimumCandidatePixels)
        {
            return false;
        }

        var clipped = ClipTo(bounds, virtualScreenBounds);
        if (clipped.Width < MinimumCandidatePixels || clipped.Height < MinimumCandidatePixels)
        {
            return false;
        }

        candidate = new UnitRegionCandidate(clipped, source, string.IsNullOrWhiteSpace(name) ? null : name);
        return true;
    }

    private static ScreenRect ClipTo(ScreenRect bounds, ScreenRect virtualScreenBounds)
    {
        var left = Math.Max(bounds.X, virtualScreenBounds.X);
        var top = Math.Max(bounds.Y, virtualScreenBounds.Y);
        var right = Math.Min(bounds.X + bounds.Width, virtualScreenBounds.X + virtualScreenBounds.Width);
        var bottom = Math.Min(bounds.Y + bounds.Height, virtualScreenBounds.Y + virtualScreenBounds.Height);

        return right <= left || bottom <= top
            ? new ScreenRect(left, top, 0, 0)
            : new ScreenRect(left, top, right - left, bottom - top);
    }
}
