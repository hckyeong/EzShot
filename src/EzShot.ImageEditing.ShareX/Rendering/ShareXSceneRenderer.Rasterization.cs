using EzShot.ImageEditing.ShareX.Annotations;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

public static partial class ShareXSceneRenderer
{
    // 실제 표시 범위만 원본 해상도로 래스터화하여 직선의 색·점선·그림자를 확정합니다.
    internal static RasterizedDrawingAnnotation RasterizeLine(SKBitmap source, LineAnnotation line)
    {
        var visible = DrawingPreviewState.VisualBounds(line);
        var bounds = new SKRectI(Math.Max(0, (int)Math.Floor(visible.Left)), Math.Max(0, (int)Math.Floor(visible.Top)),
            Math.Min(source.Width, (int)Math.Ceiling(visible.Right)), Math.Min(source.Height, (int)Math.Ceiling(visible.Bottom)));
        if (bounds.Width <= 0 || bounds.Height <= 0)
            throw new InvalidOperationException("확정할 직선의 픽셀 영역이 없습니다.");
        var bitmap = new SKBitmap(bounds.Width, bounds.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.Translate(-bounds.Left, -bounds.Top);
                DrawAnnotation(canvas, source, line);
                canvas.Flush();
            }
            bitmap.SetImmutable();
            return new RasterizedDrawingAnnotation(bitmap, bounds, line.Id, line.ZIndex);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }
}