namespace EzShot.Core.Capture;

public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public static ScreenRect FromPoints(int startX, int startY, int endX, int endY)
    {
        var x = Math.Min(startX, endX);
        var y = Math.Min(startY, endY);
        var width = Math.Abs(endX - startX);
        var height = Math.Abs(endY - startY);

        return new ScreenRect(x, y, width, height);
    }

    public ScreenRect ClipTo(ScreenRect bounds)
    {
        var left = Math.Clamp(X, bounds.X, bounds.X + bounds.Width);
        var top = Math.Clamp(Y, bounds.Y, bounds.Y + bounds.Height);
        var right = Math.Clamp(X + Width, bounds.X, bounds.X + bounds.Width);
        var bottom = Math.Clamp(Y + Height, bounds.Y, bounds.Y + bounds.Height);

        return new ScreenRect(
            left,
            top,
            Math.Max(0, right - left),
            Math.Max(0, bottom - top));
    }

    public bool IsTooSmall(int minimumPixels)
    {
        return Width < minimumPixels || Height < minimumPixels;
    }
}
