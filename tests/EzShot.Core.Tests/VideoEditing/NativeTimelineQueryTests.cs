using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativeTimelineQueryTests
{
    // 여러 레이어·중복 순서·숨김·프레임 경계에서 기존 활성 목록과 원본 객체를 비교합니다.
    [Theory]
    [InlineData(30, 1, 1)] [InlineData(30000, 1001, 1.37)] [InlineData(24, 1, .5)]
    public void ActiveItemsPreserveLayerOrderAndFrameBoundaries(int n, int d, double speed)
    {
        var random = new Random(421);
        for (var round = 0; round < 25; round++)
        {
            var tracks = Enumerable.Range(0, 4).Select(i => new VideoTimelineTrack(Guid.NewGuid(), $"영상 {i}")).ToArray();
            var effects = Enumerable.Range(0, 4).Select(i => new VideoEffectTrack(Guid.NewGuid(), $"효과 {i}", i != 2)).ToArray();
            var clips = Enumerable.Range(0, 50).Select(i => new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero,
                TimeSpan.FromTicks(random.Next(1, 200_000_000)), TrackId: tracks[i % 4].Id,
                Start: TimeSpan.FromTicks(random.Next(0, 400_000_000)), PlaybackSpeed: new[] { .5, 1, 1.37, 3 }[i % 4])).ToArray();
            var shapes = Enumerable.Range(0, 30).Select(i => new VideoEffect(Guid.NewGuid(), effects[i % 4].Id,
                VideoEffectKind.Text, TimeSpan.FromTicks(random.Next(0, 100_000_000)), TimeSpan.FromTicks(random.Next(100_000_001, 500_000_000)),
                0, 0, 10, 10, new(), i % 3 != 0)).ToArray();
            var layers = tracks.Select(t => t.Id).Concat(effects.Select(t => t.Id)).Reverse().Concat([tracks[1].Id, effects[0].Id, Guid.NewGuid()]).ToArray();
            var project = new VideoTimelineProject(Guid.NewGuid(), 1, new(FrameRateNumerator: n, FrameRateDenominator: d, PlaybackSpeed: speed),
                clips, TimeSpan.Zero, 80, tracks, effects: shapes, effectTracks: effects, layerOrder: layers);
            var times = shapes.Take(3).SelectMany(e => new[] { e.Start.Ticks - 1, e.Start.Ticks, e.Start.Ticks + 1, e.End.Ticks - 1, e.End.Ticks })
                .Concat(clips.Take(3).SelectMany(c => new[] { ReferenceTimelineLayout.GetClipStart(project, c).Ticks, ReferenceTimelineLayout.GetClipEnd(project, c).Ticks }));
            foreach (var ticks in times) Compare(project, TimeSpan.FromTicks(ticks));
        }
    }

    // 비정상 항목도 실제 열거되는 지점의 예외 종류와 단락 평가를 유지합니다.
    [Fact]
    public void LazyErrorsAndDuplicateTracksRemainCompatible()
    {
        var track = Guid.NewGuid(); var other = Guid.NewGuid();
        var clip = new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(1), TrackId: track);
        var effect = new VideoEffect(Guid.NewGuid(), track, VideoEffectKind.Blur, TimeSpan.Zero, TimeSpan.FromSeconds(1), 0, 0, 10, 10, new());
        foreach (var layers in new Guid[][] { [], [track], [other], [track, track] })
        foreach (var clips in new VideoTimelineClip[][] { [clip, null!], [clip with { PlaybackSpeed = 0 }, null!], [null!, clip], [clip] })
        foreach (var tracks in new VideoEffectTrack[][] { [new(track, "비표시", false), new(track, "표시")], [new(track, "표시"), null!], [null!, new(track, "표시")], [] })
        {
            var project = new VideoTimelineProject(Guid.NewGuid(), 1, new(), clips, TimeSpan.Zero, 80,
                effects: [effect, null!], effectTracks: tracks, layerOrder: layers);
            Compare(project, TimeSpan.Zero);
        }
        Compare(new(Guid.NewGuid(), 1, new(FrameRateNumerator: 0), [], TimeSpan.Zero, 80), TimeSpan.Zero);
    }

    // 값·예외와 원본 참조를 비교하여 UI 선택 연결이 달라지지 않게 합니다.
    private static void Compare(VideoTimelineProject project, TimeSpan time)
    {
        Equal(() => ReferenceTimelineLayout.GetActiveClips(project, time), () => VideoTimelineLayout.GetActiveClips(project, time));
        Equal(() => ReferenceTimelineLayout.GetActiveEffects(project, time), () => VideoTimelineLayout.GetActiveEffects(project, time));
    }
    // 동일 객체 목록과 오류 내부 원인까지 확인합니다.
    private static void Equal<T>(Func<IReadOnlyList<T>> before, Func<IReadOnlyList<T>> after) where T : class
    {
        IReadOnlyList<T>? expected = null, actual = null;
        var oldError = Record.Exception(() => expected = before()); var newError = Record.Exception(() => actual = after());
        Assert.Equal(oldError?.GetType(), newError?.GetType()); Assert.Equal(oldError?.InnerException?.GetType(), newError?.InnerException?.GetType());
        if (oldError is not null) return;
        Assert.Equal(expected!.Count, actual!.Count);
        for (var i = 0; i < expected.Count; i++) Assert.Same(expected[i], actual[i]);
    }
}
