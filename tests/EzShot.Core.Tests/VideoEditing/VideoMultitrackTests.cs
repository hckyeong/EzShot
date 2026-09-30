using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoMultitrackTests
{
    // 음수 원점과 크기 변경 및 삭제에 따라 합집합이 확대와 축소되는지 확인한다.
    [Fact]
    public void CanvasFollowsAllPlacementsAndPreservesCoordinates()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero, 101, 99, -50, -20);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.Zero, 100, 100, 200, 80);
        Assert.Equal(new VideoCanvasBounds(-50, -20, 350, 200), editor.Project.CanvasBounds);
        var first = editor.Project.Placements[0];
        var second = editor.Project.Placements[1];
        editor.UpdatePlacement(second with { X = -40, Y = -10, Width = 20, Height = 20 });
        Assert.Equal(new VideoCanvasBounds(-50, -20, 102, 100), editor.Project.CanvasBounds);
        Assert.Equal(first, editor.Project.Placements[0]);
        editor.Remove(editor.Project.Clips[0].Id);
        Assert.Equal(new VideoCanvasBounds(-40, -10, 20, 20), editor.Project.CanvasBounds);
        editor.Undo();
        Assert.Equal(new VideoCanvasBounds(-50, -20, 102, 100), editor.Project.CanvasBounds);
        editor.Undo();
        Assert.Equal(new VideoCanvasBounds(-50, -20, 350, 200), editor.Project.CanvasBounds);
    }

    // 시간 및 별도 보기 변경이 화면 배치와 출력 해상도를 변경하지 않는지 확인한다.
    [Fact]
    public void TimingAndViewsDoNotChangeResolution()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero, 101, 99);
        var bounds = editor.Project.CanvasBounds;
        var id = editor.Project.Clips[0].Id;
        editor.Move(id, TimeSpan.FromSeconds(2));
        editor.Trim(id, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4));
        editor.SetSettings(editor.Project.Settings with { PlaybackSpeed = 2, Width = 8000 });
        editor.SetViewState(TimeSpan.FromSeconds(1), 170);
        editor.SetCompositionView(new(2, -10, 50));
        Assert.Equal(bounds, editor.Project.CanvasBounds);
        Assert.Equal(102, editor.Project.Settings.Width);
        editor.Undo();
        Assert.Equal(new VideoCompositionView(2, -10, 50), editor.Project.CompositionView);
        Assert.Equal(170, editor.Project.PixelsPerSecond);
    }

    // 선택 분할은 객체 참조를 공유하고 마지막 조각 제거에서만 객체를 정리한다.
    [Fact]
    public void SelectedSplitSharesPlacementAndRejectsSameTrackOverlap()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero, 100, 100);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero, 200, 200);
        var selected = editor.Project.Clips[1];
        Assert.True(editor.Split(TimeSpan.FromSeconds(2), selected.Id));
        Assert.Equal(2, editor.Project.Placements.Count);
        var pieces = editor.Project.Clips.Where(c => c.TrackId == selected.TrackId).ToArray();
        Assert.All(pieces, c => Assert.Equal(selected.PlacementId, c.PlacementId));
        var before = editor.Project;
        Assert.Throws<ArgumentException>(() => editor.Move(pieces[1].Id, TimeSpan.FromSeconds(1)));
        Assert.Same(before, editor.Project);
        editor.Remove(pieces[0].Id);
        Assert.Equal(2, editor.Project.Placements.Count);
        editor.Remove(pieces[1].Id);
        Assert.Single(editor.Project.Placements);
        Assert.Single(editor.Project.Tracks);
    }

    // 활성 클립 반환 순서와 음소거 및 객체 맞춤 계산을 확인한다.
    [Fact]
    public void TrackOrderMuteAndContainRemainIndependent()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero, 100, 100);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), 100, 100);
        var first = editor.Project.Clips[0];
        editor.ReorderTrack(first.TrackId, 1);
        editor.SetTrackMuted(first.TrackId, true);
        Assert.Equal(first.Id, VideoTimelineLayout.GetActiveClips(editor.Project, TimeSpan.FromSeconds(1))[^1].Id);
        Assert.True(editor.Project.Tracks[^1].IsMuted);
        Assert.Single(VideoTimelineLayout.GetActiveClips(editor.Project, TimeSpan.FromSeconds(3)));
        var contained = VideoTimelineLayout.GetContentBounds(new(Guid.NewGuid(), -20, 10, 100, 100, Stretch: false), 200, 100);
        Assert.Equal((-20d, 35d, 100d, 50d), (contained.X, contained.Y, contained.Width, contained.Height));
    }

    // 유한하지 않은 객체나 정수 한도를 넘는 캔버스를 이력 변경 전에 거부한다.
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(2147483647)]
    public void InvalidGeometryDoesNotCommit(double width)
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        Assert.Throws<ArgumentException>(() => editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(1), TimeSpan.Zero, width, 100));
        Assert.Empty(editor.Project.Clips);
        Assert.False(editor.CanUndo);
    }
    // 소수 음수 경계를 바깥 정수로 맞추고 미참조 객체와 빈 프로젝트를 제외한다.
    [Fact]
    public void FractionalBoundsIgnoreUnusedPlacements()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        Assert.Equal(new VideoCanvasBounds(0, 0, 0, 0), editor.Project.CanvasBounds);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.Zero, 100.1, 50.1, -0.2, -0.4);
        var p = editor.Project;
        var withUnused = new VideoTimelineProject(p.ProjectId, p.SchemaVersion, p.Settings, p.Clips, p.Playhead, p.PixelsPerSecond,
            p.Tracks, p.Placements.Append(new VideoPlacement(Guid.NewGuid(), -5000, -5000, 10000, 10000)).ToArray());
        Assert.Equal(new VideoCanvasBounds(-1, -1, 102, 52), withUnused.CanvasBounds);
        Assert.Equal(-0.2, withUnused.Placements[0].X);
        Assert.Equal(-0.4, withUnused.Placements[0].Y);
    }

    // 없는 참조와 중복 식별자 및 같은 트랙 중복 구간을 거부한다.
    [Fact]
    public void InvalidReferencesAndDuplicateIdentifiersAreRejected()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.Zero, 100, 100);
        var p = editor.Project;
        Assert.Throws<ArgumentException>(() => VideoTimelineEditor.Validate(new(p.ProjectId, p.SchemaVersion, p.Settings,
            [p.Clips[0] with { TrackId = Guid.NewGuid() }], p.Playhead, p.PixelsPerSecond, p.Tracks, p.Placements)));
        Assert.Throws<ArgumentException>(() => VideoTimelineEditor.Validate(new(p.ProjectId, p.SchemaVersion, p.Settings,
            p.Clips, p.Playhead, p.PixelsPerSecond, p.Tracks, [p.Placements[0], p.Placements[0]])));
        Assert.Throws<ArgumentException>(() => VideoTimelineEditor.Validate(new(p.ProjectId, p.SchemaVersion, p.Settings,
            [p.Clips[0], p.Clips[0] with { Id = Guid.NewGuid() }], p.Playhead, p.PixelsPerSecond, p.Tracks, p.Placements)));
    }
}
