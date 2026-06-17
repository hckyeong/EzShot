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

    public bool IsTooSmall(int minimumPixels)
    {
        return Width < minimumPixels || Height < minimumPixels;
    }
}
