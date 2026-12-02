using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

public static partial class ShareXSceneRenderer
{
    // 영상 텍스트의 경계를 실제 출력에 사용하는 글꼴 조판과 여백으로 맞춥니다.
    public static VideoEffect FitVideoEffectText(VideoEffect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        if (effect.Kind != VideoEffectKind.Text) return effect;
        var annotation = new TextAnnotation
        {
            Text = effect.Style.Text, FontFamily = effect.Style.FontFamily, FontSize = (float)effect.Style.FontSize,
            HorizontalAlignment = Enum.Parse<TextHorizontalAlignment>(effect.Style.TextAlignment), IsBold = false, StrokeWidth = 0,
            StartPoint = new SKPoint((float)effect.X, (float)effect.Y),
            EndPoint = new SKPoint((float)(effect.X + effect.Width), (float)(effect.Y + effect.Height))
        };
        FitTextBounds(annotation);
        var bounds = annotation.GetBounds();
        return effect with { Width = bounds.Width, Height = bounds.Height };
    }

    // 영상 도형과 효과 마스크를 기존 이미지 편집기의 그리기 규칙으로 필요한 영역에만 저장합니다.
    public static void WriteVideoEffectPng(VideoEffect effect, int width, int height, double scaleX, double scaleY,
        double offsetX, double offsetY, string path)
    {
        using var bitmap = CreateVideoEffectBitmap(effect, width, height, scaleX, scaleY, offsetX, offsetY);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        using var output = File.Create(path);
        png.SaveTo(output);
    }

    // 기존 PNG와 같은 독립 알파 픽셀을 파일 없이 Rust 영상 합성기로 전달합니다.
    public static byte[] RenderVideoEffectPixels(VideoEffect effect, int width, int height, double scaleX, double scaleY,
        double offsetX, double offsetY)
    {
        using var bitmap = CreateVideoEffectBitmap(effect, width, height, scaleX, scaleY, offsetX, offsetY);
        var pixels = bitmap.GetPixelSpan().ToArray();
        NativeBackend.UnpremultiplyRaster(pixels, new(width, height, bitmap.RowBytes, NativePixelAlpha.Premultiplied));
        return pixels;
    }

    // 파일 출력과 메모리 출력이 같은 배치·불투명도·도형 그리기 경로를 사용하게 합니다.
    private static SKBitmap CreateVideoEffectBitmap(VideoEffect effect, int width, int height, double scaleX, double scaleY,
        double offsetX, double offsetY)
    {
        if (width <= 0 || height <= 0 || (long)width * height > 67_108_864)
            throw new ArgumentOutOfRangeException(nameof(width), "효과 비트맵 크기가 허용 범위를 벗어납니다.");
        var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Transparent);
            canvas.Translate((float)offsetX, (float)offsetY);
            canvas.Scale((float)scaleX, (float)scaleY);
            DrawVideoEffect(canvas, bitmap, effect);
            canvas.Flush();
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    // 저장과 메모리 미리보기에서 동일한 도형 및 마스크 래스터를 그립니다.
    internal static void DrawVideoEffect(SKCanvas canvas, SKBitmap bitmap, VideoEffect effect)
    {
        var style = effect.Style;
        var bounds = SKRect.Create(0, 0, (float)effect.Width, (float)effect.Height);
        if (effect.Kind is VideoEffectKind.Blur or VideoEffectKind.Mosaic)
        {
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(style.Opacity * 255)), IsAntialias = true };
            if (style.EllipseMask) canvas.DrawOval(bounds, paint);
            else canvas.DrawRect(bounds, paint);
        }
        else
        {
            Annotation annotation = effect.Kind switch
            {
                VideoEffectKind.Rectangle => new RectangleAnnotation(),
                VideoEffectKind.Ellipse => new EllipseAnnotation(),
                VideoEffectKind.Line => new LineAnnotation(),
                VideoEffectKind.Arrow when !style.ArrowAtStart && !style.ArrowAtEnd => new LineAnnotation(),
                VideoEffectKind.Arrow => new ArrowAnnotation { Style = style.ArrowAtStart && style.ArrowAtEnd ? ArrowStyle.Double : ArrowStyle.Classic },
                VideoEffectKind.Text => new TextAnnotation { Text = style.Text, FontFamily = style.FontFamily,
                    FontSize = (float)style.FontSize, TextColor = style.StrokeColor,
                    HorizontalAlignment = Enum.Parse<TextHorizontalAlignment>(style.TextAlignment) },
                _ => throw new ArgumentOutOfRangeException(nameof(effect))
            };
            annotation.StartPoint = new SKPoint(effect.FlipX ? bounds.Right : 0, effect.FlipY ? bounds.Bottom : 0);
            annotation.EndPoint = new SKPoint(effect.FlipX ? 0 : bounds.Right, effect.FlipY ? 0 : bounds.Bottom);
            if (effect.Kind == VideoEffectKind.Arrow && style.ArrowAtStart && !style.ArrowAtEnd)
                (annotation.StartPoint, annotation.EndPoint) = (annotation.EndPoint, annotation.StartPoint);
            annotation.StrokeColor = style.StrokeColor;
            annotation.FillColor = style.FillColor;
            annotation.StrokeWidth = effect.Kind == VideoEffectKind.Text ? 0 : (float)style.StrokeWidth;
            using var opacity = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(style.Opacity * 255)) };
            canvas.SaveLayer(opacity);
            DrawAnnotation(canvas, bitmap, annotation);
            canvas.Restore();
        }
    }
}
