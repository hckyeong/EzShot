using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

/// <summary>정지 장면과 활성 주석의 변경 타일을 소유하며 호출은 직렬화해야 합니다.</summary>
public sealed class AnnotationPreviewState : IDisposable
{
    public SKBitmap? Below { get; }
    public SKBitmap? Above { get; }
    public SKRectI Region { get; }
    public float PixelScale { get; }
    public int TileSize { get; }
    public long ByteBudget { get; }
    public long ReservedByteCount { get; internal set; }
    public long WorkingByteCount { get; internal set; }
    /// <summary>실제 할당 측정이 아니라 입력 크기에서 계산한 최대 작업 예약량입니다.</summary>
    public long PeakWorkingByteCount { get; internal set; }
    public long EffectCalculationCount { get; private set; }
    public long BackgroundRebuildCount { get; private set; }
    public long ByteCount => Bytes(Below) + Bytes(Above) + tiles.Values.Sum(t => Bytes(t.Bitmap)) + resourceBytes();
    public IReadOnlyCollection<DrawingPreviewTile> Tiles => tiles.Values;
    private readonly Dictionary<(int, int), DrawingPreviewTile> tiles = new();
    private readonly Guid activeId;
    private readonly Action<SKCanvas, Annotation> draw;
    private readonly Func<Annotation, bool> prepare;
    private readonly Func<long> resourceBytes;
    private readonly Action release;
    private readonly Func<Annotation, long> validate;
    private SKRect? previousBounds;
    private object?[]? previousMetadata;
    private bool disposed;
    private const int Gutter = 2;

    /// <summary>정지 장면과 준비 콜백의 소유권을 넘겨받습니다.</summary>
    internal AnnotationPreviewState(SKBitmap below, SKBitmap? above, SKRectI region, float scale, int tileSize,
        long budget, Guid id, Action<SKCanvas, Annotation> draw, Func<Annotation, bool> prepare,
        Func<long> resourceBytes, Action release, Func<Annotation, long> validate)
    {
        Below = below; Above = above; Region = region; PixelScale = scale; TileSize = tileSize;
        ByteBudget = budget; activeId = id; this.draw = draw; this.prepare = prepare;
        this.resourceBytes = resourceBytes; this.release = release; this.validate = validate;
    }

    /// <summary>활성 주석을 한 번 기록한 뒤 이전·현재 시각경계에 닿는 타일만 다시 그립니다.</summary>
    public IReadOnlyList<DrawingPreviewTile> Update(Annotation annotation)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (annotation.Id != activeId) throw new ArgumentException("다른 주석의 표시 상태입니다.", nameof(annotation));
        var metadata = CaptureMetadata(annotation);
        if (previousMetadata != null && metadata.SequenceEqual(previousMetadata)) return Array.Empty<DrawingPreviewTile>();
        long workingReservation = validate(annotation);
        int shadow = DrawingPreviewState.GetShadowPadding(annotation, PixelScale);
        long reserved = CalculateDisplayReservedBytes(Region, PixelScale, TileSize, Above != null, annotation is SpotlightAnnotation);
        if (reserved > ByteBudget) throw new ArgumentOutOfRangeException(nameof(annotation), "주석 표시 캐시 예산을 초과했습니다.");
        ReservedByteCount = reserved;
        bool full = prepare(annotation);
        if (full && annotation is SpotlightAnnotation) BackgroundRebuildCount++;
        long scratchSide = checked(TileSize + 2L * (Gutter + shadow));
        PeakWorkingByteCount = Math.Max(PeakWorkingByteCount, checked(workingReservation + scratchSide * scratchSide * 16));
        var bounds = VisualBounds(annotation);
        var dirty = previousBounds is { } previous ? SKRect.Union(bounds, previous) : bounds;
        if (full || (annotation is SpotlightAnnotation && previousBounds == null)) dirty = Region;
        int width = (int)Math.Ceiling(Region.Width * (double)PixelScale), height = (int)Math.Ceiling(Region.Height * (double)PixelScale);
        var pixelDirty = new SKRect((dirty.Left - Region.Left) * PixelScale - Gutter, (dirty.Top - Region.Top) * PixelScale - Gutter,
            (dirty.Right - Region.Left) * PixelScale + Gutter, (dirty.Bottom - Region.Top) * PixelScale + Gutter);
        using var recorder = new SKPictureRecorder();
        var recording = recorder.BeginRecording(annotation is SpotlightAnnotation ? Region : bounds);
        draw(recording, annotation);
        if (annotation is BaseEffectAnnotation && EffectRegionValidation.HasRenderablePixels(annotation.GetBounds())) EffectCalculationCount++;
        using var picture = recorder.EndRecording();
        var changed = new List<DrawingPreviewTile>();
        int startX = Math.Max(0, (int)Math.Floor(pixelDirty.Left / TileSize));
        int startY = Math.Max(0, (int)Math.Floor(pixelDirty.Top / TileSize));
        int endX = Math.Min((width - 1) / TileSize, (int)Math.Floor(pixelDirty.Right / TileSize));
        int endY = Math.Min((height - 1) / TileSize, (int)Math.Floor(pixelDirty.Bottom / TileSize));
        for (int y = startY; y <= endY; y++)
        for (int x = startX; x <= endX; x++)
        {
            var core = new SKRectI(x * TileSize, y * TileSize, Math.Min(width, (x + 1) * TileSize), Math.Min(height, (y + 1) * TileSize));
            if (!tiles.TryGetValue((x, y), out var tile))
            {
                tile = new DrawingPreviewTile(x, y, core, Gutter, new SKBitmap(core.Width + Gutter * 2, core.Height + Gutter * 2, SKColorType.Bgra8888, SKAlphaType.Premul));
                tiles.Add((x, y), tile);
            }
            using var scratch = new SKBitmap(tile.Bitmap.Width + shadow * 2, tile.Bitmap.Height + shadow * 2, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(scratch))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.Translate(Gutter + shadow - core.Left, Gutter + shadow - core.Top);
                canvas.Scale(PixelScale);
                canvas.Translate(-Region.Left, -Region.Top);
                canvas.DrawPicture(picture);
            }
            using (var canvas = new SKCanvas(tile.Bitmap))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawBitmap(scratch, -shadow, -shadow);
            }
            changed.Add(tile);
        }
        previousBounds = bounds;
        previousMetadata = metadata;
        return changed;
    }

    /// <summary>정지 레이어·최대 타일·스포트라이트 캐시의 표시 픽셀만 예약합니다.</summary>
    internal static long CalculateDisplayReservedBytes(SKRectI region, float scale, int size, bool above, bool spotlight)
    {
        long width = (long)Math.Ceiling(region.Width * (double)scale), height = (long)Math.Ceiling(region.Height * (double)scale);
        long columns = (width + size - 1) / size, rows = (height + size - 1) / size;
        return checked(4 * (width * height * (1 + (above ? 1 : 0) + (spotlight ? 1 : 0))
            + (width + columns * Gutter * 2) * (height + rows * Gutter * 2)));
    }

    /// <summary>픽셀을 복제하지 않고 공개 표시 속성과 저장 지우개 가장자리 값만 보관합니다.</summary>
    private static object?[] CaptureMetadata(Annotation annotation)
    {
        var values = new List<object?> { annotation.GetType() };
        foreach (var property in annotation.GetType().GetProperties())
        {
            if (!property.CanRead || property.GetIndexParameters().Length != 0 || property.Name == nameof(BaseEffectAnnotation.EffectBitmap)) continue;
            var value = property.GetValue(annotation);
            if (value is Array array)
            {
                values.Add(array.Length);
                foreach (var item in array) values.Add(item);
            }
            else values.Add(value);
        }
        return values.ToArray();
    }

    /// <summary>말풍선 꼬리와 회전 및 그림자를 포함한 시각경계를 계산합니다.</summary>
    internal static SKRect VisualBounds(Annotation annotation)
    {
        var original = annotation.GetBounds();
        var bounds = annotation switch { SpeechBalloonAnnotation balloon => balloon.GetInteractionBounds(),
            NumberAnnotation number => number.GetInteractionBounds(), _ => original };
        if (annotation is SpeechBalloonAnnotation or NumberAnnotation)
            bounds = SKRect.Union(bounds, ShareXSceneRenderer.GetPreviewTextBounds(annotation));
        bounds.Inflate(Math.Max(2, annotation.StrokeWidth / 2) + 2, Math.Max(2, annotation.StrokeWidth / 2) + 2);
        if (annotation.ShadowEnabled && annotation is not (BaseEffectAnnotation or SmartEraserAnnotation))
        {
            var shadow = bounds;
            shadow.Offset((float)annotation.ShadowOffsetX, (float)annotation.ShadowOffsetY);
            float halo = (float)Math.Ceiling(Math.Max(0, annotation.ShadowBlurRadius) * 2) + 2;
            shadow.Inflate(halo, halo);
            bounds = SKRect.Union(bounds, shadow);
        }
        if (annotation is not (NumberAnnotation or SmartEraserAnnotation or SpotlightAnnotation))
            bounds = SKMatrix.CreateRotationDegrees(annotation.RotationAngle, original.MidX, original.MidY).MapRect(bounds);
        return bounds;
    }

    /// <summary>소유한 비트맵의 실제 원시 메모리 크기를 계산합니다.</summary>
    private static long Bytes(SKBitmap? bitmap) => bitmap == null ? 0 : (long)bitmap.RowBytes * bitmap.Height;

    /// <summary>소유한 정지 레이어와 타일 및 효과 자원을 한 번 해제합니다.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Below?.Dispose(); Above?.Dispose();
        foreach (var tile in tiles.Values) tile.Bitmap.Dispose();
        tiles.Clear(); release();
    }
}
