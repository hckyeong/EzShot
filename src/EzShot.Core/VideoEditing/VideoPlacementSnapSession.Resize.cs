namespace EzShot.Core.VideoEditing;

public sealed partial class VideoPlacementSnapSession
{
    // 움직이는 변의 스냅과 고정점·비율 판정은 Rust에서 수행합니다.
    public VideoPlacementSnapResult SnapResize(VideoPlacement original, VideoPlacement placement, int handle,
        double zoom, bool shift = false, bool centered = false, bool bypass = false)
    {
        if (original.Id != _selectedId || placement.Id != _selectedId || !double.IsFinite(zoom) || zoom <= 0)
            throw new ArgumentException("스냅 대상 또는 화면 배율이 유효하지 않습니다.");
        _ = VideoPlacementResize.GetDirection(handle);
        var result = _native.Resize(original.Id, VideoNativeGeometry.Rect(original), placement.Id,
            VideoNativeGeometry.Rect(placement), handle, zoom, original.PreserveAspect, shift, centered, bypass);
        return Result((result.Flags & 4) != 0 ? original with { Stretch = true } : placement, result);
    }
}
