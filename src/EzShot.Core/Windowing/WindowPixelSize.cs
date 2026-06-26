namespace EzShot.Core.Windowing;

public readonly record struct WindowPixelSize
{
    public WindowPixelSize(int width, int height)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "창 너비는 0보다 커야 합니다.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, "창 높이는 0보다 커야 합니다.");
        }

        Width = width;
        Height = height;
    }

    public int Width { get; }

    public int Height { get; }
}
