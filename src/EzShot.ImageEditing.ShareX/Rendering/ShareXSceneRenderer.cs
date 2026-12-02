// ShareX.ImageEditor, Copyright (c) 2007-2026 ShareX Team.
// GPL-2.0-or-later; 원본 라이선스는 third_party/sharex-image-editor/LICENSE을 참조하세요.
// 고정 원본 651b1d8de4bc1f874790870560314670cd038684의 표시 규칙을 Skia로 이식했습니다.
using EzShot.ImageEditing.ShareX.Annotations;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

public static partial class ShareXSceneRenderer
{
    /// <summary>원본을 보존하고 선택 전용 주석을 제외하여 저장과 미리보기의 합성 비트맵을 반환합니다.</summary>
    public static SKBitmap Render(SKBitmap source, IReadOnlyList<Annotation> annotations)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(annotations);
        var result = new SKBitmap(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            using var canvas = new SKCanvas(result);
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(source, 0, 0);
            DrawSpotlights(canvas, source, annotations.OfType<SpotlightAnnotation>().ToArray());
            foreach (var annotation in annotations.OrderBy(item => item.ZIndex))
            {
                if (annotation is SpotlightAnnotation or CropAnnotation or CutOutAnnotation) continue;
                DrawAnnotation(canvas, source, annotation);
            }
            canvas.Flush();
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    /// <summary>회전과 그림자를 격리하고 편집 주석 및 확정된 픽셀의 실제 콘텐츠를 그립니다.</summary>
    private static void DrawAnnotation(SKCanvas canvas, SKBitmap source, Annotation annotation)
    {
        int restore = canvas.Save();
        try
        {
            var bounds = annotation.GetBounds();
            if (annotation is not (ArrowAnnotation or LineAnnotation or FreehandAnnotation or NumberAnnotation or SmartEraserAnnotation))
                canvas.RotateDegrees(annotation.RotationAngle, bounds.MidX, bounds.MidY);
            using var shadow = CreateShadow(annotation);
            if (shadow != null) canvas.SaveLayer(shadow);
            switch (annotation)
            {
                case SmartEraserAnnotation eraser: DrawEraser(canvas, eraser); break;
                case RectangleAnnotation rectangle:
                    using (var path = new SKPath())
                    {
                        path.AddRoundRect(bounds, Math.Max(0, rectangle.CornerRadius), Math.Max(0, rectangle.CornerRadius));
                        DrawShape(canvas, path, rectangle, rectangle.BorderStyle);
                    }
                    break;
                case EllipseAnnotation ellipse:
                    using (var path = new SKPath())
                    {
                        path.AddOval(bounds);
                        DrawShape(canvas, path, ellipse, ellipse.BorderStyle);
                    }
                    break;
                case ArrowAnnotation arrow: DrawArrow(canvas, arrow); break;
                case LineAnnotation line:
                    using (var path = CreateLinePath(line))
                    using (var paint = CreateStroke(line, line.BorderStyle)) canvas.DrawPath(path, paint);
                    break;
                case FreehandAnnotation freehand: DrawFreehand(canvas, freehand); break;
                case NumberAnnotation number: DrawNumber(canvas, number); break;
                case TextAnnotation text: DrawTextAnnotation(canvas, text); break;
                case SpeechBalloonAnnotation balloon: DrawBalloon(canvas, balloon); break;
                case BaseEffectAnnotation effect: DrawEffect(canvas, source, effect); break;
                case RasterizedDrawingAnnotation raster:
                    using (var rasterImage = SKImage.FromBitmap(raster.Bitmap))
                        canvas.DrawImage(rasterImage, bounds, new SKSamplingOptions(SKFilterMode.Nearest));
                    break;
                case ImageAnnotation image:
                    if (image.ImageBitmap == null) throw new InvalidOperationException("이미지 주석의 비트맵이 준비되지 않았습니다.");
                    using (var bitmapImage = SKImage.FromBitmap(image.ImageBitmap))
                        canvas.DrawImage(bitmapImage, bounds, new SKSamplingOptions(SKCubicResampler.Mitchell));
                    break;
                default: throw new NotSupportedException($"합성할 수 없는 주석 유형입니다: {annotation.GetType().Name}");
            }
        }
        finally { canvas.RestoreToCount(restore); }
    }

    /// <summary>원본의 전체 배경 스포트라이트 계층을 한 번만 합성합니다.</summary>
    private static void DrawSpotlights(SKCanvas canvas, SKBitmap source, IReadOnlyList<SpotlightAnnotation> spotlights)
    {
        if (spotlights.Count == 0) return;
        int restore = canvas.SaveLayer();
        try
        {
            float blurAmount = spotlights.Max(item => item.BlurAmount);
            if (blurAmount > 0)
            {
                using var blurred = BlurAnnotation.CreateBlurredSourceCache(source, blurAmount);
                if (blurred != null) canvas.DrawBitmap(blurred, 0, 0);
            }
            using var darken = new SKPaint { Color = new SKColor(0, 0, 0, spotlights.Max(item => item.DarkenOpacity)), IsAntialias = true };
            canvas.DrawRect(new SKRect(0, 0, source.Width, source.Height), darken);
            using var clear = new SKPaint { BlendMode = SKBlendMode.Clear, IsAntialias = true };
            foreach (var spotlight in spotlights)
            {
                if (spotlight.IsEllipse) canvas.DrawOval(spotlight.GetBounds(), clear);
                else canvas.DrawRect(spotlight.GetBounds(), clear);
            }
        }
        finally { canvas.RestoreToCount(restore); }
    }

    /// <summary>유효 픽셀 영역의 효과 복제본을 계산하여 편집 모델의 캐시를 보존합니다.</summary>
    private static void DrawEffect(SKCanvas canvas, SKBitmap source, BaseEffectAnnotation annotation)
    {
        if (!EffectRegionValidation.HasRenderablePixels(annotation.GetBounds())) return;
        using var effect = (BaseEffectAnnotation)annotation.Clone();
        effect.UpdateEffect(source);
        if (effect.EffectBitmap == null) throw new InvalidOperationException("효과 비트맵 생성에 실패했습니다.");
        var bounds = effect.GetBounds();
        int restore = canvas.Save();
        try
        {
            if (effect is MagnifyAnnotation { IsEllipse: true })
            {
                using var clip = new SKPath();
                clip.AddOval(bounds);
                canvas.ClipPath(clip, antialias: true);
            }
            canvas.DrawBitmap(effect.EffectBitmap, bounds);
        }
        finally { canvas.RestoreToCount(restore); }
    }

    /// <summary>단색 또는 가장자리 픽셀을 확장하는 원본 지우개 채우기를 그립니다.</summary>
    private static void DrawEraser(SKCanvas canvas, SmartEraserAnnotation annotation)
    {
        if (annotation.FillMode == SmartEraserFillMode.SolidColor || annotation.EdgePixels is not { Length: > 0 } pixels)
        {
            using var paint = new SKPaint { Color = SKColor.Parse(annotation.FillColor) };
            canvas.DrawRect(annotation.GetBounds(), paint);
            return;
        }
        bool vertical = annotation.FillMode == SmartEraserFillMode.StretchVertically;
        using var edge = new SKBitmap(vertical ? pixels.Length : 1, vertical ? 1 : pixels.Length);
        for (int i = 0; i < pixels.Length; i++) edge.SetPixel(vertical ? i : 0, vertical ? 0 : i, SmartEraserAnnotation.UnpackColor(pixels[i]));
        using var image = SKImage.FromBitmap(edge);
        canvas.DrawImage(image, annotation.GetBounds(), new SKSamplingOptions(SKFilterMode.Nearest));
    }

    /// <summary>도형의 채우기 뒤에 원본 굵기와 점선 외곽선을 그립니다.</summary>
    private static void DrawShape(SKCanvas canvas, SKPath path, Annotation annotation, BorderStyle style = BorderStyle.Solid)
    {
        using var fill = new SKPaint { Color = SKColor.Parse(annotation.FillColor), IsAntialias = true };
        canvas.DrawPath(path, fill);
        if (annotation.StrokeWidth <= 0) return;
        using var stroke = CreateStroke(annotation, style);
        canvas.DrawPath(path, stroke);
    }

    /// <summary>원본 점선 배율과 선 끝 모양을 적용한 펜을 생성합니다.</summary>
    private static SKPaint CreateStroke(Annotation annotation, BorderStyle style = BorderStyle.Solid)
    {
        var paint = new SKPaint { Color = SKColor.Parse(annotation.StrokeColor), IsAntialias = true, Style = SKPaintStyle.Stroke,
            StrokeWidth = annotation.StrokeWidth, StrokeJoin = SKStrokeJoin.Round,
            StrokeCap = style == BorderStyle.Solid ? SKStrokeCap.Round : SKStrokeCap.Butt };
        float[]? intervals = style switch
        {
            BorderStyle.Dash => [3, 1], BorderStyle.Dot => [1, 1], BorderStyle.DashDot => [3, 1, 1, 1],
            BorderStyle.DashDotDot => [3, 1, 1, 1, 1, 1], _ => null
        };
        if (intervals != null && annotation.StrokeWidth > 0)
        {
            using var dash = SKPathEffect.CreateDash(intervals.Select(value => value * annotation.StrokeWidth).ToArray(), 0);
            paint.PathEffect = dash;
        }
        return paint;
    }

    /// <summary>한 주석 전체의 알파로 그림자를 만들어 겹치는 부분의 중복 그림자를 방지합니다.</summary>
    private static SKPaint? CreateShadow(Annotation annotation)
    {
        if (!annotation.ShadowEnabled || annotation is BaseEffectAnnotation or SmartEraserAnnotation) return null;
        var color = SKColor.Parse(annotation.ShadowColor);
        color = color.WithAlpha((byte)Math.Clamp(Math.Round(color.Alpha * annotation.ShadowOpacity), 0, 255));
        using var filter = SKImageFilter.CreateDropShadow((float)annotation.ShadowOffsetX, (float)annotation.ShadowOffsetY,
            (float)Math.Max(0, annotation.ShadowBlurRadius) / 2, (float)Math.Max(0, annotation.ShadowBlurRadius) / 2, color);
        return new SKPaint { ImageFilter = filter };
    }

    /// <summary>원본 곡선 제어점을 사용하여 선 경로를 만듭니다.</summary>
    private static SKPath CreateLinePath(ICurvedSegmentAnnotation annotation)
    {
        var path = new SKPath();
        path.MoveTo(annotation.StartPoint);
        if (CurvedSegmentHelper.HasCurve(annotation)) path.QuadTo(CurvedSegmentHelper.GetQuadraticControlPoint(annotation), annotation.EndPoint);
        else path.LineTo(annotation.EndPoint);
        return path;
    }

    /// <summary>원본 자유 곡선의 중간점 기반 이차 베지어 보간을 적용합니다.</summary>
    private static void DrawFreehand(SKCanvas canvas, FreehandAnnotation annotation)
    {
        var points = annotation.Points;
        if (points.Count < 2) return;
        using var path = new SKPath();
        path.MoveTo(points[0]);
        if (points.Count > 2)
        {
            path.LineTo(CurvedSegmentHelper.GetMidpoint(points[0], points[1]));
            for (int i = 1; i < points.Count - 1; i++) path.QuadTo(points[i], CurvedSegmentHelper.GetMidpoint(points[i], points[i + 1]));
        }
        path.LineTo(points[^1]);
        using var paint = CreateStroke(annotation, annotation.BorderStyle);
        canvas.DrawPath(path, paint);
    }
}
