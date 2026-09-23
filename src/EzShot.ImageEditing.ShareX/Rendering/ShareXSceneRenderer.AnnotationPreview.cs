using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

public static partial class ShareXSceneRenderer
{
    /// <summary>클립하지 않는 말풍선과 순서 글자의 줄바꿈·글꼴 지표를 시각경계에 반영합니다.</summary>
    internal static SKRect GetPreviewTextBounds(Annotation annotation)
    {
        var bounds = annotation.GetBounds();
        var balloon = annotation as SpeechBalloonAnnotation;
        var number = annotation as NumberAnnotation;
        if (balloon != null) { bounds.Right = bounds.Left + Math.Max(20, bounds.Width); bounds.Bottom = bounds.Top + Math.Max(20, bounds.Height); }
        string text = balloon?.Text ?? number?.DisplayText ?? "";
        if (string.IsNullOrEmpty(text)) return bounds;
        float size = Math.Max(1, balloon?.FontSize ?? number!.FontSize * 0.6f);
        float padding = balloon == null ? 0 : 12;
        using var style = new SKFontStyle((balloon?.IsBold ?? number!.IsBold) ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
            SKFontStyleWidth.Normal, balloon?.IsItalic == true ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        using var typeface = SKTypeface.FromFamilyName(balloon?.FontFamily ?? "Segoe UI", style);
        using var font = new SKFont(typeface, size);
        var lines = WrapText(text, Math.Max(0, bounds.Width - padding * 2), font, style);
        float lineHeight = font.Metrics.Descent - font.Metrics.Ascent + font.Metrics.Leading;
        float width = lines.Max(line => MeasureText(line, font, style));
        var result = bounds;
        result.Bottom = Math.Max(result.Bottom, bounds.Top + padding + lineHeight * lines.Count);
        float overhang = Math.Max(0, width - bounds.Width) + size;
        result.Inflate(overhang, size);
        return result;
    }

    /// <summary>활성 주석을 제외한 정지 장면과 독립 효과 원본을 준비하며 기존 출력 렌더링을 보존합니다.</summary>
    public static AnnotationPreviewState CreateAnnotationPreview(SKBitmap source, IReadOnlyList<Annotation> annotations,
        Guid activeId, SKRectI region, long byteBudget = 24L * 1024 * 1024, int tileSize = 256)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(annotations);
        if (region.Width <= 0 || region.Height <= 0 || region.Left < 0 || region.Top < 0 || region.Right > source.Width || region.Bottom > source.Height)
            throw new ArgumentOutOfRangeException(nameof(region));
        if (byteBudget < 1024 || tileSize <= 0 || tileSize > 4096) throw new ArgumentOutOfRangeException(nameof(byteBudget));
        var active = annotations.FirstOrDefault(a => a.Id == activeId) ?? throw new ArgumentException("활성 주석을 찾을 수 없습니다.", nameof(activeId));
        ValidateAnnotationPreview(active);
        bool spotlight = active is SpotlightAnnotation;
        var ordered = annotations.Where(a => a is not (SpotlightAnnotation or CropAnnotation or CutOutAnnotation)).OrderBy(a => a.ZIndex).ToArray();
        int index = Array.FindIndex(ordered, a => a.Id == activeId);
        bool aboveRequired = spotlight ? ordered.Length > 0 : index + 1 < ordered.Length;
        float scale = 1;
        while (AnnotationPreviewReservation(region, scale, tileSize, aboveRequired, spotlight, active) > byteBudget)
        {
            scale *= 0.9f;
            if (scale < 0.000001f) throw new ArgumentOutOfRangeException(nameof(byteBudget), "최소 표시 캐시 예산이 부족합니다.");
        }
        long reserved = AnnotationPreviewReservation(region, scale, tileSize, aboveRequired, spotlight, active);
        // 효과 계산만 독립 원본을 소유하며 큰 삽입 이미지의 픽셀 복제는 하지 않습니다.
        bool needsSource = active is BaseEffectAnnotation or SpotlightAnnotation;
        long sourceBytes = needsSource ? checked((long)source.RowBytes * source.Height) : 0;
        if ((long)source.Width * source.Height > 64_000_000) throw new ArgumentOutOfRangeException(nameof(source), "원본이 최대 64백만 픽셀을 초과합니다.");
        long initialWorking = annotations.Select(item => EstimateAnnotationWorkingBytes(source, item)).DefaultIfEmpty(sourceBytes).Max();
        SKBitmap? below = null, above = null, ownedSource = null;
        SpotlightPreviewCache? cache = null;
        try
        {
            if (needsSource) ownedSource = source.Copy() ?? throw new InvalidOperationException("효과 원본 복사에 실패했습니다.");
            below = RenderPreviewLayer(source, spotlight ? Array.Empty<Annotation>() : ordered.Take(index), region, scale,
                spotlight ? Array.Empty<Annotation>() : annotations);
            if (aboveRequired) above = RenderPreviewLayer(source, spotlight ? ordered : ordered.Skip(index + 1), region, scale, null);
            if (spotlight) cache = new SpotlightPreviewCache(ownedSource!, annotations.OfType<SpotlightAnnotation>()
                .Where(a => a.Id != activeId).Select(a => (SpotlightAnnotation)a.Clone()).ToArray(), region, scale);
            var retainedSource = ownedSource;
            var retainedCache = cache;
            return new AnnotationPreviewState(below, above, region, scale, tileSize, byteBudget, activeId,
                (canvas, annotation) =>
                {
                    if (retainedCache != null) retainedCache.Draw(canvas, (SpotlightAnnotation)annotation);
                    else DrawAnnotation(canvas, retainedSource ?? source, annotation);
                },
                annotation => retainedCache?.Prepare((SpotlightAnnotation)annotation) ?? false,
                () => retainedCache?.ByteCount ?? 0,
                () => { retainedCache?.Dispose(); retainedSource?.Dispose(); },
                annotation =>
                {
                    ValidateAnnotationPreview(annotation);
                    if (retainedCache != null)
                    {
                        var maximum = (SpotlightAnnotation)annotation.Clone();
                        maximum.BlurAmount = retainedCache.MaximumBlur(maximum.BlurAmount);
                        return EstimateAnnotationWorkingBytes(retainedSource, maximum);
                    }
                    return EstimateAnnotationWorkingBytes(retainedSource, annotation);
                }) { WorkingByteCount = sourceBytes, PeakWorkingByteCount = initialWorking, ReservedByteCount = reserved };
        }
        catch { below?.Dispose(); above?.Dispose(); cache?.Dispose(); ownedSource?.Dispose(); throw; }
    }

    /// <summary>독립 원본과 효과 결과 및 필터 중간 버퍼의 보수적인 최대 작업 바이트를 계산합니다.</summary>
    private static long EstimateAnnotationWorkingBytes(SKBitmap? source, Annotation annotation)
    {
        if (source == null) return 0;
        return GetAnnotationPreviewWorkingByteReservation(source.Info, annotation);
    }

    /// <summary>원본 크기와 효과 영역·강도로 독립 원본 및 중간 버퍼의 예약 상한을 할당 없이 산출합니다.</summary>
    public static long GetAnnotationPreviewWorkingByteReservation(SKImageInfo source, Annotation annotation)
    {
        if (source.Width <= 0 || source.Height <= 0 || (long)source.Width * source.Height > 64_000_000)
            throw new ArgumentOutOfRangeException(nameof(source), "원본이 지원하는 픽셀 범위를 벗어났습니다.");
        double sourceBytes = (double)source.Width * source.Height * 4;
        var bounds = annotation.GetBounds();
        double pixels = Math.Max(0, (double)bounds.Width * bounds.Height);
        if (annotation is BaseEffectAnnotation && (!double.IsFinite(pixels) || pixels > 64_000_000))
            throw new ArgumentException("효과 영역이 지원하는 픽셀 범위를 벗어났습니다.", nameof(annotation));
        double work = annotation is BaseEffectAnnotation ? Math.Max(0, (double)bounds.Width * bounds.Height) * 16 : 0;
        float blur = annotation switch { BlurAnnotation effect => effect.Amount, SpotlightAnnotation spot => spot.BlurAmount, _ => 0 };
        if (!float.IsFinite(blur)) throw new ArgumentException("흐림 강도가 유한하지 않습니다.", nameof(annotation));
        if (blur > 0)
        {
            double padding = Math.Ceiling(blur * 3d) * 2;
            double width = annotation is SpotlightAnnotation || annotation.RotationAngle != 0 ? source.Width : Math.Min(source.Width, bounds.Width);
            double height = annotation is SpotlightAnnotation || annotation.RotationAngle != 0 ? source.Height : Math.Min(source.Height, bounds.Height);
            work += 16 * (width + padding) * (height + padding);
        }
        if (annotation is BaseEffectAnnotation && annotation.RotationAngle != 0) work += sourceBytes * 2;
        return checked((long)Math.Ceiling(sourceBytes + work));
    }

    /// <summary>고정 레이어와 최대 타일 및 스포트라이트 캐시를 합산합니다.</summary>
    private static long AnnotationPreviewReservation(SKRectI region, float scale, int tileSize, bool above, bool spotlight, Annotation active)
    {
        return AnnotationPreviewState.CalculateDisplayReservedBytes(region, scale, tileSize, above, spotlight);
    }

    /// <summary>지원 유형과 유한한 시각경계를 할당 전에 검사합니다.</summary>
    private static void ValidateAnnotationPreview(Annotation annotation)
    {
        if (annotation is not (TextAnnotation or SpeechBalloonAnnotation or NumberAnnotation or ImageAnnotation or SmartEraserAnnotation
            or HighlightAnnotation or BlurAnnotation or PixelateAnnotation or MagnifyAnnotation or SpotlightAnnotation))
            throw new ArgumentException("일반 주석 표시를 지원하지 않는 유형입니다.", nameof(annotation));
        var bounds = AnnotationPreviewState.VisualBounds(annotation);
        if (!float.IsFinite(bounds.Left) || !float.IsFinite(bounds.Top) || !float.IsFinite(bounds.Right) || !float.IsFinite(bounds.Bottom)
            || bounds.Left < -100000000 || bounds.Top < -100000000 || bounds.Right > 100000000 || bounds.Bottom > 100000000)
            throw new ArgumentException("주석 시각경계가 유효하지 않습니다.", nameof(annotation));
    }

    /// <summary>최대 배경 속성이 같으면 필터 픽셀을 재사용하고 구멍만 다시 그리는 독립 캐시입니다.</summary>
    private sealed class SpotlightPreviewCache : IDisposable
    {
        private readonly SKBitmap source;
        private readonly SpotlightAnnotation[] others;
        private readonly SKRectI region;
        private readonly float scale;
        private SKBitmap? background;
        private float blur = float.NaN;
        private byte darkness;
        public long ByteCount => background == null ? 0 : (long)background.RowBytes * background.Height;

        /// <summary>변하지 않는 구멍 메타데이터와 빌린 독립 원본을 보관합니다.</summary>
        internal SpotlightPreviewCache(SKBitmap source, SpotlightAnnotation[] others, SKRectI region, float scale)
        { this.source = source; this.others = others; this.region = region; this.scale = scale; }

        /// <summary>변하지 않는 구멍과 활성 구멍의 최대 흐림 강도를 반환합니다.</summary>
        internal float MaximumBlur(float active) => Math.Max(active, others.Length == 0 ? 0 : others.Max(a => a.BlurAmount));

        /// <summary>최대 흐림과 어둡기가 바뀔 때만 배경 필터 캐시를 교체합니다.</summary>
        internal bool Prepare(SpotlightAnnotation active)
        {
            float nextBlur = MaximumBlur(active.BlurAmount);
            byte nextDarkness = Math.Max(active.DarkenOpacity, others.Length == 0 ? (byte)0 : others.Max(a => a.DarkenOpacity));
            if (background != null && blur == nextBlur && darkness == nextDarkness) return false;
            using var blurred = nextBlur > 0 ? BlurAnnotation.CreateBlurredSourceCache(source, nextBlur) : null;
            var next = new SKBitmap((int)Math.Ceiling(region.Width * (double)scale), (int)Math.Ceiling(region.Height * (double)scale), SKColorType.Bgra8888, SKAlphaType.Premul);
            try
            {
                using var canvas = new SKCanvas(next);
                canvas.Clear(SKColors.Transparent);
                canvas.Scale(scale); canvas.Translate(-region.Left, -region.Top);
                if (blurred != null) canvas.DrawBitmap(blurred, 0, 0);
                using var darken = new SKPaint { Color = new SKColor(0, 0, 0, nextDarkness), IsAntialias = true };
                canvas.DrawRect(new SKRect(0, 0, source.Width, source.Height), darken);
            }
            catch { next.Dispose(); throw; }
            background?.Dispose(); background = next; blur = nextBlur; darkness = nextDarkness;
            return true;
        }

        /// <summary>배경 필터 위에 모든 구멍의 합집합을 투명하게 뚫습니다.</summary>
        internal void Draw(SKCanvas canvas, SpotlightAnnotation active)
        {
            if (background == null) throw new InvalidOperationException("스포트라이트 배경이 준비되지 않았습니다.");
            canvas.DrawBitmap(background, new SKRect(region.Left, region.Top, region.Left + background.Width / scale, region.Top + background.Height / scale));
            using var clear = new SKPaint { BlendMode = SKBlendMode.Clear, IsAntialias = true };
            foreach (var item in others.Append(active))
            {
                if (item.IsEllipse) canvas.DrawOval(item.GetBounds(), clear);
                else canvas.DrawRect(item.GetBounds(), clear);
            }
        }

        /// <summary>소유한 배경 픽셀을 해제합니다.</summary>
        public void Dispose() { background?.Dispose(); background = null; }
    }
}
