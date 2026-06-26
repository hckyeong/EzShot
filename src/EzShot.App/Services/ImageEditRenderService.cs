using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using EzShot.Core.ImageEditing;

namespace EzShot.App.Services;

public sealed class ImageEditRenderService
{
    private const string PrimaryTextFontFamily = "Noto Sans";
    private const string FallbackTextFontFamily = "Segoe UI";

    public byte[] RenderPng(byte[] sourcePngBytes, ImageEditDocument document, bool applyCrop = true)
    {
        ArgumentNullException.ThrowIfNull(sourcePngBytes);
        ArgumentNullException.ThrowIfNull(document);

        if (sourcePngBytes.Length == 0)
        {
            throw new ArgumentException("편집할 이미지 데이터가 비어 있습니다.", nameof(sourcePngBytes));
        }

        using var inputStream = new MemoryStream(sourcePngBytes);
        using var source = new Bitmap(inputStream);
        using var editLayer = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using (var editGraphics = Graphics.FromImage(editLayer))
        {
            editGraphics.SmoothingMode = SmoothingMode.AntiAlias;
            editGraphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            editGraphics.Clear(Color.Transparent);

            foreach (var operation in document.Operations)
            {
                DrawOperation(editGraphics, operation);
            }
        }

        using var composed = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(composed))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.DrawImage(source, 0, 0, source.Width, source.Height);
            graphics.DrawImage(editLayer, 0, 0, source.Width, source.Height);
        }

        using var finalBitmap = applyCrop && document.CropRect is { } cropRect
            ? CropBitmap(composed, cropRect)
            : new Bitmap(composed);
        using var outputStream = new MemoryStream();
        finalBitmap.Save(outputStream, ImageFormat.Png);
        return outputStream.ToArray();
    }

    private static void DrawOperation(Graphics graphics, ImageEditOperation operation)
    {
        switch (operation.Tool)
        {
            case ImageEditTool.Pen:
            case ImageEditTool.Highlighter:
                DrawStroke(graphics, operation);
                break;
            case ImageEditTool.PixelEraser:
                DrawPixelEraser(graphics, operation);
                break;
            case ImageEditTool.Rectangle:
                DrawRectangle(graphics, operation);
                break;
            case ImageEditTool.Ellipse:
                DrawEllipse(graphics, operation);
                break;
            case ImageEditTool.Arrow:
                DrawArrow(graphics, operation);
                break;
            case ImageEditTool.Text:
                DrawText(graphics, operation);
                break;
            case ImageEditTool.StrokeEraser:
                break;
        }
    }

    private static void DrawStroke(Graphics graphics, ImageEditOperation operation)
    {
        var points = operation.Points.Select(ToPointF).ToArray();
        if (points.Length < 2)
        {
            return;
        }

        using var pen = CreatePen(operation);
        graphics.DrawLines(pen, points);
    }

    private static void DrawPixelEraser(Graphics graphics, ImageEditOperation operation)
    {
        var points = operation.Points.Select(ToPointF).ToArray();
        if (points.Length < 2)
        {
            return;
        }

        var state = graphics.Save();
        try
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            using var pen = new Pen(Color.Transparent, (float)operation.Thickness)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            graphics.DrawLines(pen, points);
        }
        finally
        {
            graphics.Restore(state);
        }
    }

    private static void DrawRectangle(Graphics graphics, ImageEditOperation operation)
    {
        using var pen = CreatePen(operation);
        var rect = ImageEditRect.FromPoints(operation.Points[0], operation.Points[1]);
        graphics.DrawRectangle(pen, (float)rect.X, (float)rect.Y, (float)rect.Width, (float)rect.Height);
    }

    private static void DrawEllipse(Graphics graphics, ImageEditOperation operation)
    {
        using var pen = CreatePen(operation);
        var rect = ImageEditRect.FromPoints(operation.Points[0], operation.Points[1]);
        graphics.DrawEllipse(pen, (float)rect.X, (float)rect.Y, (float)rect.Width, (float)rect.Height);
    }

    private static void DrawArrow(Graphics graphics, ImageEditOperation operation)
    {
        using var pen = CreatePen(operation);
        var start = ToPointF(operation.Points[0]);
        var end = ToPointF(operation.Points[1]);
        graphics.DrawLine(pen, start, end);

        var angle = Math.Atan2(end.Y - start.Y, end.X - start.X);
        var headLength = Math.Max(10f, (float)operation.Thickness * 4f);
        const double HeadAngle = Math.PI / 7d;
        var first = new PointF(
            end.X - (float)(Math.Cos(angle - HeadAngle) * headLength),
            end.Y - (float)(Math.Sin(angle - HeadAngle) * headLength));
        var second = new PointF(
            end.X - (float)(Math.Cos(angle + HeadAngle) * headLength),
            end.Y - (float)(Math.Sin(angle + HeadAngle) * headLength));

        graphics.DrawLine(pen, end, first);
        graphics.DrawLine(pen, end, second);
    }

    private static void DrawText(Graphics graphics, ImageEditOperation operation)
    {
        using var brush = new SolidBrush(ColorTranslator.FromHtml(operation.Color));
        using var font = CreateTextFont((float)operation.FontSize);
        graphics.DrawString(operation.Text ?? string.Empty, font, brush, ToPointF(operation.Points[0]));
    }

    private static Bitmap CropBitmap(Bitmap source, ImageEditRect cropRect)
    {
        var x = Math.Clamp((int)Math.Round(cropRect.X), 0, source.Width - 1);
        var y = Math.Clamp((int)Math.Round(cropRect.Y), 0, source.Height - 1);
        var width = Math.Clamp((int)Math.Round(cropRect.Width), 1, source.Width - x);
        var height = Math.Clamp((int)Math.Round(cropRect.Height), 1, source.Height - y);

        return source.Clone(new Rectangle(x, y, width, height), PixelFormat.Format32bppArgb);
    }

    private static Pen CreatePen(ImageEditOperation operation)
    {
        var color = ColorTranslator.FromHtml(operation.Color);
        if (operation.Tool == ImageEditTool.Highlighter)
        {
            color = Color.FromArgb(96, color);
        }

        return new Pen(color, (float)operation.Thickness)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
    }

    private static Font CreateTextFont(float size)
    {
        try
        {
            return new Font(PrimaryTextFontFamily, size, FontStyle.Regular, GraphicsUnit.Pixel);
        }
        catch (ArgumentException)
        {
            return new Font(FallbackTextFontFamily, size, FontStyle.Regular, GraphicsUnit.Pixel);
        }
    }

    private static PointF ToPointF(ImageEditPoint point)
    {
        return new PointF((float)point.X, (float)point.Y);
    }
}
