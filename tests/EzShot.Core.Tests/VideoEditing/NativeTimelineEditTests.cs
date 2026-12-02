using System.Reflection;
using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativeTimelineEditTests
{
    // 비연속·역순 선택의 배속·목표 길이와 실행 취소를 보존한 편집기에 대조합니다.
    [Theory]
    [InlineData(.5)] [InlineData(1)] [InlineData(1.37)] [InlineData(3)]
    public void SpeedCommandsMatchPreviousEditor(double overall)
    {
        var project = Create(overall); var original = new ReferenceTimelineEditor(project); var native = new VideoTimelineEditor(project);
        for (var round = 0; round < 24; round++)
        {
            var selected = project.Clips.Where((_, i) => (i + round) % 3 == 0).Reverse().Select(c => c.Id).ToArray();
            var value = new[] { .25, 1.13, 3.0, 1e-29, 1e29, double.NaN }[round % 6];
            bool Old() => (round % 3) switch { 0 => original.SetClipsPlaybackSpeed(selected, value), 1 => original.SetClipsDuration(selected, value), _ => original.SetClipPlaybackSpeed(selected[0], value) };
            bool New() => (round % 3) switch { 0 => native.SetClipsPlaybackSpeed(selected, value), 1 => native.SetClipsDuration(selected, value), _ => native.SetClipPlaybackSpeed(selected[0], value) };
            Compare(Old, New); Same(original.Project, native.Project);
            Assert.Equal(original.CanUndo, native.CanUndo); Assert.Equal(original.CanRedo, native.CanRedo);
            if (round % 4 == 0) { Compare(original.Undo, native.Undo); Same(original.Project, native.Project); Compare(original.Redo, native.Redo); Same(original.Project, native.Project); }
        }
    }

    // 접점·끝 삽입·큰 시각·소수 배속의 정렬과 한 프레임 경계를 직접 대조합니다.
    [Fact]
    public void PositionAndMinimumFrameMatchDecimalRules()
    {
        var position = typeof(ReferenceTimelineEditor).GetMethod("Position", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var hasFrame = typeof(ReferenceTimelineEditor).GetMethod("HasFrame", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var overall in new[] { .5, 1, 1.37, 3.0 })
        {
            var project = Create(overall); var editor = new ReferenceTimelineEditor(project);
            var settings = new NativeTimelineSettings(overall, 30000, 1001);
            var clips = project.Clips.Select(c => new NativeTimelineClip(c.Start.Ticks, c.SourceIn.Ticks, c.SourceOut.Ticks, c.PlaybackSpeed)).ToArray();
            var ticks = new[] { -1L, 0, 1, 166_833, 1_234_567, long.MaxValue, long.MaxValue - 1 }
                .Concat(project.Clips.SelectMany(c => new[] { ReferenceTimelineLayout.GetClipStart(project, c).Ticks, ReferenceTimelineLayout.GetClipEnd(project, c).Ticks }));
            foreach (var time in ticks) foreach (var quantize in new[] { true, false })
                Compare(() => ((TimeSpan)Invoke(position, editor, [TimeSpan.FromTicks(time), quantize])!).Ticks,
                    () => NativeTimelineEdit.Position(clips, settings, time, quantize));
            foreach (var speed in new[] { -1.0, 0, .0625, 1.13, 3.0 / 7, 1e-29, 1e29, double.NaN, double.PositiveInfinity })
            foreach (var time in new[] { -1L, 0, 1, 333_665, 333_666, 333_667, long.MaxValue })
                Compare(() => (bool)Invoke(hasFrame, null, [time, project.Settings, (double?)speed])!, () => NativeTimelineEdit.HasFrame(time, settings, speed));
        }
    }

    // 분할·이동·삽입이 공통 위치 계산을 바꿔도 기존 결과를 유지하는지 확인합니다.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SplitUsesSamePositionAndRounding(bool preserve)
    {
        var project = Create(1.37); var original = new ReferenceTimelineEditor(project); var native = new VideoTimelineEditor(project);
        var clip = project.Clips[0]; var time = ReferenceTimelineLayout.GetClipStart(project, clip) + TimeSpan.FromSeconds(.4567);
        Compare(() => original.Split(time, clip.Id, preserve), () => native.Split(time, clip.Id, preserve));
        Assert.Equal(original.Project.Clips.Select(c => c with { Id = Guid.Empty }), native.Project.Clips.Select(c => c with { Id = Guid.Empty }));
    }

    // 복수 컷과 트림의 실패·반올림·후속 이동을 독립 편집기에서 비교합니다.
    [Theory]
    [InlineData(.5)] [InlineData(1.13)] [InlineData(3)]
    public void MultipleCutsAndTrimsMatchPreviousEditor(double overall)
    {
        var project = Create(overall);
        foreach (var clip in project.Clips.Take(12))
        {
            var start = ReferenceTimelineLayout.GetClipStart(project, clip);
            foreach (var time in new[] { start, start + TimeSpan.FromTicks(1), start + TimeSpan.FromSeconds(.6789), ReferenceTimelineLayout.GetClipEnd(project, clip) })
            {
                var before = new ReferenceTimelineEditor(project); var after = new VideoTimelineEditor(project);
                var ids = project.Clips.Where(c => c.TrackId == clip.TrackId || c.SourceOut > clip.SourceOut).Select(c => c.Id).Reverse().ToArray();
                Compare(() => before.SplitSelection(ids, [], time), () => after.SplitSelection(ids, [], time));
                Assert.Equal(before.Project.Clips.Select(c => c with { Id = Guid.Empty }), after.Project.Clips.Select(c => c with { Id = Guid.Empty }));
                Compare(before.Undo, after.Undo); Same(before.Project, after.Project);
            }
            foreach (var input in new[] { (-1L, clip.SourceOut.Ticks), (0L, 1L), (100_123L, clip.SourceOut.Ticks - 10_000),
                (0L, clip.SourceOut.Ticks + 20_000_000), (clip.SourceOut.Ticks, clip.SourceOut.Ticks) })
            {
                var before = new ReferenceTimelineEditor(project); var after = new VideoTimelineEditor(project);
                Compare(() => before.Trim(clip.Id, TimeSpan.FromTicks(input.Item1), TimeSpan.FromTicks(input.Item2), clip.SourceOut),
                    () => after.Trim(clip.Id, TimeSpan.FromTicks(input.Item1), TimeSpan.FromTicks(input.Item2), clip.SourceOut));
                Same(before.Project, after.Project); Assert.Equal(before.CanUndo, after.CanUndo);
            }
        }
    }

    // 트랙별 시간과 원본 순서를 섞은 유효 프로젝트를 만듭니다.
    private static VideoTimelineProject Create(double overall)
    {
        var random = new Random(912); var asset = Guid.NewGuid(); var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, 100, 100);
        var tracks = Enumerable.Range(0, 3).Select(i => new VideoTimelineTrack(Guid.NewGuid(), $"트랙 {i}")).ToArray();
        var clips = new List<VideoTimelineClip>();
        foreach (var track in tracks)
        {
            long start = 0;
            for (var i = 0; i < 10; i++)
            {
                start += random.Next(1, 10_000_000);
                var clip = new VideoTimelineClip(Guid.NewGuid(), asset, TimeSpan.FromTicks(123), TimeSpan.FromTicks(random.Next(50_000_000, 150_000_000)),
                    TrackId: track.Id, PlacementId: placement.Id, Start: TimeSpan.FromTicks(start), PlaybackSpeed: new[] { .5, 1.13, 2, 3.0 / 7 }[i % 4]);
                clips.Add(clip); start += ReferenceTimelineLayout.GetClipBaseDuration(clip).Ticks;
            }
        }
        return new(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(FrameRateNumerator: 30000, FrameRateDenominator: 1001, PlaybackSpeed: overall),
            clips.OrderBy(_ => random.Next()).ToArray(), TimeSpan.Zero, 80, tracks, [placement]);
    }
    // 리플렉션 포장만 제거하고 원래 예외를 비교 도우미에 전달합니다.
    private static object? Invoke(MethodInfo method, object? target, object?[] values)
    {
        try { return method.Invoke(target, values); } catch (TargetInvocationException ex) { throw ex.InnerException!; }
    }
    // 결과와 예외·원인 종류를 비교합니다.
    private static void Compare<T>(Func<T> before, Func<T> after)
    {
        T? expected = default, actual = default;
        var oldError = Record.Exception(() => expected = before()); var newError = Record.Exception(() => actual = after());
        Assert.Equal(oldError?.GetType(), newError?.GetType()); Assert.Equal(oldError?.InnerException?.GetType(), newError?.InnerException?.GetType());
        if (oldError is null) Assert.Equal(expected, actual);
    }
    // 이력 식별자를 제외한 편집 값과 현재 표시 상태를 비교합니다.
    private static void Same(VideoTimelineProject a, VideoTimelineProject b)
    {
        Assert.Equal(a.Clips, b.Clips); Assert.Equal(a.Settings, b.Settings); Assert.Equal(a.Tracks, b.Tracks);
        Assert.Equal(a.Placements, b.Placements); Assert.Equal(a.Playhead, b.Playhead); Assert.Equal(a.LayerOrder, b.LayerOrder);
    }
}
