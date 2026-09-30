using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPlacementResizeTests
{
    // 네 변 중앙은 비율 옵션과 Shift에 관계없이 해당 축만 바꾸고 반대 변을 유지합니다.
    [Theory]
    [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)]
    public void SideHandlesIgnoreAspectAndShift(int handle)
    {
        foreach (var aspect in new[] { false, true })
        foreach (var shift in new[] { false, true })
        {
            var original = new VideoPlacement(Guid.NewGuid(), 100, 100, 200, 100, aspect, false);
            var (sx, sy) = VideoPlacementResize.GetDirection(handle);
            var resized = VideoPlacementResize.Transform(original, handle, 30 * sx + 7 * Math.Abs(sy),
                20 * sy + 9 * Math.Abs(sx), shift, false);
            Assert.Equal(sx == 0 ? 200 : 230, resized.Width);
            Assert.Equal(sy == 0 ? 100 : 120, resized.Height);
            Assert.Equal(sx < 0 ? 70 : 100, resized.X);
            Assert.Equal(sy < 0 ? 80 : 100, resized.Y);
            Assert.Equal(aspect, resized.PreserveAspect);
            Assert.True(resized.Stretch);
        }
    }

    // 중심 기준 조절에서도 변 중앙은 한 축만 늘리고 원래 영상 중심을 보존합니다.
    [Theory]
    [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)]
    public void CenteredSideHandlesKeepCenter(int handle)
    {
        var original = new VideoPlacement(Guid.NewGuid(), -100.5, -30.25, 200, 100);
        var (sx, sy) = VideoPlacementResize.GetDirection(handle);
        var resized = VideoPlacementResize.Transform(original, handle, 20 * sx, 10 * sy, true, true);
        Assert.Equal(sx == 0 ? 200 : 240, resized.Width);
        Assert.Equal(sy == 0 ? 100 : 120, resized.Height);
        Assert.Equal(original.X + original.Width / 2, resized.X + resized.Width / 2);
        Assert.Equal(original.Y + original.Height / 2, resized.Y + resized.Height / 2);
    }

    // 기존 모서리의 비율 고정과 반대 모서리 또는 중심 고정이 그대로 유지됩니다.
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void CornerConstraintsRemainCompatible(int handle)
    {
        var original = new VideoPlacement(Guid.NewGuid(), 100, 100, 200, 100, false);
        var (sx, sy) = VideoPlacementResize.GetDirection(handle);
        foreach (var centered in new[] { false, true })
        {
            var resized = VideoPlacementResize.Transform(original, handle, 30 * sx, 5 * sy, true, centered);
            Assert.Equal(centered ? 260 : 230, resized.Width, 9);
            Assert.Equal(resized.Width / 2, resized.Height, 9);
            Assert.Equal(original.X + (centered ? original.Width / 2 : sx < 0 ? original.Width : 0),
                resized.X + (centered ? resized.Width / 2 : sx < 0 ? resized.Width : 0), 9);
            Assert.Equal(original.Y + (centered ? original.Height / 2 : sy < 0 ? original.Height : 0),
                resized.Y + (centered ? resized.Height / 2 : sy < 0 ? resized.Height : 0), 9);
        }
    }

    // 포인터가 반대 변을 넘어도 뒤집지 않고 조절 축을 최소 1픽셀로 제한합니다.
    [Theory]
    [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)]
    public void SideHandlesDoNotFlip(int handle)
    {
        var original = new VideoPlacement(Guid.NewGuid(), 100, 100, 200, 100);
        var (sx, sy) = VideoPlacementResize.GetDirection(handle);
        var resized = VideoPlacementResize.Transform(original, handle, -1000 * sx, -1000 * sy, false, false);
        Assert.Equal(sx == 0 ? 200 : 1, resized.Width);
        Assert.Equal(sy == 0 ? 100 : 1, resized.Height);
    }

    // 네 방향에서 움직이는 변만 다른 영상에 붙이며 고정된 반대 축의 위치와 크기를 보존합니다.
    [Theory]
    [InlineData(4, -196, -200)] [InlineData(5, 596, 600)]
    [InlineData(6, -96, -100)] [InlineData(7, 496, 500)]
    public void MovingEdgeSnapsInEveryDirection(int handle, double rawEdge, double expectedEdge)
    {
        var (project, selected) = CreateScene(-200, -100, 800, 600);
        var point = VideoPlacementResize.GetHandlePosition(selected, handle);
        var raw = VideoPlacementResize.Transform(selected, handle, handle < 6 ? rawEdge - point.X : 0,
            handle >= 6 ? rawEdge - point.Y : 0, true, false);
        var snap = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero).SnapResize(selected, raw, handle, 1, shift: true);
        var edge = VideoPlacementResize.GetHandlePosition(snap.Placement, handle);
        Assert.Equal(expectedEdge, handle < 6 ? edge.X : edge.Y);
        Assert.Equal(handle < 6, snap.VerticalGuide is not null);
        Assert.Equal(handle >= 6, snap.HorizontalGuide is not null);
        Assert.Equal(handle < 6 ? selected.Height : selected.Width, handle < 6 ? snap.Placement.Height : snap.Placement.Width);
    }

    // 화면 배율에 따른 흡착·해제와 Ctrl 해제가 크기 보정의 누적 없이 적용됩니다.
    [Theory]
    [InlineData(.25)] [InlineData(1)] [InlineData(2)] [InlineData(8)]
    public void ResizeSnapUsesScreenDistanceAndCanBeReleased(double zoom)
    {
        var (project, selected) = CreateScene(-200, -100, 800, 600);
        var session = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero);
        var raw = selected with { Width = 500 + 5 / zoom };
        Assert.Equal(500, session.SnapResize(selected, raw, 5, zoom).Placement.Width);
        Assert.Equal(500, session.SnapResize(selected, raw with { Width = 500 + 9 / zoom }, 5, zoom).Placement.Width);
        var released = session.SnapResize(selected, raw with { Width = 500 + 11 / zoom }, 5, zoom);
        Assert.Null(released.VerticalGuide);
        var bypass = session.SnapResize(selected, raw, 5, zoom, bypass: true);
        Assert.Equal(raw, bypass.Placement);
        Assert.Null(bypass.VerticalGuide);
        Assert.Null(session.SnapResize(selected, raw with { Width = 500 + 9 / zoom }, 5, zoom).VerticalGuide);
    }

    // 비율 고정 모서리는 양축 후보를 독립 적용하지 않고 하나의 비율로 양쪽 정렬을 만족시킵니다.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void CornerSnapPreservesAspectAndAnchor(bool centered)
    {
        var (project, selected) = CreateScene(500, 300, 100, 100);
        var raw = VideoPlacementResize.Transform(selected, 3, centered ? 196 : 197, 0, false, centered);
        var result = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero).SnapResize(selected, raw, 3, 1, centered: centered);
        Assert.Equal(500, result.Placement.X + result.Placement.Width);
        Assert.Equal(300, result.Placement.Y + result.Placement.Height);
        Assert.Equal(2, result.Placement.Width / result.Placement.Height);
        Assert.NotNull(result.VerticalGuide);
        Assert.NotNull(result.HorizontalGuide);
        Assert.Equal(centered ? 200 : 100, result.Placement.X + (centered ? result.Placement.Width / 2 : 0));
        Assert.Equal(centered ? 150 : 100, result.Placement.Y + (centered ? result.Placement.Height / 2 : 0));
    }

    // 맞지 않는 양축 후보가 동시에 있어도 더 가까운 기준에만 붙고 거짓 안내선을 만들지 않습니다.
    [Fact]
    public void AspectLockedResizeRejectsIncompatibleSecondGuide()
    {
        var (project, selected) = CreateScene(500, 303, 100, 100);
        var raw = VideoPlacementResize.Transform(selected, 3, 197, 0, false, false);
        var result = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero).SnapResize(selected, raw, 3, 1);
        Assert.Equal(400, result.Placement.Width);
        Assert.Equal(200, result.Placement.Height);
        Assert.NotNull(result.VerticalGuide);
        Assert.Null(result.HorizontalGuide);
    }

    // 비율을 해제한 모서리는 두 축의 다른 기준에 각각 붙을 수 있습니다.
    [Fact]
    public void UnlockedCornerSnapsBothAxesIndependently()
    {
        var (project, selected) = CreateScene(500, 303, 100, 100);
        selected = selected with { PreserveAspect = false };
        var raw = VideoPlacementResize.Transform(selected, 3, 197, 100, false, false);
        var result = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero).SnapResize(selected, raw, 3, 1);
        Assert.Equal(400, result.Placement.Width);
        Assert.Equal(203, result.Placement.Height);
        Assert.NotNull(result.VerticalGuide);
        Assert.NotNull(result.HorizontalGuide);
    }

    // 최소 크기 미만으로 접히는 정렬 후보는 버리고 유효한 원시 크기를 유지합니다.
    [Fact]
    public void ResizeSnapDoesNotCollapsePastFixedEdge()
    {
        var (project, selected) = CreateScene(299.5, -100, 100, 100);
        var raw = VideoPlacementResize.Transform(selected, 4, 1000, 0, false, false);
        var result = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero).SnapResize(selected, raw, 4, 1);
        Assert.Equal(raw, result.Placement);
        Assert.Null(result.VerticalGuide);
    }

    // 크기 조절 스냅에서도 비활성 영상을 제외하고 시작 시점의 프로젝트를 변경하지 않습니다.
    [Fact]
    public void ResizeSnapExcludesInactiveSourcesAndKeepsProject()
    {
        var (project, selected) = CreateScene(-200, -100, 800, 600);
        var editor = new VideoTimelineEditor(project);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), 20, 20, 150, 150);
        var before = editor.Project;
        var raw = selected with { Width = 52 };
        var result = new VideoPlacementSnapSession(before, selected.Id, TimeSpan.Zero).SnapResize(selected, raw, 5, 1);
        Assert.Equal(raw, result.Placement);
        Assert.Null(result.VerticalGuide);
        Assert.Same(before, editor.Project);
    }

    // 크기 조절 대상과 공간 기준용 영상을 같은 시각에 배치합니다.
    private static (VideoTimelineProject Project, VideoPlacement Selected) CreateScene(double x, double y, double width, double height)
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.Zero, 200, 100, 100, 100);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.Zero, width, height, x, y);
        return (editor.Project, editor.Project.Placements[0]);
    }
}
