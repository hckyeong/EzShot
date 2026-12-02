namespace EzShot.Core.VideoEditing;

public static class VideoPlacementCrop
{
    // 원본 기준 정규화 경계의 검증을 Rust에 연결합니다.
    public static void Validate(VideoSourceCrop? crop)
    {
        if (crop is null) return;
        EzShot.NativeBridge.NativePlacementGeometry.ValidateCrop(VideoNativeGeometry.Crop(crop));
    }

    // 현재 배율의 원본 전체 좌표를 Rust에서 복원하고 편집 옵션을 보존합니다.
    public static VideoPlacement GetFullBounds(VideoPlacement visible)
    {
        var result = EzShot.NativeBridge.NativePlacementGeometry.FullBounds(VideoNativeGeometry.Rect(visible), VideoNativeGeometry.Crop(visible.Crop));
        return VideoNativeGeometry.Apply(visible, result) with { Crop = null };
    }

    // 여덟 손잡이는 영상 배율을 바꾸지 않고 원본 안에서 보이는 경계만 조절합니다.
    public static VideoPlacement Transform(VideoPlacement original, int handle, double dx, double dy, bool centered = false)
    {
        _ = VideoPlacementResize.GetDirection(handle);
        if (!double.IsFinite(dx) || !double.IsFinite(dy)) throw new ArgumentException("자르기 이동량이 유효하지 않습니다.");
        if (dx == 0 && dy == 0) return original;
        var rectangle = VideoPlacementResize.Transform(original with { PreserveAspect = false }, handle, dx, dy, false, centered);
        return FromBounds(original, rectangle);
    }

    // Rust에서 제한한 가시 좌표와 원본 비율을 기존 배치 객체에 반영합니다.
    public static VideoPlacement FromBounds(VideoPlacement original, VideoPlacement rectangle)
    {
        var result = EzShot.NativeBridge.NativePlacementGeometry.CropBounds(VideoNativeGeometry.Rect(original),
            VideoNativeGeometry.Crop(original.Crop), VideoNativeGeometry.Rect(rectangle));
        var crop = new VideoSourceCrop(result.Crop.Left, result.Crop.Top, result.Crop.Right, result.Crop.Bottom);
        return VideoNativeGeometry.Apply(original, result.Bounds) with { Stretch = true,
            Crop = crop == new VideoSourceCrop() ? null : crop };
    }
}
