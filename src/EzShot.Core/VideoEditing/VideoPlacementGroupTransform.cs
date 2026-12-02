namespace EzShot.Core.VideoEditing;

public static class VideoPlacementGroupTransform
{
    // Rust가 계산한 선택 전체의 합집합을 기존 가상 배치로 반환합니다.
    public static VideoPlacement GetBounds(IReadOnlyList<VideoPlacement> placements, bool preserveAspect = true)
    {
        if (placements.Count == 0) throw new ArgumentException("선택한 배치가 없습니다.");
        var bounds = EzShot.NativeBridge.NativePlacementGroup.Bounds(VideoNativeGeometry.Items(placements));
        return new(placements[0].Id, bounds.X, bounds.Y, bounds.Width, bounds.Height, preserveAspect);
    }

    // 최소 자식 크기와 고정점 제한을 Rust에서 계산하고 기존 편집 속성을 유지합니다.
    public static VideoPlacement ConstrainBounds(IReadOnlyList<VideoPlacement> originals, VideoPlacement original,
        VideoPlacement target, int handle, bool shift, bool centered)
    {
        if (handle < 0) return target;
        _ = VideoPlacementResize.GetDirection(handle);
        if (originals.Count == 0) throw new InvalidOperationException("선택한 배치가 없습니다.");
        var result = EzShot.NativeBridge.NativePlacementGroup.Constrain(VideoNativeGeometry.Items(originals),
            VideoNativeGeometry.Rect(original), VideoNativeGeometry.Rect(target), handle, original.PreserveAspect, shift, centered);
        return VideoNativeGeometry.Apply(original, result) with { Stretch = true };
    }

    // Rust가 중복 제거·일괄 변형한 좌표를 원본 인덱스의 편집 속성과 연결합니다.
    public static IReadOnlyList<VideoPlacement> Apply(IReadOnlyList<VideoPlacement> originals, VideoPlacement original,
        VideoPlacement target, bool resize)
    {
        var results = EzShot.NativeBridge.NativePlacementGroup.Apply(VideoNativeGeometry.Items(originals),
            VideoNativeGeometry.Rect(original), VideoNativeGeometry.Rect(target), resize);
        return results.Select(result =>
        {
            var source = originals[checked((int)result.Index)];
            return VideoNativeGeometry.Apply(source, result.Bounds) with { Stretch = resize || source.Stretch };
        }).ToArray();
    }
}
