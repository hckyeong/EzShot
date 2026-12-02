using EzShot.Core.VideoEditing;
namespace EzShot.Core.Tests.VideoEditing;
// 기존 캔버스와 배치 좌표 계산을 보존한 비교 전용 구현입니다.
internal static class ReferenceSpatialGeometry
{
    // 자르기 영역을 검증하고 보이는 객체의 합집합을 출력 가능한 짝수 크기로 계산한다.
    public static VideoCanvasBounds GetCanvasBounds(VideoTimelineProject project)
    {
        var referencedIds = project.Clips.Where(c => c is not null).Select(c => c.PlacementId).ToHashSet();
        var placements = project.Placements.Where(p => p is not null && referencedIds.Contains(p.Id)).ToArray();
        foreach (var p in project.Placements)
        {
            if (p is null || !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Width) ||
                !double.IsFinite(p.Height) || p.Width <= 0 || p.Height <= 0 ||
                !double.IsFinite(p.X + p.Width) || !double.IsFinite(p.Y + p.Height))
                throw new ArgumentException("화면 배치가 유효하지 않습니다.");
            ReferencePlacementCrop.Validate(p.Crop);
            if (p.Crop is not null) _ = ReferencePlacementCrop.GetFullBounds(p);
        }
        if (placements.Length == 0) return project.HasContent
            ? project.RetainedCanvasBounds ?? new(0, 0, project.Settings.Width, project.Settings.Height) : new(0, 0, 0, 0);
        var x = Math.Floor(placements.Min(p => p.X));
        var y = Math.Floor(placements.Min(p => p.Y));
        return new(x, y, EvenSize(Math.Ceiling(placements.Max(p => p.X + p.Width)) - x),
            EvenSize(Math.Ceiling(placements.Max(p => p.Y + p.Height)) - y));
    }

    // 정수 올림한 크기를 짝수로 맞추고 정수 범위를 확인한다.
    private static int EvenSize(double size)
    {
        var result = Math.Ceiling(size / 2) * 2;
        if (!double.IsFinite(result) || result <= 0 || result > int.MaxValue)
            throw new ArgumentException("캔버스 크기가 표현 가능한 범위를 벗어납니다.");
        return (int)result;
    }

    // 원본 비율 유지 모드에서는 잘린 원본의 비율로 실제 영상 영역을 중앙 정렬한다.
    public static VideoPlacement GetContentBounds(VideoPlacement placement, int sourceWidth, int sourceHeight)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0) throw new ArgumentException("원본 크기가 유효하지 않습니다.");
        if (placement.Stretch) return placement;
        var crop = placement.Crop ?? new();
        var visibleWidth = sourceWidth * (crop.Right - crop.Left);
        var visibleHeight = sourceHeight * (crop.Bottom - crop.Top);
        var scale = Math.Min(placement.Width / visibleWidth, placement.Height / visibleHeight);
        var width = visibleWidth * scale;
        var height = visibleHeight * scale;
        return placement with { X = placement.X + (placement.Width - width) / 2, Y = placement.Y + (placement.Height - height) / 2, Width = width, Height = height };
    }
}
