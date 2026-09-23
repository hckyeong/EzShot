using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

public static partial class ShareXSceneRenderer
{
    /// <summary>정지 장면을 한 번 준비하고 현재 주석만 독립 투명 타일로 갱신합니다.</summary>
    public static DrawingPreviewState CreateDrawingPreview(SKBitmap source, IReadOnlyList<Annotation> annotations,
        Guid drawingId, SKRectI region, long byteBudget, int tileSize = 256, bool reuseBelow = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(annotations);
        if (region.Width <= 0 || region.Height <= 0 || region.Left < 0 || region.Top < 0
            || region.Right > source.Width || region.Bottom > source.Height) throw new ArgumentOutOfRangeException(nameof(region));
        if (byteBudget < 1024 || tileSize <= 0 || tileSize > 4096) throw new ArgumentOutOfRangeException(nameof(byteBudget));
        var ordered = annotations.Where(a => a is not (SpotlightAnnotation or CropAnnotation or CutOutAnnotation)).OrderBy(a => a.ZIndex).ToArray();
        int index = Array.FindIndex(ordered, a => a.Id == drawingId);
        if (index < 0 || ordered[index] is SmartEraserAnnotation || ordered[index] is not (FreehandAnnotation or RectangleAnnotation or EllipseAnnotation or LineAnnotation or ArrowAnnotation))
            throw new ArgumentException("그리기 주석을 찾을 수 없습니다.", nameof(drawingId));
        bool aboveRequired = index + 1 < ordered.Length;
        bool belowRequired = !reuseBelow || aboveRequired;
        float scale = 1;
        int shadowPadding = DrawingPreviewState.GetShadowPadding(ordered[index], scale);
        while (DrawingPreviewState.CalculateReservedBytes(region, scale, tileSize, belowRequired, aboveRequired, shadowPadding) > byteBudget)
        {
            scale *= 0.9f;
            shadowPadding = DrawingPreviewState.GetShadowPadding(ordered[index], scale);
            if (scale < 0.000001f) throw new ArgumentOutOfRangeException(nameof(byteBudget), "최소 표시 캐시 예산이 부족합니다.");
        }
        long reserved = DrawingPreviewState.CalculateReservedBytes(region, scale, tileSize, belowRequired, aboveRequired, shadowPadding);
        ValidatePreviewWorkingMemory(source, annotations, reserved);
        SKBitmap? below = null, above = null;
        try
        {
            if (belowRequired) below = RenderPreviewLayer(source, ordered.Take(index), region, scale, annotations);
            if (aboveRequired) above = RenderPreviewLayer(source, ordered.Skip(index + 1), region, scale, null);
            return new DrawingPreviewState(below, above, region, scale, tileSize, byteBudget, reserved, drawingId,
                (canvas, annotation) => DrawAnnotation(canvas, source, annotation));
        }
        catch { below?.Dispose(); above?.Dispose(); throw; }
    }
}
