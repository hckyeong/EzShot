using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPreviewFrameRateTests
{
    // 출력 설정과 편집 시간을 유지하면서 미리보기 계획의 프레임 수만 줄입니다.
    [Fact]
    public void PreviewRateChangesSamplingWithoutChangingOutput()
    {
        var project = VideoTimelineTestProject.Sequential(new(64, 64, 60, 1, 1.25),
            [new(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(5), PlaybackSpeed: 2)]);
        var preview = VideoPreviewFrameRate.CreateProject(project, 15);
        Assert.Equal(60, project.Settings.FrameRateNumerator);
        Assert.Equal(15, preview.Settings.FrameRateNumerator);
        Assert.Equal(project.Clips, preview.Clips);
        Assert.Equal(project.Placements, preview.Placements);
        Assert.Equal(project.Tracks, preview.Tracks);
        Assert.Equal(project.CompositionView, preview.CompositionView);
        Assert.Equal(VideoTimelineLayout.GetDuration(project), VideoTimelineLayout.GetDuration(preview));
        Assert.Equal(VideoTimelineLayout.GetSourceTime(project, project.Clips[0], TimeSpan.FromSeconds(.5)),
            VideoTimelineLayout.GetSourceTime(preview, preview.Clips[0], TimeSpan.FromSeconds(.5)));
        var versions = new Dictionary<Guid, string> { [project.Clips[0].AssetId] = "원본" };
        var originalPlan = new VideoPreviewRenderPlan(project, 64, 64, 1, versions);
        var previewPlan = new VideoPreviewRenderPlan(preview, 64, 64, 1, versions);
        Assert.Equal(originalPlan.TotalFrames / 4, previewPlan.TotalFrames);
        Assert.False(previewPlan.IsValid(originalPlan.GetKey(0)));
        Assert.Equal(15, previewPlan.FrameIndex(TimeSpan.FromSeconds(1)));
    }

    // 원본 모드와 높은 상한은 분수 프레임률을 정수로 바꾸거나 불필요한 프레임을 만들지 않습니다.
    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    [InlineData(120)]
    public void NativeFractionalRateIsPreserved(int limit)
    {
        var project = VideoTimelineProject.Create(new(FrameRateNumerator: 60_000, FrameRateDenominator: 1001));
        Assert.Same(project, VideoPreviewFrameRate.CreateProject(project, limit));
        var slower = VideoPreviewFrameRate.CreateProject(project, 30);
        Assert.Equal(30, slower.Settings.FrameRateNumerator);
        Assert.Equal(1, slower.Settings.FrameRateDenominator);
    }

    // 직접 입력의 경계는 허용하고 지원하지 않는 저장 값은 원본 모드로 정규화합니다.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(37)]
    [InlineData(120)]
    public void SupportedLimitsRemainStable(int limit) => Assert.Equal(limit, VideoPreviewFrameRate.Normalize(limit));

    // 잘못된 실행 요청은 명확히 거절하고 저장 설정은 안전한 원본 모드로 복구합니다.
    [Theory]
    [InlineData(-1)]
    [InlineData(121)]
    public void InvalidLimitsAreRejected(int limit)
    {
        Assert.Equal(0, VideoPreviewFrameRate.Normalize(limit));
        Assert.Throws<ArgumentOutOfRangeException>(() => VideoPreviewFrameRate.CreateProject(VideoTimelineProject.Create(), limit));
    }
}
