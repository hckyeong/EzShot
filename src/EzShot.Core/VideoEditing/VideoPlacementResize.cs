namespace EzShot.Core.VideoEditing;

public static class VideoPlacementResize
{
    public const int HandleCount = 8;

    // 영상·효과의 축 고정 이동을 Rust에서 계산하고 개별 편집 옵션을 보존합니다.
    public static VideoPlacement Move(VideoPlacement original, double dx, double dy, bool shift) =>
        VideoNativeGeometry.Apply(original, EzShot.NativeBridge.NativePlacementGroup.Move(VideoNativeGeometry.Rect(original), dx, dy, shift));

    // 기존 모서리 번호 0~3을 유지하고 왼쪽·오른쪽·위·아래 중앙을 4~7로 구분합니다.
    public static (int X, int Y) GetDirection(int handle) => handle switch
    {
        0 => (-1, -1), 1 => (1, -1), 2 => (-1, 1), 3 => (1, 1),
        4 => (-1, 0), 5 => (1, 0), 6 => (0, -1), 7 => (0, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(handle))
    };

    // 표시와 선택 판정이 Rust의 동일한 손잡이 좌표를 사용하도록 연결합니다.
    public static (double X, double Y) GetHandlePosition(VideoPlacement placement, int handle)
    {
        _ = GetDirection(handle);
        return EzShot.NativeBridge.NativePlacementGroup.HandlePosition(VideoNativeGeometry.Rect(placement), handle);
    }

    // 기존 손잡이·비율·중심 조절 규칙을 Rust에서 계산하고 같은 객체 속성으로 반환합니다.
    public static VideoPlacement Transform(VideoPlacement original, int handle, double dx, double dy, bool shift, bool centered)
    {
        _ = GetDirection(handle);
        var result = EzShot.NativeBridge.NativeBackend.Resize(new(original.X, original.Y, original.Width, original.Height),
            handle, dx, dy, original.PreserveAspect, shift, centered);
        return original with { X = result.X, Y = result.Y, Width = result.Width, Height = result.Height, Stretch = true };
    }
    // Rust에서 고정점을 보존한 크기 계산을 적용하고 편집 옵션을 유지합니다.
    internal static VideoPlacement WithSize(VideoPlacement original, int handle, double width, double height, bool centered)
    {
        _ = GetDirection(handle);
        var result = EzShot.NativeBridge.NativePlacementGroup.WithSize(VideoNativeGeometry.Rect(original), handle, width, height, centered);
        return VideoNativeGeometry.Apply(original, result) with { Stretch = true };
    }
}
