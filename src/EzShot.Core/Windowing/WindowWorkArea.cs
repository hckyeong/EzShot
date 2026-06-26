namespace EzShot.Core.Windowing;

public readonly record struct WindowWorkArea
{
    public WindowWorkArea(int width, int height)
    {
        if (width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "작업 영역 너비는 0보다 커야 합니다.");
        }

        if (height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, "작업 영역 높이는 0보다 커야 합니다.");
        }

        Width = width;
        Height = height;
    }

    public int Width { get; }

    public int Height { get; }
}
