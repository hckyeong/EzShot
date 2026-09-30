using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPlacementSnapTests
{
    // 위·아래·중앙 정렬과 위아래로 맞닿는 배치를 확인합니다.
    [Theory]
    [InlineData(104, 100)]
    [InlineData(157, 160)]
    [InlineData(127, 130)]
    [InlineData(57, 60)]
    [InlineData(197, 200)]
    public void AlignsVerticalEdgesAndCenters(double rawY, double expectedY)
    {
        var (project, selected) = CreateScene();
        var result = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero)
            .Snap(selected with { Y = rawY }, 1, horizontal: false);
        Assert.Equal(expectedY, result.Placement.Y);
        Assert.Equal(selected.X, result.Placement.X);
        Assert.NotNull(result.HorizontalGuide);
        Assert.Null(result.VerticalGuide);
    }

    // 좌·우·중앙 정렬과 좌우로 맞닿는 배치를 확인합니다.
    [Theory]
    [InlineData(104, 100)]
    [InlineData(217, 220)]
    [InlineData(157, 160)]
    [InlineData(17, 20)]
    [InlineData(297, 300)]
    public void AlignsHorizontalEdgesAndCenters(double rawX, double expectedX)
    {
        var (project, selected) = CreateScene();
        var result = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero)
            .Snap(selected with { X = rawX }, 1, vertical: false);
        Assert.Equal(expectedX, result.Placement.X);
        Assert.Equal(selected.Y, result.Placement.Y);
        Assert.NotNull(result.VerticalGuide);
        Assert.Null(result.HorizontalGuide);
    }

    // 서로 다른 보기 배율에서도 같은 화면 거리에서 붙고 범위를 벗어나면 붙지 않습니다.
    [Theory]
    [InlineData(.25)]
    [InlineData(.5)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(8)]
    public void UsesScreenDistanceAtEveryZoom(double zoom)
    {
        var (project, selected) = CreateScene(large: true);
        var session = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero);
        var near = session.Snap(selected with { Y = 100 + 5 / zoom }, zoom, horizontal: false);
        Assert.Equal(100, near.Placement.Y);
        var outside = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero)
            .Snap(selected with { Y = 100 + 7 / zoom }, zoom, horizontal: false);
        Assert.Null(outside.HorizontalGuide);
    }

    // 이미 붙은 정렬은 작은 흔들림에 풀리지 않으며 충분히 끌면 원시 위치로 빠져나옵니다.
    [Fact]
    public void RetainsUntilReleaseDistanceWithoutAccumulatingCorrections()
    {
        var (project, selected) = CreateScene();
        var session = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero);
        Assert.Equal(100, session.Snap(selected with { Y = 105 }, 1, horizontal: false).Placement.Y);
        Assert.Equal(100, session.Snap(selected with { Y = 110 }, 1, horizontal: false).Placement.Y);
        var released = session.Snap(selected with { Y = 111 }, 1, horizontal: false);
        Assert.Equal(111, released.Placement.Y);
        Assert.Null(released.HorizontalGuide);
    }

    // 임시 해제와 축 고정은 해당 축의 정렬 상태까지 지웁니다.
    [Fact]
    public void BypassAndAxisLockClearLatchedGuides()
    {
        var (project, selected) = CreateScene();
        var session = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero);
        var raw = selected with { X = 104, Y = 104 };
        var snapped = session.Snap(raw, 1);
        Assert.Equal((100d, 100d), (snapped.Placement.X, snapped.Placement.Y));
        var free = session.Snap(raw, 1, bypass: true);
        Assert.Equal(raw, free.Placement);
        Assert.Null(free.HorizontalGuide);
        Assert.Null(free.VerticalGuide);
        var afterBypass = session.Snap(raw with { Y = 108 }, 1, horizontal: false);
        Assert.Equal(108, afterBypass.Placement.Y);
        Assert.Null(afterBypass.HorizontalGuide);
        var axis = session.Snap(raw, 1, vertical: false);
        Assert.Equal(100, axis.Placement.X);
        Assert.Equal(104, axis.Placement.Y);
        Assert.Null(axis.HorizontalGuide);
    }

    // 자동 캔버스가 변하더라도 드래그 시작 시의 중심과 가장자리를 기준으로 사용합니다.
    [Fact]
    public void UsesFrozenCanvasAndDoesNotMutateProject()
    {
        var (project, selected) = CreateScene();
        var session = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero);
        var before = project.CanvasBounds;
        var raw = selected with { X = 354, Y = 1000 };
        var result = session.Snap(raw, 1, vertical: false);
        Assert.Equal(350, result.Placement.X);
        Assert.Equal(390, result.VerticalGuide!.Position);
        Assert.Equal(100, result.VerticalGuide.Start);
        Assert.Equal(1040, result.VerticalGuide.End);
        Assert.Equal(before, project.CanvasBounds);
        Assert.Equal(selected, project.Placements.Single(p => p.Id == selected.Id));
    }

    // 다른 시각의 영상과 선택 영상 자체는 개별 정렬 기준으로 사용하지 않습니다.
    [Fact]
    public void ExcludesInactiveAndSelectedPlacements()
    {
        var (project, selected) = CreateScene();
        var editor = new VideoTimelineEditor(project);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), 40, 40, 250, 260);
        var session = new VideoPlacementSnapSession(editor.Project, selected.Id, TimeSpan.Zero);
        var inactive = session.Snap(selected with { Y = 264 }, 1, horizontal: false);
        Assert.Null(inactive.HorizontalGuide);
        var selfCenter = session.Snap(selected with { X = 524 }, 1, vertical: false);
        Assert.Null(selfCenter.VerticalGuide);
    }

    // 가장 가까운 대상을 선택하고 중심을 다른 영상의 가장자리로 끌어당기지 않습니다.
    [Fact]
    public void ChoosesNearestCompatibleAnchor()
    {
        var (project, selected) = CreateScene();
        var editor = new VideoTimelineEditor(project);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.Zero, 100, 80, 400, 108);
        var nearest = new VideoPlacementSnapSession(editor.Project, selected.Id, TimeSpan.Zero)
            .Snap(selected with { Y = 105 }, 1, horizontal: false);
        Assert.Equal(108, nearest.Placement.Y);
        var centerNearEdge = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero)
            .Snap(selected with { Y = 80 }, 1, horizontal: false);
        Assert.Null(centerNearEdge.HorizontalGuide);
    }

    // 음수와 소수 좌표에서도 크기나 비율을 바꾸지 않고 양축 정렬합니다.
    [Fact]
    public void SupportsNegativeFractionalCoordinates()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.Zero, 200, 100, -300.5, -200.25);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.Zero, 80, 40, 600, 500);
        var selected = editor.Project.Placements[^1];
        var result = new VideoPlacementSnapSession(editor.Project, selected.Id, TimeSpan.Zero)
            .Snap(selected with { X = -96.5, Y = -196.25 }, 1);
        Assert.Equal(-100.5, result.Placement.X);
        Assert.Equal(-200.25, result.Placement.Y);
        Assert.Equal(selected.Width, result.Placement.Width);
        Assert.Equal(selected.Height, result.Placement.Height);
    }

    // 정렬 대상 간 거리가 명확한 기본 장면 또는 배율 검사용 큰 장면을 생성합니다.
    private static (VideoTimelineProject Project, VideoPlacement Selected) CreateScene(bool large = false)
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.Zero, large ? 2000 : 200, large ? 1000 : 100, 100, 100);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.Zero, 80, 40, large ? 3000 : 600, large ? 2000 : 500);
        return (editor.Project, editor.Project.Placements[^1]);
    }
}
