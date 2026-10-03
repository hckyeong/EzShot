using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoTimelineBulkTests
{
    // 서로 다른 배속의 백 개 조각을 역순 선택해도 원래 시간 순서와 공백 및 단일 이력을 유지한다.
    [Fact]
    public void HundredReverseSelectedClipsPreserveGapsAndSingleHistory()
    {
        var track = new VideoTimelineTrack(Guid.NewGuid(), "백 개 조각");
        var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, 100, 100);
        var asset = Guid.NewGuid();
        var clips = new List<VideoTimelineClip>();
        var gaps = new List<TimeSpan>();
        var start = TimeSpan.Zero;
        for (var index = 0; index < 100; index++)
        {
            var gap = TimeSpan.FromMilliseconds(100 + index % 7 * 25);
            gaps.Add(gap);
            start += gap;
            var clip = new VideoTimelineClip(Guid.NewGuid(), asset, TimeSpan.Zero, TimeSpan.FromSeconds(12),
                TrackId: track.Id, PlacementId: placement.Id, Start: start, PlaybackSpeed: new[] { .5, 1, 2, 3 }[index % 4]);
            clips.Add(clip);
            start += VideoTimelineLayout.GetClipBaseDuration(clip);
        }
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(), clips,
            TimeSpan.Zero, 80, [track], [placement]);
        var forward = new VideoTimelineEditor(project);
        var reverse = new VideoTimelineEditor(project);
        Assert.True(forward.SetClipsPlaybackSpeed(clips.Select(c => c.Id), 4));
        Assert.True(reverse.SetClipsPlaybackSpeed(clips.AsEnumerable().Reverse().Select(c => c.Id), 4));
        Assert.Equal(forward.Project.Clips, reverse.Project.Clips);
        var previousEnd = TimeSpan.Zero;
        for (var index = 0; index < clips.Count; index++)
        {
            var changed = reverse.Project.Clips[index];
            Assert.Equal(gaps[index], changed.Start - previousEnd);
            Assert.Equal(4d, changed.PlaybackSpeed);
            Assert.Equal(TimeSpan.FromSeconds(3), VideoTimelineLayout.GetClipBaseDuration(changed));
            Assert.Equal(clips[index].SourceIn, changed.SourceIn);
            Assert.Equal(clips[index].SourceOut, changed.SourceOut);
            previousEnd = changed.Start + VideoTimelineLayout.GetClipBaseDuration(changed);
        }
        var changedClips = reverse.Project.Clips;
        Assert.True(reverse.Undo());
        Assert.Equal(project.Clips, reverse.Project.Clips);
        Assert.False(reverse.CanUndo);
        Assert.True(reverse.Redo());
        Assert.Equal(changedClips, reverse.Project.Clips);
        Assert.False(reverse.CanRedo);
    }

    // 동일 트랙의 비연속 선택은 원래 순서대로 길이 차이를 누적하고 한 번에 취소한다.
    [Fact]
    public void SpeedSelectionPreservesUnselectedDurationAndSingleUndo()
    {
        var editor = Create();
        var before = editor.Project;
        Assert.True(editor.SetClipsPlaybackSpeed([before.Clips[0].Id, before.Clips[2].Id], 2));
        Assert.Equal(new[] { 0d, 2d, 6d }, editor.Project.Clips.Select(c => c.Start.TotalSeconds));
        Assert.Equal(new[] { 2d, 4d, 2d }, editor.Project.Clips.Select(c => VideoTimelineLayout.GetClipDuration(editor.Project, c).TotalSeconds));
        Assert.True(editor.Undo());
        Assert.Equal(before.Clips, editor.Project.Clips);
        Assert.False(editor.CanUndo);
        Assert.True(editor.Redo());
        Assert.Equal(TimeSpan.FromSeconds(8), editor.Duration);
    }

    // 기존 공백과 다른 트랙을 보존하면서 전체 배속을 반영한 개별 목표 길이를 적용한다.
    [Fact]
    public void DurationSelectionIncludesOverallSpeedAndPreservesGaps()
    {
        var initial = Create(2).Project;
        var clips = initial.Clips.Select((c, i) => c with { Start = TimeSpan.FromSeconds(i * 6) }).ToArray();
        var editor = new VideoTimelineEditor(new(initial.ProjectId, initial.SchemaVersion, initial.Settings, clips,
            TimeSpan.Zero, 80, initial.Tracks, initial.Placements));
        editor.SetClipsDuration([clips[0].Id, clips[2].Id], 1);
        Assert.Equal(new[] { 0d, 4d, 10d }, editor.Project.Clips.Select(c => c.Start.TotalSeconds));
        Assert.Equal(new[] { 1d, 2d, 1d }, editor.Project.Clips.Select(c => VideoTimelineLayout.GetClipDuration(editor.Project, c).TotalSeconds));
    }

    // 유효하지 않은 배속과 최소 프레임 미만 결과는 프로젝트와 이력을 변경하지 않는다.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(100000)]
    public void InvalidSpeedIsAtomic(double speed)
    {
        var editor = Create();
        var before = editor.Project;
        Assert.ThrowsAny<ArgumentException>(() => editor.SetClipsPlaybackSpeed(before.Clips.Select(c => c.Id), speed));
        Assert.Same(before, editor.Project);
        Assert.False(editor.CanUndo);
    }

    // 비선택 조각과의 충돌 및 음수 이동은 선택 전체를 거부한다.
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void InvalidMoveIsAtomic(double seconds)
    {
        var editor = Create();
        var before = editor.Project;
        Assert.Throws<ArgumentException>(() => editor.MoveSelection([before.Clips[0].Id, before.Clips[2].Id], [], TimeSpan.FromSeconds(seconds)));
        Assert.Same(before, editor.Project);
        Assert.False(editor.CanUndo);
    }

    // 영상과 효과를 함께 수평 이동하고 전체 배속별 시간축을 일치시킨다.
    [Fact]
    public void MixedSelectionMovesAndSplitsOnce()
    {
        var editor = Create(2, withEffect: true);
        var before = editor.Project;
        var clip = before.Clips[0];
        var effect = before.Effects[0];
        Assert.Throws<ArgumentException>(() => editor.MoveSelection([clip.Id], [effect.Id], TimeSpan.Zero, 1));
        editor.MoveSelection(before.Clips.Select(c => c.Id), [effect.Id], TimeSpan.FromSeconds(1));
        Assert.Equal(TimeSpan.FromSeconds(2), editor.Project.Clips[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(1), editor.Project.Effects[0].Start);
        Assert.True(editor.Undo());
        Assert.False(editor.CanUndo);
        Assert.True(editor.SplitSelection([clip.Id], [effect.Id], TimeSpan.FromSeconds(1)));
        Assert.Equal(4, editor.Project.Clips.Count);
        Assert.Equal(2, editor.Project.Effects.Count);
        Assert.Equal(clip.PlacementId, editor.Project.Clips[1].PlacementId);
        Assert.NotEqual(clip.Id, editor.Project.Clips[1].Id);
        Assert.True(editor.Undo());
        Assert.False(editor.CanUndo);
        Assert.Equal(before.Clips, editor.Project.Clips);
    }

    // 트랙 사이로 이동한 공유 배치 조각은 독립 배치로 분리된다.
    [Fact]
    public void VerticalMoveDetachesSharedPlacement()
    {
        var initial = Create().Project;
        var other = new VideoTimelineTrack(Guid.NewGuid(), "다른 영상");
        var editor = new VideoTimelineEditor(new(initial.ProjectId, initial.SchemaVersion, initial.Settings, initial.Clips,
            TimeSpan.Zero, 80, initial.Tracks.Append(other).ToArray(), initial.Placements));
        var moved = initial.Clips[0];
        editor.MoveSelection([moved.Id], [], TimeSpan.Zero, 1);
        Assert.Equal(other.Id, editor.Project.Clips[0].TrackId);
        Assert.NotEqual(moved.PlacementId, editor.Project.Clips[0].PlacementId);
        Assert.Equal(moved.PlacementId, editor.Project.Clips[1].PlacementId);
        editor.Undo();
        Assert.False(editor.CanUndo);
    }

    // 독립 트랙의 배속 이동량을 서로 섞지 않고 각 트랙의 공백을 보존한다.
    [Fact]
    public void SpeedSelectionAccumulatesSeparatelyPerTrack()
    {
        var initial = Create().Project;
        var other = new VideoTimelineTrack(Guid.NewGuid(), "다른 영상");
        var extra = initial.Clips[0] with { Id = Guid.NewGuid(), TrackId = other.Id, Start = TimeSpan.FromSeconds(7) };
        var editor = new VideoTimelineEditor(new(initial.ProjectId, initial.SchemaVersion, initial.Settings,
            initial.Clips.Append(extra).ToArray(), TimeSpan.Zero, 80, initial.Tracks.Append(other).ToArray(), initial.Placements));
        editor.SetClipsPlaybackSpeed([initial.Clips[0].Id, extra.Id], 2);
        Assert.Equal(new[] { 0d, 2d, 6d, 7d }, editor.Project.Clips.Select(c => c.Start.TotalSeconds));
    }

    // 표현 한계를 벗어나는 길이 및 이동과 사라진 식별자는 변경 없이 거부한다.
    [Fact]
    public void OverflowAndMissingIdsAreAtomic()
    {
        var editor = Create();
        var before = editor.Project;
        var ids = before.Clips.Select(c => c.Id).ToArray();
        Assert.ThrowsAny<ArgumentException>(() => editor.SetClipsPlaybackSpeed(ids, double.Epsilon));
        Assert.ThrowsAny<ArgumentException>(() => editor.SetClipsDuration(ids, double.MaxValue));
        Assert.ThrowsAny<ArgumentException>(() => editor.SetClipsDuration(ids, double.Epsilon));
        Assert.ThrowsAny<ArgumentException>(() => editor.MoveSelection(ids, [], TimeSpan.MaxValue));
        Assert.ThrowsAny<ArgumentException>(() => editor.SplitSelection([Guid.NewGuid()], [], TimeSpan.FromSeconds(1)));
        Assert.Same(before, editor.Project);
        Assert.False(editor.CanUndo);
    }

    // 경계 분할과 빈 선택 및 같은 배속은 실행 취소 이력을 추가하지 않는다.
    [Fact]
    public void NoOpsPreserveHistory()
    {
        var editor = Create();
        var ids = editor.Project.Clips.Select(c => c.Id).ToArray();
        Assert.False(editor.SplitSelection(ids, [], TimeSpan.FromSeconds(4)));
        Assert.False(editor.SetClipsPlaybackSpeed(ids, 1));
        Assert.False(editor.MoveSelection([], [], TimeSpan.FromSeconds(1), 1));
        Assert.False(editor.MoveSelection(ids, [], TimeSpan.Zero));
        Assert.False(editor.CanUndo);
    }

    // 선택 시험용 연속 조각과 선택적인 효과를 이력 없는 프로젝트로 만든다.
    private static VideoTimelineEditor Create(double speed = 1, bool withEffect = false)
    {
        var track = new VideoTimelineTrack(Guid.NewGuid(), "영상");
        var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, 100, 100);
        var asset = Guid.NewGuid();
        var clips = Enumerable.Range(0, 3).Select(i => new VideoTimelineClip(Guid.NewGuid(), asset,
            TimeSpan.FromSeconds(i * 4), TimeSpan.FromSeconds((i + 1) * 4), TrackId: track.Id,
            PlacementId: placement.Id, Start: TimeSpan.FromSeconds(i * 4))).ToArray();
        var effectTrack = new VideoEffectTrack(Guid.NewGuid(), "효과");
        var effect = new VideoEffect(Guid.NewGuid(), effectTrack.Id, VideoEffectKind.Rectangle,
            TimeSpan.Zero, TimeSpan.FromSeconds(4), 0, 0, 50, 50, new());
        return new(new(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(PlaybackSpeed: speed), clips,
            TimeSpan.Zero, 80, [track], [placement], effects: withEffect ? [effect] : [], effectTracks: withEffect ? [effectTrack] : []));
    }
}
