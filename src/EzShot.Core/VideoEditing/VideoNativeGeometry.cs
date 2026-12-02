using EzShot.NativeBridge;

namespace EzShot.Core.VideoEditing;

// 편집 모델과 네이티브 값 형식 사이의 연결만 담당합니다.
internal static class VideoNativeGeometry
{
    // 그룹 변형과 스냅에 필요한 식별자·좌표만 목록 순서대로 전달합니다.
    internal static NativePlacementItem[] Items(IReadOnlyList<VideoPlacement> placements) =>
        placements.Select(p => new NativePlacementItem(p.Id, Rect(p))).ToArray();
    // 객체 식별자와 편집 옵션을 제외한 좌표를 전달합니다.
    internal static NativeRect Rect(VideoPlacement placement) => new(placement.X, placement.Y, placement.Width, placement.Height);
    // 없는 자르기 영역은 원본 전체로 전달합니다.
    internal static NativeCrop Crop(VideoSourceCrop? crop) => crop is null ? new(0, 0, 1, 1) : new(crop.Left, crop.Top, crop.Right, crop.Bottom);
    // 네이티브 계산 결과를 기존 객체 속성을 유지한 채 반영합니다.
    internal static VideoPlacement Apply(VideoPlacement placement, NativeRect rect) => placement with
    { X = rect.X, Y = rect.Y, Width = rect.Width, Height = rect.Height };
    // 배치 목록의 널 오류를 유지하고 캔버스 계산용 값 형식을 만듭니다.
    internal static NativeSpatialPlacement Spatial(VideoPlacement placement)
    {
        if (placement is null) throw new ArgumentException("화면 배치가 유효하지 않습니다.");
        return new(placement.Id, Rect(placement), Crop(placement.Crop), placement.Crop is not null);
    }
}
