using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativeTimelineNormalizerTests
{
    // 순서를 섞은 연속 컷은 합치되 겹친 트랙의 원래 순서는 유지합니다.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void CutsOverlapAndTrackOrderMatchPreviousNormalizer(bool audio)
    {
        var first = new VideoTimelineTrack(Guid.NewGuid(), "첫 트랙");
        var second = new VideoTimelineTrack(Guid.NewGuid(), "겹친 트랙");
        var p = new VideoPlacement(Guid.NewGuid(), -10.5, 20.25, 400, 200);
        var asset = Guid.NewGuid();
        var a = new VideoTimelineClip(Guid.NewGuid(), asset, TimeSpan.Zero, TimeSpan.FromSeconds(1), TrackId: first.Id, PlacementId: p.Id);
        var b = a with { Id = Guid.NewGuid(), SourceIn = TimeSpan.FromSeconds(1), SourceOut = TimeSpan.FromSeconds(2), Start = TimeSpan.FromSeconds(1) };
        var c = a with { Id = Guid.NewGuid(), SourceIn = TimeSpan.FromSeconds(2), SourceOut = TimeSpan.FromSeconds(3), Start = TimeSpan.FromSeconds(2) };
        var late = a with { Id = Guid.NewGuid(), TrackId = second.Id, Start = TimeSpan.FromSeconds(.5) };
        var early = a with { Id = Guid.NewGuid(), TrackId = second.Id };
        var project = Project([c, late, a, early, b], [first, second], [p], 1.37);
        Compare(project, audio);
        var result = VideoPreviewCanonicalizer.Normalize(project, audio);
        Assert.Equal(new[] { a.Id, late.Id, early.Id }, result.Clips.Select(clip => clip.Id));
        Assert.Equal(TimeSpan.FromSeconds(3), result.Clips[0].SourceOut);
        Compare(Project(project.Clips, [second, first, first], [p], .5), audio);
    }

    // 편집 전용 속성은 무시하고 실제 픽셀 차이는 영상 정규화에서만 보존합니다.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void PlacementAndFractionalPhaseRulesArePreserved(bool audio)
    {
        var track = new VideoTimelineTrack(Guid.NewGuid(), "트랙");
        var p = new VideoPlacement(Guid.NewGuid(), 10, 20, 400, 200);
        var a = new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(1), TrackId: track.Id, PlacementId: p.Id);
        var b = a with { Id = Guid.NewGuid(), SourceIn = TimeSpan.FromSeconds(1), SourceOut = TimeSpan.FromSeconds(2), Start = TimeSpan.FromSeconds(1) };
        foreach (var other in new[] { p with { Id = Guid.NewGuid(), PreserveAspect = false }, p with { Id = Guid.NewGuid(), Stretch = false },
            p with { Id = Guid.NewGuid(), Crop = new() }, p with { Id = Guid.NewGuid(), X = 11 } })
            Compare(Project([a, b with { PlacementId = other.Id }], [track], [p, other], 1.13), audio);
        var shortClip = a with { SourceOut = TimeSpan.FromTicks(5), PlaybackSpeed = 3 };
        var next = b with { SourceIn = TimeSpan.FromTicks(5), SourceOut = TimeSpan.FromTicks(10), Start = TimeSpan.FromTicks(2), PlaybackSpeed = 3 };
        var fractional = Project([shortClip, next], [track], [p], 1);
        Compare(fractional, audio);
        Assert.Equal(2, VideoPreviewCanonicalizer.Normalize(fractional, audio).Clips.Count);
    }

    // 누락·중복 배치는 실제 병합 비교가 필요한 시점에만 기존 예외를 유지합니다.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void InvalidPlacementAndTimeErrorsMatchPreviousBehavior(bool audio)
    {
        var track = new VideoTimelineTrack(Guid.NewGuid(), "트랙");
        var p = new VideoPlacement(Guid.NewGuid(), 0, 0, 100, 100);
        var a = new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(1), TrackId: track.Id, PlacementId: p.Id);
        var b = a with { Id = Guid.NewGuid(), SourceIn = TimeSpan.FromSeconds(1), SourceOut = TimeSpan.FromSeconds(2), Start = TimeSpan.FromSeconds(1) };
        Compare(Project([a, b], [track], [], 1), audio);
        Compare(Project([a, b], [track], [p, p], 1), audio);
        Compare(Project([a, b], [track], [null!, p], 1), audio);
        Compare(Project([a with { SourceIn = TimeSpan.MinValue, SourceOut = TimeSpan.MaxValue }, b], [track], [p], 1), audio);
        Compare(Project([a with { Start = TimeSpan.MaxValue }, b with { Start = TimeSpan.MaxValue }], [track], [p], 1), audio);
        Compare(Project([], [track], [null!], 0), audio);
    }

    // 출력 클립뿐 아니라 재사용 판정용 오디오 문자열도 기존과 같은지 확인합니다.
    private static void Compare(VideoTimelineProject project, bool audio)
    {
        VideoTimelineProject? expected = null, actual = null;
        var before = Record.Exception(() => expected = ReferencePreviewCanonicalizer.Normalize(project, audio));
        var after = Record.Exception(() => actual = VideoPreviewCanonicalizer.Normalize(project, audio));
        Assert.Equal(before?.GetType(), after?.GetType());
        Assert.Equal(before?.InnerException?.GetType(), after?.InnerException?.GetType());
        if (before is not null) return;
        Assert.Equal(expected!.Clips, actual!.Clips);
        Assert.Equal(expected.Settings, actual.Settings);
        if (project.Settings.PlaybackSpeed > 0 && project.Placements.All(p => p is not null))
            Assert.Equal(ReferencePreviewCanonicalizer.GetAudioDescriptor(project), VideoPreviewCanonicalizer.GetAudioDescriptor(project));
    }

    // 생성 시 검증을 수행하지 않는 기존 스냅샷 형식으로 계산 자체를 비교합니다.
    private static VideoTimelineProject Project(IReadOnlyList<VideoTimelineClip> clips, IReadOnlyList<VideoTimelineTrack> tracks,
        IReadOnlyList<VideoPlacement> placements, double speed) => new(Guid.NewGuid(), 1, new(400, 200, PlaybackSpeed: speed),
            clips, TimeSpan.Zero, 80, tracks, placements);
}
