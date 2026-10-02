using EzShot.Core.VideoEditing;

namespace EzShot.ImageEditing.ShareX.Rendering;

public readonly record struct VideoInteractionTileKey(int X, int Y);

// 픽셀 배열은 이 프레임이 소유하며 다음 갱신에서도 변경되지 않습니다.
public sealed record VideoInteractionTile(int X, int Y, int Width, int Height, byte[] Pixels);

public sealed record VideoInteractionFrame(VideoCanvasBounds CanvasBounds,
    IReadOnlyList<VideoInteractionTile> Tiles, IReadOnlyList<VideoInteractionTileKey> RemovedTiles,
    long ChangedPixels, long RenderedPixels, long FilteredPixels)
{
    public double FilterMilliseconds { get; init; }
    public double EffectRasterMilliseconds { get; init; }
    public double CompositeMilliseconds { get; init; }
    public double TileCopyMilliseconds { get; init; }
}
