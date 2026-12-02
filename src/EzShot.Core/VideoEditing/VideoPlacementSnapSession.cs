using EzShot.NativeBridge;

namespace EzShot.Core.VideoEditing;

public sealed record VideoPlacementSnapGuide(double Position, double Start, double End);
public sealed record VideoPlacementSnapResult(VideoPlacement Placement,
    VideoPlacementSnapGuide? VerticalGuide, VideoPlacementSnapGuide? HorizontalGuide);

public sealed partial class VideoPlacementSnapSession : IDisposable
{
    public const double AcquireDistance = 6;
    public const double ReleaseDistance = 10;
    private readonly Guid _selectedId;
    private readonly NativePlacementSnap _native;

    // 단일 선택도 공통 네이티브 스냅 세션으로 연결합니다.
    public VideoPlacementSnapSession(VideoTimelineProject project, Guid selectedId, TimeSpan playhead)
        : this(project, selectedId, new HashSet<Guid> { selectedId }, playhead) { }

    // 장면과 선택 식별자를 전달하고 드래그 동안 사용할 기준은 Rust가 소유합니다.
    public VideoPlacementSnapSession(VideoTimelineProject project, Guid selectedId, IReadOnlySet<Guid> selectedIds, TimeSpan playhead)
    {
        _selectedId = selectedId;
        var active = VideoTimelineLayout.GetActiveClips(project, playhead).Select(c => c.PlacementId).ToArray();
        var canvas = project.CanvasBounds;
        _native = new(selectedId, VideoNativeGeometry.Items(project.Placements), active, selectedIds.ToArray(),
            new(canvas.X, canvas.Y, canvas.Width, canvas.Height));
    }

    // 이동 결과와 실제로 맞은 안내선만 네이티브 세션에서 받아 표시 모델로 변환합니다.
    public VideoPlacementSnapResult Snap(VideoPlacement placement, double zoom,
        bool horizontal = true, bool vertical = true, bool bypass = false)
    {
        if (placement.Id != _selectedId || !double.IsFinite(zoom) || zoom <= 0)
            throw new ArgumentException("스냅 대상 또는 화면 배율이 유효하지 않습니다.");
        var result = _native.Move(placement.Id, VideoNativeGeometry.Rect(placement), zoom, horizontal, vertical, bypass);
        return Result(placement, result);
    }

    // 좌표와 안내선을 공개 모델로 옮기며 도형의 편집 속성은 유지합니다.
    private static VideoPlacementSnapResult Result(VideoPlacement basis, NativeSnapResult result) =>
        new(VideoNativeGeometry.Apply(basis, result.Bounds),
            (result.Flags & 1) == 0 ? null : new(result.Vertical.Position, result.Vertical.Start, result.Vertical.End),
            (result.Flags & 2) == 0 ? null : new(result.Horizontal.Position, result.Horizontal.Start, result.Horizontal.End));

    // 드래그 확정·취소 또는 창 종료 때 네이티브 목표와 상태를 즉시 반환합니다.
    public void Dispose() => _native.Dispose();
}
