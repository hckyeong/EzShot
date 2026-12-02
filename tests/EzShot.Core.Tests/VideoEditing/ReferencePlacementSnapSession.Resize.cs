using EzShot.Core.VideoEditing;
namespace EzShot.Core.Tests.VideoEditing;

public sealed partial class ReferencePlacementSnapSession
{
    private AxisTarget? _resizeHorizontalTarget;
    private AxisTarget? _resizeVerticalTarget;
    private sealed record ResizeMatch(AxisTarget Target, VideoPlacement Placement, double Distance);

    // 움직이는 변만 정렬하고 반대 변·중심·모서리 비율을 보존해 위치 이동과 구분합니다.
    public VideoPlacementSnapResult SnapResize(VideoPlacement original, VideoPlacement placement, int handle,
        double zoom, bool shift = false, bool centered = false, bool bypass = false)
    {
        if (original.Id != _selectedId || placement.Id != _selectedId || !double.IsFinite(zoom) || zoom <= 0)
            throw new ArgumentException("스냅 대상 또는 화면 배율이 유효하지 않습니다.");
        var (sx, sy) = ManagedPlacementResizeReference.GetDirection(handle);
        var locked = sx != 0 && sy != 0 && (original.PreserveAspect || shift);
        var x = sx == 0 || bypass ? null : FindResizeMatch(original, placement, handle, zoom, centered, locked,
            true, _horizontalTargets, _resizeHorizontalTarget);
        var y = sy == 0 || bypass ? null : FindResizeMatch(original, placement, handle, zoom, centered, locked,
            false, _verticalTargets, _resizeVerticalTarget);
        var snapped = placement;
        if (locked)
        {
            var best = x is null ? y : y is null || x.Distance <= y.Distance ? x : y;
            if (best is not null) snapped = best.Placement;
            var edge = ManagedPlacementResizeReference.GetHandlePosition(snapped, handle);
            if (x is not null && Math.Abs(edge.X - x.Target.Position) > .000001) x = null;
            if (y is not null && Math.Abs(edge.Y - y.Target.Position) > .000001) y = null;
        }
        else if (x is not null || y is not null)
            snapped = ManagedPlacementResizeReference.WithSize(original, handle, x?.Placement.Width ?? placement.Width,
                y?.Placement.Height ?? placement.Height, centered);
        _resizeHorizontalTarget = x?.Target;
        _resizeVerticalTarget = y?.Target;
        return new(snapped, MakeResizeGuide(x?.Target, snapped.Y, snapped.Height),
            MakeResizeGuide(y?.Target, snapped.X, snapped.Width));
    }

    // 이전 기준은 해제 거리까지 유지하고 새 기준은 실제 손잡이 보정 거리가 가장 짧은 것으로 고릅니다.
    private static ResizeMatch? FindResizeMatch(VideoPlacement original, VideoPlacement raw, int handle,
        double zoom, bool centered, bool locked, bool horizontal, AxisTarget[] targets, AxisTarget? previous)
    {
        if (previous is not null && Candidate(previous) is { } held && held.Distance <= ReleaseDistance) return held;
        ResizeMatch? best = null;
        foreach (var target in targets)
        {
            var candidate = Candidate(target);
            if (candidate is not null && candidate.Distance <= AcquireDistance &&
                (best is null || candidate.Distance < best.Distance)) best = candidate;
        }
        return best;

        // 기준선에 닿는 크기를 역산하며 뒤집힘·1픽셀 미만·비율 왜곡을 허용하지 않습니다.
        ResizeMatch? Candidate(AxisTarget target)
        {
            var (sx, sy) = ManagedPlacementResizeReference.GetDirection(handle);
            var direction = horizontal ? sx : sy;
            var start = horizontal ? original.X : original.Y;
            var length = horizontal ? original.Width : original.Height;
            var anchor = start + (centered ? length / 2 : direction < 0 ? length : 0);
            var size = (target.Position - anchor) * direction * (centered ? 2 : 1);
            var width = horizontal ? size : locked ? size * original.Width / original.Height : raw.Width;
            var height = !horizontal ? size : locked ? size * original.Height / original.Width : raw.Height;
            if (!double.IsFinite(width) || !double.IsFinite(height) || width < 1 || height < 1) return null;
            var result = ManagedPlacementResizeReference.WithSize(original, handle, width, height, centered);
            var before = ManagedPlacementResizeReference.GetHandlePosition(raw, handle);
            var after = ManagedPlacementResizeReference.GetHandlePosition(result, handle);
            var distance = Math.Max(Math.Abs(after.X - before.X), Math.Abs(after.Y - before.Y)) * zoom;
            return new(target, result, distance);
        }
    }

    // 실제로 정렬된 변과 기준 영상 사이를 잇는 안내선만 반환합니다.
    private static VideoPlacementSnapGuide? MakeResizeGuide(AxisTarget? target, double start, double size) =>
        target is null ? null : new(target.Position, Math.Min(target.Start, start), Math.Max(target.End, start + size));
}
