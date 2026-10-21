using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

/// <summary>상태가 소유하며 표시 계층이 복사해서 사용하는 투명 타일입니다.</summary>
public sealed record DrawingPreviewTile(int X, int Y, SKRectI PixelBounds, int Padding, SKBitmap Bitmap);

/// <summary>줌과 독립적인 표시 배율 및 정지 장면과 변경 타일을 소유합니다.</summary>
public sealed class DrawingPreviewState : IDisposable
{
    public SKBitmap? Below { get; }
    public SKBitmap? Above { get; }
    public SKRectI Region { get; }
    public float PixelScale { get; }
    public int TileSize { get; }
    public long ByteBudget { get; }
    public long ReservedByteCount { get; private set; }
    public long ByteCount => Bytes(Below) + Bytes(Above) + tiles.Values.Sum(t => Bytes(t.Bitmap));
    public IReadOnlyCollection<DrawingPreviewTile> Tiles => tiles.Values;
    private readonly Dictionary<(int, int), DrawingPreviewTile> tiles = new();
    private readonly Guid drawingId;
    private readonly Action<SKCanvas, Annotation> draw;
    private Annotation? previous;
    private bool disposed;
    private const int Gutter = 2;

    /// <summary>정지 레이어와 렌더링 콜백의 소유권을 인수합니다.</summary>
    internal DrawingPreviewState(SKBitmap? below, SKBitmap? above, SKRectI region, float scale, int tileSize,
        long budget, long reserved, Guid id, Action<SKCanvas, Annotation> drawAnnotation)
    {
        Below = below; Above = above; Region = region; PixelScale = scale; TileSize = tileSize;
        ByteBudget = budget; ReservedByteCount = reserved; drawingId = id; draw = drawAnnotation;
    }

    /// <summary>점 추가 또는 이전·현재 시각 경계에 걸친 타일을 지운 뒤 전체 주석을 다시 그립니다.</summary>
    public IReadOnlyList<DrawingPreviewTile> Update(Annotation annotation)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (annotation.Id != drawingId) throw new ArgumentException("다른 주석의 표시 상태입니다.", nameof(annotation));
        if (annotation is SmartEraserAnnotation || annotation is not (FreehandAnnotation or RectangleAnnotation or EllipseAnnotation or LineAnnotation or ArrowAnnotation))
            throw new ArgumentException("그리기 표시를 지원하지 않는 주석입니다.", nameof(annotation));
        int shadow = GetShadowPadding(annotation, PixelScale);
        long reserved = CalculateReservedBytes(Region, PixelScale, TileSize, Below != null, Above != null, shadow);
        if (reserved > ByteBudget) throw new ArgumentOutOfRangeException(nameof(annotation), "변경된 그림자의 표시 캐시 예산을 초과했습니다.");
        ReservedByteCount = reserved;
        var dirty = VisualBounds(annotation);
        if (previous != null) dirty = SKRect.Union(dirty, VisualBounds(previous));
        if (annotation is FreehandAnnotation current && previous is FreehandAnnotation old && SamePen(current, old)
            && current.Points.Count >= old.Points.Count && current.Points.Take(old.Points.Count).SequenceEqual(old.Points))
        {
            if (current.Points.Count == old.Points.Count) return Array.Empty<DrawingPreviewTile>();
            var tail = (FreehandAnnotation)current.Clone();
            tail.Points = current.Points.Skip(Math.Max(0, old.Points.Count - 2)).ToList();
            dirty = VisualBounds(tail);
        }
        int width = (int)Math.Ceiling(Region.Width * (double)PixelScale), height = (int)Math.Ceiling(Region.Height * (double)PixelScale);
        var pixelDirty = new SKRect((dirty.Left - Region.Left) * PixelScale - Gutter, (dirty.Top - Region.Top) * PixelScale - Gutter,
            (dirty.Right - Region.Left) * PixelScale + Gutter, (dirty.Bottom - Region.Top) * PixelScale + Gutter);
        using var recorder = new SKPictureRecorder();
        var recording = recorder.BeginRecording(VisualBounds(annotation));
        draw(recording, annotation);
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
        previous = annotation.Clone();
        return changed;
    }

    /// <summary>펜 경로 외의 표시 속성 변경 여부를 비교합니다.</summary>
    private static bool SamePen(FreehandAnnotation a, FreehandAnnotation b) => a.StrokeWidth == b.StrokeWidth
        && a.StrokeColor == b.StrokeColor && a.BorderStyle == b.BorderStyle && a.ShadowEnabled == b.ShadowEnabled
        && a.ShadowColor == b.ShadowColor && a.ShadowOpacity == b.ShadowOpacity && a.ShadowBlurRadius == b.ShadowBlurRadius
        && a.ShadowOffsetX == b.ShadowOffsetX && a.ShadowOffsetY == b.ShadowOffsetY;

    /// <summary>선 끝과 화살촉 및 회전과 그림자의 보수적인 원본 경계를 계산합니다.</summary>
    internal static SKRect VisualBounds(Annotation a)
    {
        var bounds = a.GetBounds();
        if (a is ICurvedSegmentAnnotation curve && CurvedSegmentHelper.HasCurve(curve))
        {
            var control = CurvedSegmentHelper.GetQuadraticControlPoint(curve);
            bounds = new SKRect(Math.Min(bounds.Left, control.X), Math.Min(bounds.Top, control.Y), Math.Max(bounds.Right, control.X), Math.Max(bounds.Bottom, control.Y));
        }
        float extent = Math.Max(2, a.StrokeWidth * (a is ArrowAnnotation ? 12 : 0.5f)) + 2;
        bounds.Inflate(extent, extent);
        if (a.ShadowEnabled)
        {
            var shadow = bounds;
            shadow.Offset((float)a.ShadowOffsetX, (float)a.ShadowOffsetY);
            shadow.Inflate((float)Math.Max(0, a.ShadowBlurRadius) * 2 + 2, (float)Math.Max(0, a.ShadowBlurRadius) * 2 + 2);
            bounds = SKRect.Union(bounds, shadow);
        }
        if (a is RectangleAnnotation or EllipseAnnotation)
            bounds = SKMatrix.CreateRotationDegrees(a.RotationAngle, a.GetBounds().MidX, a.GetBounds().MidY).MapRect(bounds);
        return bounds;
    }

    /// <summary>필터가 타일 외부의 원본 알파를 읽을 수 있는 작업 여백을 계산합니다.</summary>
    internal static int GetShadowPadding(Annotation a, float scale) => a.ShadowEnabled
        ? checked((int)Math.Ceiling((Math.Max(0, a.ShadowBlurRadius) * 2 + Math.Abs(a.ShadowOffsetX) + Math.Abs(a.ShadowOffsetY)) * scale) + 4) : 0;

    /// <summary>정지 장면과 최대 타일 수, 보간 여백, 필터 작업 버퍼 네 개의 원시 픽셀을 예약합니다.</summary>
    internal static long CalculateReservedBytes(SKRectI region, float scale, int size, bool below, bool above, int shadow)
    {
        long width = (long)Math.Ceiling(region.Width * (double)scale), height = (long)Math.Ceiling(region.Height * (double)scale);
        long columns = (width + size - 1) / size, rows = (height + size - 1) / size;
        long scratchWidth = Math.Min(size, width) + 2 * (Gutter + (long)shadow), scratchHeight = Math.Min(size, height) + 2 * (Gutter + (long)shadow);
        return checked(4 * (width * height * ((below ? 1 : 0) + (above ? 1 : 0))
            + (width + columns * Gutter * 2) * (height + rows * Gutter * 2) + scratchWidth * scratchHeight * 4));
    }

    /// <summary>비트맵이 실제 소유하는 원시 바이트 수를 반환합니다.</summary>
    private static long Bytes(SKBitmap? bitmap) => bitmap == null ? 0 : (long)bitmap.RowBytes * bitmap.Height;

    /// <summary>외부 원본을 보존하고 소유한 정지 레이어와 모든 타일을 해제합니다.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; Below?.Dispose(); Above?.Dispose();
        foreach (var tile in tiles.Values) tile.Bitmap.Dispose();
        tiles.Clear();
    }
}




