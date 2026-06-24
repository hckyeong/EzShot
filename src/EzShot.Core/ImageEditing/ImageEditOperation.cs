namespace EzShot.Core.ImageEditing;

public sealed record ImageEditOperation(
    ImageEditTool Tool,
    string Color,
    double Thickness,
    IReadOnlyList<ImageEditPoint> Points,
    string? Text = null,
    double FontSize = 0)
{
    public static ImageEditOperation CreateStroke(
        ImageEditTool tool,
        string color,
        double thickness,
        IEnumerable<ImageEditPoint> points)
    {
        if (tool is not (ImageEditTool.Pen or ImageEditTool.Highlighter or ImageEditTool.PixelEraser))
        {
            throw new ArgumentException("스트로크 작업은 펜, 형광펜 또는 픽셀 지우개 도구만 사용할 수 있습니다.", nameof(tool));
        }

        return Create(tool, color, thickness, points, null, 0);
    }

    public static ImageEditOperation CreateRectangle(
        string color,
        double thickness,
        ImageEditPoint start,
        ImageEditPoint end)
    {
        ValidateBoundingRect(start, end);
        return Create(ImageEditTool.Rectangle, color, thickness, new[] { start, end }, null, 0);
    }

    public static ImageEditOperation CreateEllipse(
        string color,
        double thickness,
        ImageEditPoint start,
        ImageEditPoint end)
    {
        ValidateBoundingRect(start, end);
        return Create(ImageEditTool.Ellipse, color, thickness, new[] { start, end }, null, 0);
    }

    public static ImageEditOperation CreateArrow(
        string color,
        double thickness,
        ImageEditPoint start,
        ImageEditPoint end)
    {
        return Create(ImageEditTool.Arrow, color, thickness, new[] { start, end }, null, 0);
    }

    public static ImageEditOperation CreateText(
        string text,
        string color,
        double fontSize,
        ImageEditPoint position)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("텍스트는 비어 있을 수 없습니다.", nameof(text));
        }

        if (fontSize < 8)
        {
            throw new ArgumentOutOfRangeException(nameof(fontSize), "텍스트 크기는 8 이상이어야 합니다.");
        }

        return Create(ImageEditTool.Text, color, 1, new[] { position }, text, fontSize);
    }

    private static ImageEditOperation Create(
        ImageEditTool tool,
        string color,
        double thickness,
        IEnumerable<ImageEditPoint> points,
        string? text,
        double fontSize)
    {
        if (string.IsNullOrWhiteSpace(color))
        {
            throw new ArgumentException("색상 값은 비어 있을 수 없습니다.", nameof(color));
        }

        if (thickness <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(thickness), "선 두께는 0보다 커야 합니다.");
        }

        var pointList = points.ToArray();
        if (tool == ImageEditTool.Text)
        {
            if (pointList.Length != 1)
            {
                throw new ArgumentException("텍스트 작업에는 좌표 하나만 필요합니다.", nameof(points));
            }
        }
        else if (pointList.Length < 2)
        {
            throw new ArgumentException("편집 작업에는 최소 두 개의 좌표가 필요합니다.", nameof(points));
        }

        return new ImageEditOperation(tool, color, thickness, pointList, text, fontSize);
    }

    private static void ValidateBoundingRect(ImageEditPoint start, ImageEditPoint end)
    {
        _ = ImageEditRect.FromPoints(start, end);
    }
}
