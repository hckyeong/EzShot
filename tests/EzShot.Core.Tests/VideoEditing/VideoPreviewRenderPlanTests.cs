using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPreviewRenderPlanTests
{
    // 같은 영상의 재생 위치와 보기 상태 변경은 키를 유지한다.
    [Fact]
    public void NonPixelStateRetainsKeys()
    {
        var project = CreateProject();
        var changed = new VideoTimelineProject(project.ProjectId, project.SchemaVersion, project.Settings, project.Clips,
            TimeSpan.FromSeconds(1), 200, project.Tracks.Select(t => t with { Name = "변경", IsMuted = true }).ToArray(),
            project.Placements, new(2, 30, 40));
        Assert.Equal(Plan(project).GetKey(10), Plan(changed).GetKey(10));
    }

    // 중간 클립 추가로 경계가 갈려도 영향 밖 프레임은 재사용한다.
    [Fact]
    public void InsertingClipOnlyInvalidatesItsActiveRange()
    {
        var project = CreateProject();
        var added = project.Clips[0] with { Id = Guid.NewGuid(), Start = TimeSpan.FromSeconds(1), SourceOut = TimeSpan.FromSeconds(1) };
        var changed = new VideoTimelineProject(project.ProjectId, project.SchemaVersion, project.Settings,
            [.. project.Clips, added], project.Playhead, 80, project.Tracks, project.Placements);
        var before = Plan(project); var after = Plan(changed);
        Assert.True(after.IsValid(before.GetKey(10)));
        Assert.False(after.IsValid(before.GetKey(40)));
        Assert.True(after.IsValid(before.GetKey(80)));
    }

    // 원본 버전과 전체 배속 및 캔버스 변경은 이전 키를 무효화한다.
    [Fact]
    public void PixelStateInvalidatesKeys()
    {
        var project = CreateProject(); var before = Plan(project);
        var version = new VideoPreviewRenderPlan(project, 100, 100, 1,
            new Dictionary<Guid, string> { [project.Clips[0].AssetId] = "변경" });
        Assert.False(version.IsValid(before.GetKey(10)));
        foreach (var changed in new[]
        {
            new VideoTimelineProject(project.ProjectId, project.SchemaVersion, project.Settings with { PlaybackSpeed = 2 }, project.Clips, TimeSpan.Zero, 80, project.Tracks, project.Placements),
            new VideoTimelineProject(project.ProjectId, project.SchemaVersion, project.Settings, project.Clips, TimeSpan.Zero, 80, project.Tracks, project.Placements.Select(p => p with { X = -10 }).ToArray())
        }) Assert.False(Plan(changed).IsValid(before.GetKey(10)));
    }

    // 프레임 번호와 표시 시각의 기존 반올림 규칙을 유지한다.
    [Fact]
    public void FrameRoundingMatchesPlayback()
    {
        var plan = Plan(CreateProject());
        Assert.Equal(2, plan.FrameIndex(TimeSpan.FromMilliseconds(50)));
        Assert.Equal(333333, plan.PositionAt(1).Ticks);
        Assert.Throws<ArgumentOutOfRangeException>(() => plan.GetKey(plan.TotalFrames));
    }

    // 시험용 합성 프로젝트를 생성한다.
    private static VideoTimelineProject CreateProject() => VideoTimelineTestProject.Sequential(new(100, 100),
        [new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(4))]);

    // 원본 버전을 고정한 렌더 계획을 생성한다.
    private static VideoPreviewRenderPlan Plan(VideoTimelineProject project) => new(project, 100, 100, 1,
        project.Clips.Select(c => c.AssetId).Distinct().ToDictionary(id => id, _ => "원본"));
}
