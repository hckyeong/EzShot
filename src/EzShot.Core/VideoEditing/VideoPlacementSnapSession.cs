namespace EzShot.Core.VideoEditing;

public sealed record VideoPlacementSnapGuide(double Position, double Start, double End);
public sealed record VideoPlacementSnapResult(VideoPlacement Placement,
    VideoPlacementSnapGuide? VerticalGuide, VideoPlacementSnapGuide? HorizontalGuide);

public sealed partial class VideoPlacementSnapSession
{
    public const double AcquireDistance = 6;
    public const double ReleaseDistance = 10;
    private readonly Guid _selectedId;
    private readonly AxisTarget[] _horizontalTargets;
    private readonly AxisTarget[] _verticalTargets;
    private AxisMatch? _horizontalMatch;
    private AxisMatch? _verticalMatch;

    private sealed record AxisTarget(double Position, double Start, double End, bool Center);
    private sealed record AxisMatch(AxisTarget Target, double Offset);

    // 드래그 시작 시 보이는 다른 영상과 캔버스의 정렬 기준을 고정합니다.
    public VideoPlacementSnapSession(VideoTimelineProject project, Guid selectedId, TimeSpan playhead)
        : this(project, selectedId, new HashSet<Guid> { selectedId }, playhead) { }

    // 선택 전체를 정렬 대상에서 제외하고 그룹 합집합에 한 번만 흡착합니다.
    public VideoPlacementSnapSession(VideoTimelineProject project, Guid selectedId, IReadOnlySet<Guid> selectedIds, TimeSpan playhead)
    {
        _selectedId = selectedId;
        var activeIds = VideoTimelineLayout.GetActiveClips(project, playhead)
            .Select(c => c.PlacementId).Where(id => !selectedIds.Contains(id)).ToHashSet();
        var targets = project.Placements.Where(p => activeIds.Contains(p.Id)).ToList();
        var canvas = project.CanvasBounds;
        if (canvas.Width > 0 && canvas.Height > 0)
            targets.Add(new(Guid.Empty, canvas.X, canvas.Y, canvas.Width, canvas.Height));
        _horizontalTargets = targets.SelectMany(p => CreateAxisTargets(p.X, p.Width, p.Y, p.Height)).ToArray();
        _verticalTargets = targets.SelectMany(p => CreateAxisTargets(p.Y, p.Height, p.X, p.Width)).ToArray();
    }

    // 원시 이동 위치에 화면 기준 흡착·해제 거리를 적용하고 실제 정렬선만 반환합니다.
    public VideoPlacementSnapResult Snap(VideoPlacement placement, double zoom,
        bool horizontal = true, bool vertical = true, bool bypass = false)
    {
        if (placement.Id != _selectedId || !double.IsFinite(zoom) || zoom <= 0)
            throw new ArgumentException("스냅 대상 또는 화면 배율이 유효하지 않습니다.");
        _horizontalMatch = !horizontal || bypass ? null : FindMatch(placement.X, placement.Width, zoom, _horizontalTargets, _horizontalMatch);
        _verticalMatch = !vertical || bypass ? null : FindMatch(placement.Y, placement.Height, zoom, _verticalTargets, _verticalMatch);
        var snapped = placement with
        {
            X = _horizontalMatch is { } x ? x.Target.Position - x.Offset : placement.X,
            Y = _verticalMatch is { } y ? y.Target.Position - y.Offset : placement.Y
        };
        return new(snapped, MakeGuide(_horizontalMatch, snapped.Y, snapped.Height),
            MakeGuide(_verticalMatch, snapped.X, snapped.Width));
    }

    // 한 축의 양끝과 중심을 생성하고 안내선 길이에 사용할 반대 축 범위를 보관합니다.
    private static IEnumerable<AxisTarget> CreateAxisTargets(double start, double size, double crossStart, double crossSize)
    {
        yield return new(start, crossStart, crossStart + crossSize, false);
        yield return new(start + size, crossStart, crossStart + crossSize, false);
        yield return new(start + size / 2, crossStart, crossStart + crossSize, true);
    }

    // 기존 정렬을 해제 거리까지 유지하고 새 정렬은 가장 가까운 가장자리끼리 또는 중심끼리 선택합니다.
    private static AxisMatch? FindMatch(double start, double size, double zoom, AxisTarget[] targets, AxisMatch? previous)
    {
        if (previous is not null && Math.Abs(start + previous.Offset - previous.Target.Position) * zoom <= ReleaseDistance)
            return previous;
        AxisMatch? best = null;
        var distance = AcquireDistance;
        foreach (var target in targets)
        {
            for (var anchor = 0; anchor < (target.Center ? 1 : 2); anchor++)
            {
                var offset = target.Center ? size / 2 : anchor * size;
                var candidate = Math.Abs(start + offset - target.Position) * zoom;
                if (candidate > distance || (best is not null && candidate >= distance)) continue;
                best = new(target, offset);
                distance = candidate;
            }
        }
        return best;
    }

    // 정렬된 두 영상의 범위를 연결하되 안내선을 이미지 데이터에 포함하지 않습니다.
    private static VideoPlacementSnapGuide? MakeGuide(AxisMatch? match, double start, double size) =>
        match is null ? null : new(match.Target.Position, Math.Min(match.Target.Start, start), Math.Max(match.Target.End, start + size));
}
