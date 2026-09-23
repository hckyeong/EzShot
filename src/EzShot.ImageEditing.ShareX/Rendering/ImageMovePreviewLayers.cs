using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

/// <summary>이동 중 재사용하는 독립 소유 표시 픽셀입니다. 읽기와 해제는 같은 소유 스레드에서 수행합니다.</summary>
public sealed class ImageMovePreviewLayers : IDisposable
{
    public SKBitmap Below { get; }
    public SKBitmap? Above { get; }
    public SKBitmap Moving { get; }
    public SKRectI Region { get; }
    public SKRectI MovingBounds { get; }
    public float PixelScale { get; }
    public long ByteCount { get; }
    private bool disposed;

    /// <summary>생성된 비트맵의 단독 소유권과 원본 좌표를 인수합니다.</summary>
    internal ImageMovePreviewLayers(SKBitmap below, SKBitmap? above, SKBitmap moving,
        SKRectI region, SKRectI movingBounds, float pixelScale)
    {
        Below = below;
        Above = above;
        Moving = moving;
        Region = region;
        MovingBounds = movingBounds;
        PixelScale = pixelScale;
        ByteCount = (long)below.RowBytes * below.Height + (long)moving.RowBytes * moving.Height
            + (above == null ? 0 : (long)above.RowBytes * above.Height);
    }

    /// <summary>외부 원본에 영향을 주지 않고 소유한 표시 비트맵만 한 번 해제합니다.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Below.Dispose();
        Above?.Dispose();
        Moving.Dispose();
    }
}
