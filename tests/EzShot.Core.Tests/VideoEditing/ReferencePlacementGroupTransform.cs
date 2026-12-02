using EzShot.Core.VideoEditing;
namespace EzShot.Core.Tests.VideoEditing;

public static class ReferencePlacementGroupTransform
{
    // 중복 배치를 제외한 선택 전체의 합집합을 가상 배치로 반환합니다.
    public static VideoPlacement GetBounds(IReadOnlyList<VideoPlacement> placements, bool preserveAspect = true)
    {
        if (placements.Count == 0) throw new ArgumentException("선택한 배치가 없습니다.");
        var x = placements.Min(p => p.X); var y = placements.Min(p => p.Y);
        return new(placements[0].Id, x, y, placements.Max(p => p.X + p.Width) - x,
            placements.Max(p => p.Y + p.Height) - y, preserveAspect);
    }

    // 모든 자식이 최소 1픽셀이 되도록 그룹 배율을 제한하고 반대 변이나 중심을 고정합니다.
    public static VideoPlacement ConstrainBounds(IReadOnlyList<VideoPlacement> originals, VideoPlacement original,
        VideoPlacement target, int handle, bool shift, bool centered)
    {
        if (handle < 0) return target;
        var (x, y) = ManagedPlacementResizeReference.GetDirection(handle);
        var sx = target.Width / original.Width; var sy = target.Height / original.Height;
        var minX = originals.Max(p => 1 / p.Width); var minY = originals.Max(p => 1 / p.Height);
        if (x != 0 && y != 0 && (original.PreserveAspect || shift))
            sx = sy = Math.Max(Math.Max(sx, sy), Math.Max(minX, minY));
        else { if (x != 0) sx = Math.Max(sx, minX); if (y != 0) sy = Math.Max(sy, minY); }
        return ManagedPlacementResizeReference.WithSize(original, handle, original.Width * sx, original.Height * sy, centered);
    }

    // 시작 스냅샷에서 동일 이동량 또는 그룹 상대 배율을 각 배치에 한 번 적용합니다.
    public static IReadOnlyList<VideoPlacement> Apply(IReadOnlyList<VideoPlacement> originals, VideoPlacement original,
        VideoPlacement target, bool resize)
    {
        var sx = resize ? target.Width / original.Width : 1;
        var sy = resize ? target.Height / original.Height : 1;
        return originals.DistinctBy(p => p.Id).Select(p => p with
        {
            X = target.X + (p.X - original.X) * sx, Y = target.Y + (p.Y - original.Y) * sy,
            Width = p.Width * sx, Height = p.Height * sy, Stretch = resize || p.Stretch
        }).ToArray();
    }
}
