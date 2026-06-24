namespace EzShot.Core.ImageEditing;

public readonly record struct ImageEditRect(double X, double Y, double Width, double Height)
{
    public static ImageEditRect FromPoints(ImageEditPoint start, ImageEditPoint end)
    {
        var x = Math.Min(start.X, end.X);
        var y = Math.Min(start.Y, end.Y);
        var width = Math.Abs(end.X - start.X);
        var height = Math.Abs(end.Y - start.Y);

        if (width < 1 || height < 1)
        {
            throw new ArgumentException("편집 영역은 최소 1픽셀 이상이어야 합니다.");
        }

        return new ImageEditRect(x, y, width, height);
    }
}
