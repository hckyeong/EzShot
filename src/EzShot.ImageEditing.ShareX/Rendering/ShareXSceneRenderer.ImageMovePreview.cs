// ShareX.ImageEditor, Copyright (c) 2007-2026 ShareX Team. GPL-2.0-or-later.
// 기존 합성 순서를 유지하며 이동 표시용 픽셀의 소유권과 예산을 분리합니다.
using EzShot.ImageEditing.ShareX.Annotations;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

public static partial class ShareXSceneRenderer
{
    /// <summary>줌과 독립적인 예산 기반 표시 픽셀을 준비합니다. 호출 중 원본과 주석을 수정하거나 해제하면 안 됩니다.</summary>
    public static ImageMovePreviewLayers CreateImageMovePreview(SKBitmap source,
        IReadOnlyList<Annotation> annotations, Guid movingId, SKRectI region, long byteBudget)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(annotations);
        if (source.Width <= 0 || source.Height <= 0) throw new ArgumentException("원본 비트맵이 비어 있습니다.", nameof(source));
        if (region.Left < 0 || region.Top < 0 || region.Right > source.Width || region.Bottom > source.Height
            || region.Width <= 0 || region.Height <= 0) throw new ArgumentOutOfRangeException(nameof(region));
        if (byteBudget < 1024) throw new ArgumentOutOfRangeException(nameof(byteBudget));
        var ordered = annotations.Where(item => item is not (SpotlightAnnotation or CropAnnotation or CutOutAnnotation))
            .OrderBy(item => item.ZIndex).ToArray();
        int index = Array.FindIndex(ordered, item => item.Id == movingId);
        if (index < 0 || ordered[index] is not ImageAnnotation moving)
            throw new ArgumentException("이동할 이미지 주석을 찾을 수 없습니다.", nameof(movingId));
        if (moving.ImageBitmap == null) throw new InvalidOperationException("이미지 주석의 비트맵이 준비되지 않았습니다.");
        var movingBounds = GetImageMoveBounds(moving);
        bool hasAbove = index < ordered.Length - 1;
        double pixels = (double)region.Width * region.Height * (hasAbove ? 2 : 1)
            + (double)movingBounds.Width * movingBounds.Height;
        float scale = (float)Math.Min(1, Math.Sqrt(byteBudget / (pixels * 4)));
        while (GetPreviewByteCount(region, movingBounds, hasAbove, scale) > byteBudget) scale *= 0.99f;
        ValidatePreviewWorkingMemory(source, annotations, GetPreviewByteCount(region, movingBounds, hasAbove, scale));
        SKBitmap? below = null, above = null, movingBitmap = null;
        try
        {
            below = RenderPreviewLayer(source, ordered.Take(index), region, scale, annotations);
            if (hasAbove) above = RenderPreviewLayer(source, ordered.Skip(index + 1), region, scale, null);
            movingBitmap = RenderPreviewLayer(source, [moving], movingBounds, scale, null);
            return new ImageMovePreviewLayers(below, above, movingBitmap, region, movingBounds, scale);
        }
        catch
        {
            below?.Dispose();
            above?.Dispose();
            movingBitmap?.Dispose();
            throw;
        }
    }

    /// <summary>원본·확정 픽셀·효과의 최대 동시 작업량을 합산하여 512MiB 초과를 준비 전에 거부합니다.</summary>
    private static void ValidatePreviewWorkingMemory(SKBitmap source, IReadOnlyList<Annotation> annotations, long previewBytes)
    {
        double resident = (double)source.RowBytes * source.Height + previewBytes;
        var bitmaps = new HashSet<SKBitmap> { source };
        double transient = previewBytes;
        foreach (var annotation in annotations)
        {
            SKBitmap? existing = annotation switch { ImageAnnotation image => image.ImageBitmap,
                BaseEffectAnnotation effect => effect.EffectBitmap, RasterizedDrawingAnnotation raster => raster.Bitmap, _ => null };
            if (existing != null && bitmaps.Add(existing)) resident += (double)existing.RowBytes * existing.Height;
            if (annotation is SpotlightAnnotation spotlight && spotlight.BlurAmount > 0)
            {
                double padding = Math.Ceiling(spotlight.BlurAmount * 3d) * 2;
                transient = Math.Max(transient, 4 * 4d * (source.Width + padding) * (source.Height + padding));
            }
            if (annotation is not BaseEffectAnnotation effectAnnotation) continue;
            var bounds = effectAnnotation.GetBounds();
            if (!EffectRegionValidation.HasRenderablePixels(bounds)) continue;
            double regionBytes = (double)bounds.Width * bounds.Height * 4;
            double work = regionBytes * 3;
            if (effectAnnotation is BlurAnnotation blur)
            {
                double padding = Math.Ceiling(Math.Max(0, blur.Amount) * 3d) * 2;
                double width = blur.RotationAngle == 0 ? Math.Min(source.Width, bounds.Width) : source.Width;
                double height = blur.RotationAngle == 0 ? Math.Min(source.Height, bounds.Height) : source.Height;
                work += 4 * 4d * (width + padding) * (height + padding);
            }
            else if (effectAnnotation.RotationAngle != 0)
                work += (double)source.Width * source.Height * 8;
            transient = Math.Max(transient, work);
        }
        if (!double.IsFinite(resident + transient) || resident + transient > 512L * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(annotations), "이미지 이동 표시와 효과 계산에 필요한 메모리가 최대 512MiB를 초과합니다.");
    }

    /// <summary>이동 이미지의 회전과 그림자를 포함하는 원본 좌표 경계를 계산합니다.</summary>
    private static SKRectI GetImageMoveBounds(ImageAnnotation image)
    {
        var bounds = image.GetBounds();
        if (!float.IsFinite(bounds.Left) || !float.IsFinite(bounds.Top) || !float.IsFinite(bounds.Right)
            || !float.IsFinite(bounds.Bottom) || bounds.Width <= 0 || bounds.Height <= 0
            || !float.IsFinite(image.RotationAngle)) throw new ArgumentException("이미지 주석 경계가 유효하지 않습니다.", nameof(image));
        if (image.ShadowEnabled)
        {
            if (!double.IsFinite(image.ShadowBlurRadius) || !double.IsFinite(image.ShadowOffsetX)
                || !double.IsFinite(image.ShadowOffsetY)) throw new ArgumentException("그림자 경계가 유효하지 않습니다.", nameof(image));
            // 가우시안 필터의 유효 반경과 보간 가장자리 여유를 함께 보존합니다.
            float padding = (float)Math.Ceiling(Math.Max(0, image.ShadowBlurRadius) * 2) + 2;
            var shadow = bounds;
            shadow.Offset((float)image.ShadowOffsetX, (float)image.ShadowOffsetY);
            shadow.Inflate(padding, padding);
            bounds = SKRect.Union(bounds, shadow);
        }
        var original = image.GetBounds();
        bounds = SKMatrix.CreateRotationDegrees(image.RotationAngle, original.MidX, original.MidY).MapRect(bounds);
        bounds.Inflate(2, 2);
        // 좌표 차와 픽셀 크기 계산이 정수 범위를 넘지 않도록 할당 전에 거부합니다.
        if (!float.IsFinite(bounds.Left) || !float.IsFinite(bounds.Top) || !float.IsFinite(bounds.Right)
            || !float.IsFinite(bounds.Bottom) || bounds.Left < -100000000 || bounds.Top < -100000000
            || bounds.Right > 100000000 || bounds.Bottom > 100000000)
            throw new ArgumentException("표시 캐시에서 지원하는 이미지 경계를 초과했습니다.", nameof(image));
        return new SKRectI((int)MathF.Floor(bounds.Left), (int)MathF.Floor(bounds.Top),
            (int)MathF.Ceiling(bounds.Right), (int)MathF.Ceiling(bounds.Bottom));
    }

    /// <summary>반올림한 실제 비트맵 크기로 모든 표시 레이어의 바이트 수를 계산합니다.</summary>
    private static long GetPreviewByteCount(SKRectI region, SKRectI moving, bool hasAbove, float scale)
    {
        return checked(4L * ((long)Math.Ceiling(region.Width * (double)scale) * (long)Math.Ceiling(region.Height * (double)scale)
            * (hasAbove ? 2 : 1) + (long)Math.Ceiling(moving.Width * (double)scale) * (long)Math.Ceiling(moving.Height * (double)scale)));
    }

    /// <summary>원본 좌표 영역의 정지 또는 이동 레이어를 독립적인 표시 비트맵으로 그립니다.</summary>
    private static SKBitmap RenderPreviewLayer(SKBitmap source, IEnumerable<Annotation> annotations,
        SKRectI region, float scale, IReadOnlyList<Annotation>? background)
    {
        var bitmap = new SKBitmap((int)Math.Ceiling(region.Width * (double)scale),
            (int)Math.Ceiling(region.Height * (double)scale), SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(scale);
            canvas.Translate(-region.Left, -region.Top);
            if (background != null)
            {
                canvas.DrawBitmap(source, 0, 0);
                DrawSpotlights(canvas, source, background.OfType<SpotlightAnnotation>().ToArray());
            }
            foreach (var annotation in annotations) DrawAnnotation(canvas, source, annotation);
            canvas.Flush();
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }
}
