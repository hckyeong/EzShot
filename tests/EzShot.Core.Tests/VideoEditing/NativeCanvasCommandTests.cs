using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativeCanvasCommandTests
{
    // 소수 좌표·잘린 원본·공유/미참조 배치와 효과 스타일의 실수 비트까지 비교합니다.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void CanvasResizeMatchesReferenceExactly(bool effectsOnly)
    {
        for (var seed = 0; seed < 12; seed++)
        {
            var project = Create(1.37, seed, effectsOnly); var before = new ReferenceTimelineEditor(project); using var after = new VideoTimelineEditor(project);
            foreach (var size in new[] { (3840, 2160), (600, 1200), (2880, 1566) })
            {
                Compare(() => before.ResizeCanvas(size.Item1, size.Item2), () => after.ResizeCanvas(size.Item1, size.Item2));
                Same(before.Project, after.Project);
                Assert.Equal(before.Project.Placements.SelectMany(Coordinates).Select(BitConverter.DoubleToInt64Bits),
                    after.Project.Placements.SelectMany(Coordinates).Select(BitConverter.DoubleToInt64Bits));
                Assert.Equal(before.Project.Effects.SelectMany(EffectValues).Select(BitConverter.DoubleToInt64Bits),
                    after.Project.Effects.SelectMany(EffectValues).Select(BitConverter.DoubleToInt64Bits));
                Assert.Equal((size.Item1, size.Item2), (after.Project.CanvasBounds.Width, after.Project.CanvasBounds.Height));
            }
            while (before.CanUndo) { Compare(before.Undo, after.Undo); Same(before.Project, after.Project); }
            while (before.CanRedo) { Compare(before.Redo, after.Redo); Same(before.Project, after.Project); }
        }
    }

    // 좌표의 원래 실수 값을 변경 없이 비교 목록으로 전달합니다.
    private static double[] Coordinates(VideoPlacement p) => [p.X, p.Y, p.Width, p.Height];
    // 스타일 크기와 효과 영역의 원래 실수 값을 비교 목록으로 전달합니다.
    private static double[] EffectValues(VideoEffect e) => [e.X, e.Y, e.Width, e.Height, e.Style.FontSize, e.Style.StrokeWidth, e.Style.Strength];

    // 잘못된 크기와 변환 중 스타일 범위 초과는 기존 상태를 보존합니다.
    [Fact]
    public void CanvasFailuresAndNoOpsPreserveHistory()
    {
        foreach (var project in new[] { VideoTimelineProject.Create(), Create(1, 1, false) })
        {
            var before = new ReferenceTimelineEditor(project); using var after = new VideoTimelineEditor(project);
            foreach (var size in new[] { (0, 1080), (1921, 1080), (1920, 1081), (8194, 2), (project.Settings.Width, project.Settings.Height) })
            {
                Compare(() => before.ResizeCanvas(size.Item1, size.Item2), () => after.ResizeCanvas(size.Item1, size.Item2)); Same(before.Project, after.Project);
            }
        }
        var original = Create(1, 0, true);
        var huge = original.Effects[0] with { Style = original.Effects[0].Style with { FontSize = double.MaxValue } };
        var invalidResult = new VideoTimelineProject(original.ProjectId, 7, original.Settings, [], TimeSpan.Zero, 80, effects: [huge], effectTracks: original.EffectTracks,
            retainedCanvasBounds: original.RetainedCanvasBounds);
        var expected = new ReferenceTimelineEditor(invalidResult); using var actual = new VideoTimelineEditor(invalidResult);
        Assert.NotNull(Compare(() => expected.ResizeCanvas(7680, 4320), () => actual.ResizeCanvas(7680, 4320)));
        Assert.Same(invalidResult, actual.Project); Assert.False(actual.CanUndo);
    }

    // 단일 목표 길이의 허용 오차·최소 프레임·배속 역산 결과와 오류를 비교합니다.
    [Theory]
    [InlineData(.125)] [InlineData(1.37)] [InlineData(9.5)]
    public void SingleDurationMatchesReference(double speed)
    {
        var project = Create(speed, 2, false); var clip = project.Clips[0]; var duration = ReferenceTimelineLayout.GetClipDuration(project, clip).TotalSeconds;
        foreach (var seconds in new[] { duration, duration + 0.00000005, duration - 0.00000005, duration + 0.0000002, .5, 3, 0, -1, double.NaN, double.PositiveInfinity, double.Epsilon, TimeSpan.MaxValue.TotalSeconds })
        {
            var before = new ReferenceTimelineEditor(project); using var after = new VideoTimelineEditor(project);
            Compare(() => before.SetClipDuration(clip.Id, seconds), () => after.SetClipDuration(clip.Id, seconds)); Same(before.Project, after.Project);
            Compare(before.Undo, after.Undo); Same(before.Project, after.Project);
            Compare(before.Redo, after.Redo); Same(before.Project, after.Project);
        }
    }

    // 출력 프레임 격자·정확한 시각·시간 한계에서 효과 이동·트림·새 행 이동을 비교합니다.
    [Theory]
    [InlineData(10, 1)] [InlineData(24000, 1001)]
    public void EffectTimeCommandsMatchReference(int numerator, int denominator)
    {
        var initial = Create(1.37, 3, false);
        var project = new VideoTimelineProject(initial.ProjectId, 7, initial.Settings with { FrameRateNumerator = numerator, FrameRateDenominator = denominator },
            initial.Clips, TimeSpan.Zero, 80, initial.Tracks, initial.Placements, effects: initial.Effects, effectTracks: initial.EffectTracks);
        var id = project.Effects[0].Id;
        foreach (var preserve in new[] { false, true })
            foreach (var ticks in new[] { -1L, 0, 1, 333_333, 2_512_345, long.MaxValue })
            {
                var before = new ReferenceTimelineEditor(project); using var after = new VideoTimelineEditor(project);
                Compare(() => before.MoveEffect(id, TimeSpan.FromTicks(ticks), preserveTime: preserve),
                    () => after.MoveEffect(id, TimeSpan.FromTicks(ticks), preserveTime: preserve)); Same(before.Project, after.Project);
                Compare(before.Undo, after.Undo); Same(before.Project, after.Project);
                Compare(() => before.TrimEffect(id, TimeSpan.FromTicks(ticks), TimeSpan.FromSeconds(3), preserve),
                    () => after.TrimEffect(id, TimeSpan.FromTicks(ticks), TimeSpan.FromSeconds(3), preserve)); Same(before.Project, after.Project);
                Compare(before.Undo, after.Undo);
                Compare(() => before.MoveEffectToNewLayer(id, TimeSpan.FromTicks(ticks), 0, preserve),
                    () => after.MoveEffectToNewLayer(id, TimeSpan.FromTicks(ticks), 0, preserve)); Same(before.Project, after.Project);
            }
    }

    // 공개 빈 구간 API의 배속·오버플로·동률·음수 요청을 보존한 구현과 비교합니다.
    [Fact]
    public void InsertionAndPreviewMatchReferenceAcrossBoundaries()
    {
        var initial = Create(1, 4, false); var track = initial.Tracks[0].Id;
        foreach (var speed in new[] { .5, 1.37, 3, 0, -1, double.Epsilon, 1e-28, 1e28, double.MaxValue, double.NaN })
        {
            var project = new VideoTimelineProject(initial.ProjectId, 7, initial.Settings with { PlaybackSpeed = speed }, initial.Clips,
                TimeSpan.Zero, 80, initial.Tracks, initial.Placements);
            foreach (var requested in new[] { -1L, 0, 10_000_000, 35_000_000, 80_000_001, long.MaxValue })
                foreach (var duration in new[] { 0L, 1, 10_000_000, 40_000_000, long.MaxValue })
                {
                    Compare(() => ReferenceTimelineInsertion.FindStart(project, track, TimeSpan.FromTicks(duration), TimeSpan.FromTicks(requested)),
                        () => VideoTimelineInsertion.FindStart(project, track, TimeSpan.FromTicks(duration), TimeSpan.FromTicks(requested)));
                    Compare(() => ReferenceTimelineInsertion.GetPreviewTime(project, track, TimeSpan.FromTicks(duration), TimeSpan.FromTicks(requested)),
                        () => VideoTimelineInsertion.GetPreviewTime(project, track, TimeSpan.FromTicks(duration), TimeSpan.FromTicks(requested)));
                }
        }
        var missing = Guid.NewGuid();
        Compare(() => ReferenceTimelineInsertion.FindStart(initial, missing, TimeSpan.Zero, TimeSpan.Zero),
            () => VideoTimelineInsertion.FindStart(initial, missing, TimeSpan.Zero, TimeSpan.Zero));
    }

    // 소수 원점과 미참조 배치·공유 컷 조각·효과를 가진 독립 입력을 만듭니다.
    private static VideoTimelineProject Create(double speed, int seed, bool effectsOnly)
    {
        var random = new Random(seed); var tracks = new[] { new VideoTimelineTrack(Guid.NewGuid(), "영상") };
        var placements = Enumerable.Range(0, 3).Select(i => new VideoPlacement(Guid.NewGuid(), random.NextDouble() * 200 - 50, random.NextDouble() * 300 - 100,
            random.NextDouble() * 700 + 20, random.NextDouble() * 500 + 20, Crop: new(.1, .2, .9, .8))).ToArray();
        var clips = Enumerable.Range(0, 3).Select(i => new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.FromTicks(123), TimeSpan.FromTicks(20_000_123),
            TrackId: tracks[0].Id, PlacementId: placements[i % 2].Id, Start: TimeSpan.FromSeconds(2 + i * 5), PlaybackSpeed: new[] { .7, 1.3, 2.1 }[i])).ToArray();
        var effectTrack = new VideoEffectTrack(Guid.NewGuid(), "효과");
        var effect = new VideoEffect(Guid.NewGuid(), effectTrack.Id, VideoEffectKind.Text, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3),
            -12.345, 17.867, 86.476, 49.543, new(FontSize: 32.1, StrokeWidth: 4.3, Strength: 17.87, Text: "한글"));
        return new(Guid.NewGuid(), 7, new(PlaybackSpeed: speed), effectsOnly ? [] : clips, TimeSpan.Zero, 80,
            effectsOnly ? [] : tracks, effectsOnly ? [] : placements, effects: [effect], effectTracks: [effectTrack], retainedCanvasBounds: effectsOnly ? new(-10.25, 20.5, 1000, 800) : null);
    }

    // 성공 값과 예외 종류·문구·내부 원인을 비교합니다.
    private static Exception? Compare<T>(Func<T> before, Func<T> after)
    {
        T? expected = default, actual = default;
        var oldError = Record.Exception(() => expected = before()); var newError = Record.Exception(() => actual = after());
        Assert.Equal(oldError?.GetType(), newError?.GetType()); Assert.Equal(oldError?.Message, newError?.Message);
        Assert.Equal(oldError?.InnerException?.GetType(), newError?.InnerException?.GetType());
        if (oldError is null) Assert.Equal(expected, actual); return newError;
    }
    // 원본·배치·효과·레이어·보기와 보존 캔버스가 같은지 확인합니다.
    private static void Same(VideoTimelineProject a, VideoTimelineProject b)
    {
        Assert.Equal(a.Clips, b.Clips); Assert.Equal(a.Tracks, b.Tracks); Assert.Equal(a.Placements, b.Placements);
        Assert.Equal(a.Effects, b.Effects); Assert.Equal(a.EffectTracks, b.EffectTracks); Assert.Equal(a.LayerOrder, b.LayerOrder);
        Assert.Equal(a.Settings, b.Settings); Assert.Equal(a.RetainedCanvasBounds, b.RetainedCanvasBounds); Assert.Equal(a.CompositionView, b.CompositionView); Assert.Equal(a.Playhead, b.Playhead);
    }
}
