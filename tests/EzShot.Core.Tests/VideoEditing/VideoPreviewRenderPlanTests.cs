using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPreviewRenderPlanTests
{
    // 앞뒤 트림은 표시 범위만 줄이고 남은 출력 격자의 원본 표본 키를 유지합니다.
    [Fact]
    public void TrimsReuseOnlyRemainingActiveFramesAndFpsChangeDoesNotReuse()
    {
        var project = CreateProject(); var before = Plan(project);
        var clip = project.Clips[0];
        var trimmed = new VideoTimelineProject(project.ProjectId, project.SchemaVersion, project.Settings,
            [clip with { SourceIn = TimeSpan.FromSeconds(1), Start = TimeSpan.FromSeconds(1), SourceOut = TimeSpan.FromSeconds(3) }],
            TimeSpan.Zero, 80, project.Tracks, project.Placements);
        var after = Plan(trimmed);
        Assert.False(after.IsValid(before.GetKey(0)));
        Assert.True(after.IsValid(before.GetKey(30)));
        Assert.True(after.IsValid(before.GetKey(89)));
        Assert.False(after.IsValid(before.GetKey(90)));
        var faster = new VideoTimelineProject(project.ProjectId, project.SchemaVersion, project.Settings with { FrameRateNumerator = 60 },
            project.Clips, TimeSpan.Zero, 80, project.Tracks, project.Placements);
        Assert.False(Plan(faster).IsValid(before.GetKey(30)));
    }

    // 텍스트 전용 속성은 사각형 픽셀을 바꾸지 않지만 실제 테두리 너비는 변경합니다.
    [Fact]
    public void EffectKindsIgnoreInactiveStyleButKeepRenderedStyle()
    {
        var project = CreateProject();
        var track = new VideoEffectTrack(Guid.NewGuid(), "효과");
        var effect = new VideoEffect(Guid.NewGuid(), track.Id, VideoEffectKind.Rectangle, TimeSpan.Zero, TimeSpan.FromSeconds(4),
            10, 10, 20, 20, new());
        // 공통 영상 상태에 검사할 효과 하나만 넣습니다.
        VideoPreviewRenderPlan With(VideoEffect item) => Plan(new(project.ProjectId, project.SchemaVersion, project.Settings,
            project.Clips, TimeSpan.Zero, 80, project.Tracks, project.Placements, effects: [item], effectTracks: [track]));
        Assert.True(With(effect).HasSamePixels(With(effect with { Style = effect.Style with { Text = "무관", FontSize = 80, Strength = 99 } })));
        Assert.False(With(effect).HasSamePixels(With(effect with { Style = effect.Style with { StrokeWidth = 9 } })));
        Assert.True(Plan(project).HasSamePixels(With(effect with { Style = effect.Style with { Opacity = 0 } })));
    }

    // 원본 시각이 연속인 단순 컷과 편집 전용 비율 옵션은 전체 픽셀 계약을 유지합니다.
    [Theory]
    [InlineData(30, 1)]
    [InlineData(60, 1)]
    [InlineData(30000, 1001)]
    public void ContinuousCutAndAspectOptionRetainCompletePlan(int numerator, int denominator)
    {
        var original = CreateProject();
        var settings = original.Settings with { FrameRateNumerator = numerator, FrameRateDenominator = denominator };
        var clip = original.Clips[0];
        var project = new VideoTimelineProject(original.ProjectId, original.SchemaVersion, settings, original.Clips,
            TimeSpan.Zero, 80, original.Tracks, original.Placements);
        var split = new VideoTimelineProject(project.ProjectId, project.SchemaVersion, settings,
            [clip with { SourceOut = TimeSpan.FromSeconds(2) }, clip with { Id = Guid.NewGuid(), SourceIn = TimeSpan.FromSeconds(2), Start = TimeSpan.FromSeconds(2) }],
            TimeSpan.Zero, 80, project.Tracks, project.Placements.Select(p => p with { PreserveAspect = !p.PreserveAspect }).ToArray());
        Assert.True(Plan(project).HasSamePixels(Plan(split)));
        Assert.Equal(VideoPreviewCanonicalizer.GetAudioDescriptor(project), VideoPreviewCanonicalizer.GetAudioDescriptor(split));
        Assert.Single(VideoPreviewCanonicalizer.Normalize(split).Clips);
    }

    // 원본의 불연속·배속·끝 자르기는 검증되지 않은 재사용을 허용하지 않습니다.
    [Fact]
    public void SourceDiscontinuitySpeedAndTrimInvalidate()
    {
        var project = CreateProject();
        foreach (var clip in new[] { project.Clips[0] with { SourceIn = TimeSpan.FromSeconds(1) },
            project.Clips[0] with { SourceOut = TimeSpan.FromSeconds(3) }, project.Clips[0] with { PlaybackSpeed = 2 } })
        {
            var changed = new VideoTimelineProject(project.ProjectId, project.SchemaVersion, project.Settings, [clip],
                TimeSpan.Zero, 80, project.Tracks, project.Placements);
            Assert.False(Plan(project).HasSamePixels(Plan(changed)));
        }
    }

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
