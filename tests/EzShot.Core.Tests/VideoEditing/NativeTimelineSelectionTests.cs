using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativeTimelineSelectionTests
{
    // 서로 다른 전체 배속과 기존 클립 접점에 붙여넣어도 상대 시간·배속·공유 배치를 보존합니다.
    [Theory]
    [InlineData(.5, 2.3)] [InlineData(1.37, .75)] [InlineData(3, 1)]
    public void PasteMatchesReferenceAcrossProjectSpeeds(double sourceSpeed, double targetSpeed)
    {
        var source = Create(sourceSpeed); var project = Create(targetSpeed);
        var oldSource = new ReferenceTimelineEditor(source); using var newSource = new VideoTimelineEditor(source);
        var clipIds = new[] { source.Clips[0].Id, source.Clips[2].Id }; var effectIds = new[] { source.Effects[0].Id };
        var expected = oldSource.CopySelection(clipIds, effectIds)!; var actual = newSource.CopySelection(clipIds, effectIds)!;
        foreach (var at in new[] { TimeSpan.FromTicks(-1), TimeSpan.Zero, TimeSpan.FromTicks(10_000_003), ReferenceTimelineLayout.GetClipEnd(project, project.Clips[0]), TimeSpan.MaxValue })
        {
            var before = new ReferenceTimelineEditor(project); using var after = new VideoTimelineEditor(project);
            var error = Compare(() => before.PasteSelection(expected, at), () => after.PasteSelection(actual, at));
            SameWithGeneratedLayers(before.Project, after.Project);
            if (error is not null) { Assert.Same(project, after.Project); Assert.False(after.CanUndo); }
            else
            {
                Assert.Equal(project.Clips, after.Project.Clips.Take(project.Clips.Count));
                Assert.Equal(project.Effects, after.Project.Effects.Take(project.Effects.Count));
                Assert.Equal(after.Project.Clips.Count, after.Project.Clips.Select(c => c.Id).Distinct().Count());
                Compare(before.Undo, after.Undo); Same(before.Project, after.Project);
                Compare(before.Redo, after.Redo); SameWithGeneratedLayers(before.Project, after.Project);
            }
        }
    }

    // 새 레이어·배치·조각 식별자는 같은 배열 위치의 참조 관계로 비교합니다.
    private static void SameWithGeneratedLayers(VideoTimelineProject a, VideoTimelineProject b)
    {
        Assert.Equal(a.Tracks.Select(t => t with { Id = Guid.Empty }), b.Tracks.Select(t => t with { Id = Guid.Empty }));
        Assert.Equal(a.EffectTracks.Select(t => t with { Id = Guid.Empty }), b.EffectTracks.Select(t => t with { Id = Guid.Empty }));
        Assert.Equal(a.Placements.Select(p => p with { Id = Guid.Empty }), b.Placements.Select(p => p with { Id = Guid.Empty }));
        var at = a.Tracks.Select(t => t.Id).Concat(a.EffectTracks.Select(t => t.Id)).ToArray();
        var bt = b.Tracks.Select(t => t.Id).Concat(b.EffectTracks.Select(t => t.Id)).ToArray();
        var ap = a.Placements.Select(p => p.Id).ToArray(); var bp = b.Placements.Select(p => p.Id).ToArray();
        Assert.Equal(a.Clips.Select(c => (c with { Id = Guid.Empty, TrackId = Guid.Empty, PlacementId = Guid.Empty }, Array.IndexOf(at, c.TrackId), Array.IndexOf(ap, c.PlacementId))),
            b.Clips.Select(c => (c with { Id = Guid.Empty, TrackId = Guid.Empty, PlacementId = Guid.Empty }, Array.IndexOf(bt, c.TrackId), Array.IndexOf(bp, c.PlacementId))));
        Assert.Equal(a.Effects.Select(e => (e with { Id = Guid.Empty, TrackId = Guid.Empty }, Array.IndexOf(at, e.TrackId))),
            b.Effects.Select(e => (e with { Id = Guid.Empty, TrackId = Guid.Empty }, Array.IndexOf(bt, e.TrackId))));
        Assert.Equal(a.LayerOrder.Select(id => Array.IndexOf(at, id)), b.LayerOrder.Select(id => Array.IndexOf(bt, id)));
        Assert.Equal(a.Settings, b.Settings); Assert.Equal(a.RetainedCanvasBounds, b.RetainedCanvasBounds); Assert.Equal(a.Playhead, b.Playhead);
    }
    // 선택 복사·삭제에서 공유 배치·빈 행·누락 선택과 원래 순서를 비교합니다.
    [Fact]
    public void CopyAndRemovePreserveSelectedPiecesAndReferences()
    {
        var project = Create(1.37); var missing = Guid.NewGuid();
        Guid[][] selections = [[], [missing], [project.Clips[0].Id], [project.Clips[2].Id, project.Clips[0].Id, project.Clips[0].Id], project.Clips.Select(c => c.Id).ToArray()];
        foreach (var clips in selections)
            foreach (var effects in new Guid[][] { [], [missing], [project.Effects[0].Id], project.Effects.Select(e => e.Id).ToArray() })
            {
                var before = new ReferenceTimelineEditor(project); using var after = new VideoTimelineEditor(project);
                var expected = before.CopySelection(clips, effects); var actual = after.CopySelection(clips, effects);
                Assert.Equal(expected is null, actual is null);
                if (expected is not null) { Same(expected.Snapshot, actual!.Snapshot); Assert.Equal(expected.AssetIds, actual.AssetIds); }
                Assert.Same(project, after.Project); Assert.False(after.CanUndo);
                Compare(() => before.RemoveSelection(clips, effects), () => after.RemoveSelection(clips, effects)); Same(before.Project, after.Project);
                Compare(before.Undo, after.Undo); Same(before.Project, after.Project);
                Compare(before.Redo, after.Redo); Same(before.Project, after.Project);
            }
    }

    // 복사·삭제의 널 선택은 실제 해당 종류의 조각이 있을 때만 기존처럼 거부합니다.
    [Fact]
    public void ClipboardNullSelectionsPreserveLazyErrors()
    {
        foreach (var project in new[] { Create(1), VideoTimelineProject.Create() })
        {
            var before = new ReferenceTimelineEditor(project); using var after = new VideoTimelineEditor(project);
            Compare(() => before.CopySelection(null!, []) is not null, () => after.CopySelection(null!, []) is not null);
            Compare(() => before.CopySelection([], null!) is not null, () => after.CopySelection([], null!) is not null);
            Compare(() => before.RemoveSelection(null!, []), () => after.RemoveSelection(null!, []));
            Compare(() => before.RemoveSelection([], null!), () => after.RemoveSelection([], null!));
            Same(before.Project, after.Project);
        }
    }
    // 배속·선택 조합·이동 방향별 결과와 실패 원자성을 기존 구현과 비교합니다.
    [Theory]
    [InlineData(.5)] [InlineData(1.37)] [InlineData(3)]
    public void MovementMatchesReferenceAcrossTracksAndSelections(double speed)
    {
        var project = Create(speed);
        for (var selection = 0; selection < 5; selection++)
            foreach (var offset in new[] { -1, 0, 1 })
                foreach (var ticks in new[] { -20_000_000L, -1, 0, 1, 10_000_003 })
                {
                    var before = new ReferenceTimelineEditor(project); using var after = new VideoTimelineEditor(project);
                    Guid[] clips = selection switch { 0 => [project.Clips[0].Id], 1 => project.Clips.Select(c => c.Id).Reverse().ToArray(),
                        2 => [project.Clips[2].Id, project.Clips[0].Id, project.Clips[0].Id], 4 => [project.Clips[0].Id], _ => [] };
                    Guid[] effects = selection is 3 or 4 ? [project.Effects[0].Id] : [];
                    var history = after.CurrentHistoryId;
                    var error = Compare(() => before.MoveSelection(clips, effects, TimeSpan.FromTicks(ticks), offset),
                        () => after.MoveSelection(clips, effects, TimeSpan.FromTicks(ticks), offset));
                    Same(before.Project, after.Project);
                    if (error is not null) { Assert.Same(project, after.Project); Assert.Equal(history, after.CurrentHistoryId); }
                    Compare(before.Undo, after.Undo); Same(before.Project, after.Project);
                    Compare(before.Redo, after.Redo); Same(before.Project, after.Project);
                }
    }

    // 공유 배치는 이동한 조각마다 독립시키고 원래 빈 트랙은 보존합니다.
    [Fact]
    public void SharedPlacementAndEmptyTrackLifetimeMatchReference()
    {
        var project = Create(1); var selected = project.Clips.Where(c => c.TrackId == project.Tracks[0].Id).Select(c => c.Id).ToArray();
        var before = new ReferenceTimelineEditor(project); using var after = new VideoTimelineEditor(project);
        Compare(() => before.MoveSelection(selected, [], TimeSpan.FromSeconds(10), 1), () => after.MoveSelection(selected, [], TimeSpan.FromSeconds(10), 1));
        Same(before.Project, after.Project);
        Assert.DoesNotContain(after.Project.Tracks, t => t.Id == project.Tracks[0].Id);
        Assert.Contains(after.Project.Tracks, t => t.Id == project.Tracks[3].Id);
        Assert.Equal(selected.Length + project.Placements.Count, after.Project.Placements.Count);
        Assert.Equal(selected.Length, after.Project.Clips.Where(c => selected.Contains(c.Id)).Select(c => c.PlacementId).Distinct().Count());
    }

    // 선택 중복·널·사라진 참조의 오류 순서와 무변경 요청을 보존합니다.
    [Fact]
    public void SelectionErrorsAndNoOpsPreserveHistory()
    {
        var project = Create(1); var before = new ReferenceTimelineEditor(project); using var after = new VideoTimelineEditor(project);
        var missing = Guid.NewGuid();
        Compare(() => before.MoveSelection(null!, [], TimeSpan.Zero), () => after.MoveSelection(null!, [], TimeSpan.Zero));
        Compare(() => before.MoveSelection([missing], null!, TimeSpan.Zero), () => after.MoveSelection([missing], null!, TimeSpan.Zero));
        Compare(() => before.MoveSelection([], [missing], TimeSpan.Zero), () => after.MoveSelection([], [missing], TimeSpan.Zero));
        Compare(() => before.MoveSelection([], [], TimeSpan.MaxValue, int.MaxValue), () => after.MoveSelection([], [], TimeSpan.MaxValue, int.MaxValue));
        Compare(() => before.MoveSelection([project.Clips[0].Id], [], TimeSpan.Zero), () => after.MoveSelection([project.Clips[0].Id], [], TimeSpan.Zero));
        Assert.Same(project, after.Project); Assert.False(after.CanUndo);
        var ids = new[] { project.Clips[2].Id, project.Clips[0].Id, project.Clips[2].Id };
        Assert.Equal(ids.Take(2), NativeTimelineSelection.Validate(ids, project.Clips.Select(c => c.Id).ToArray()));
        Compare(() => before.SetClipsPlaybackSpeed(ids, 2), () => after.SetClipsPlaybackSpeed(ids, 2)); Same(before.Project, after.Project);
    }

    // 효과만 선택해도 기존 전체 배속 변환의 오버플로가 같은 위치에서 발생합니다.
    [Fact]
    public void ExtremeMoveReportsSameCauseAndDoesNotCommit()
    {
        var initial = Create(1);
        var project = new VideoTimelineProject(initial.ProjectId, 7, initial.Settings with { PlaybackSpeed = 1e20 }, [], TimeSpan.Zero, 80,
            [], [], effects: initial.Effects, effectTracks: initial.EffectTracks);
        var before = new ReferenceTimelineEditor(project); using var after = new VideoTimelineEditor(project);
        var selected = project.Effects.Select(e => e.Id).ToArray();
        var error = Compare(() => before.MoveSelection([], selected, TimeSpan.MaxValue), () => after.MoveSelection([], selected, TimeSpan.MaxValue));
        Assert.IsType<ArgumentException>(error); Assert.IsType<OverflowException>(error!.InnerException);
        Assert.Same(project, after.Project); Assert.False(after.CanUndo);
    }

    // 효과 컷의 한 프레임 경계와 혼합 선택을 원래 시간축에서 비교합니다.
    [Theory]
    [InlineData(10, 1)] [InlineData(24000, 1001)] [InlineData(30000, 1001)]
    public void EffectSplitMatchesReferenceAtFrameBoundaries(int numerator, int denominator)
    {
        var initial = Create(1.37); var project = new VideoTimelineProject(initial.ProjectId, 7,
            initial.Settings with { FrameRateNumerator = numerator, FrameRateDenominator = denominator }, initial.Clips, TimeSpan.Zero, 80,
            initial.Tracks, initial.Placements, effects: initial.Effects, effectTracks: initial.EffectTracks, layerOrder: initial.LayerOrder);
        var frame = (long)Math.Floor((double)TimeSpan.TicksPerSecond * denominator / numerator); var start = project.Effects[0].Start.Ticks;
        foreach (var ticks in new[] { -1L, 0, start, start + 1, start + frame - 1, start + frame, start + frame + 1, start + 10_000_000, project.Effects[0].End.Ticks })
        {
            var before = new ReferenceTimelineEditor(project); using var after = new VideoTimelineEditor(project);
            var clips = project.Clips.Select(c => c.Id).ToArray(); var effects = project.Effects.Select(e => e.Id).ToArray();
            Compare(() => before.SplitSelection(clips, effects, TimeSpan.FromTicks(ticks)), () => after.SplitSelection(clips, effects, TimeSpan.FromTicks(ticks)));
            Same(before.Project, after.Project, generatedIds: true);
            Assert.Equal(after.Project.Clips.Count, after.Project.Clips.Select(c => c.Id).Distinct().Count());
            Assert.Equal(after.Project.Effects.Count, after.Project.Effects.Select(e => e.Id).Distinct().Count());
            Compare(before.Undo, after.Undo); Same(before.Project, after.Project);
            Compare(() => before.SplitEffect(effects[0], TimeSpan.FromTicks(ticks), true), () => after.SplitEffect(effects[0], TimeSpan.FromTicks(ticks), true));
            Same(before.Project, after.Project, generatedIds: true);
        }
    }

    // 혼합 순서의 재정렬·효과 추가·삭제·실행 취소를 같은 명령으로 비교합니다.
    [Fact]
    public void MixedLayerSynchronizationMatchesReference()
    {
        var initial = Create(1); var project = new VideoTimelineProject(initial.ProjectId, 7, initial.Settings, initial.Clips, TimeSpan.Zero, 80,
            initial.Tracks, initial.Placements, effects: initial.Effects, effectTracks: initial.EffectTracks, layerOrder: initial.LayerOrder.Reverse().ToArray());
        var before = new ReferenceTimelineEditor(project); using var after = new VideoTimelineEditor(project);
        for (var index = 0; index < project.LayerOrder.Count; index++)
        {
            var id = project.LayerOrder[index];
            Compare(() => before.ReorderLayer(id, 0), () => after.ReorderLayer(id, 0)); Same(before.Project, after.Project);
        }
        for (var index = 0; index < project.Tracks.Count; index++)
        {
            var id = project.Tracks[index].Id;
            Compare(() => before.ReorderTrack(id, 0), () => after.ReorderTrack(id, 0)); Same(before.Project, after.Project);
        }
        foreach (var track in project.EffectTracks)
        {
            Compare(() => before.ReorderEffectTrack(track.Id, 0), () => after.ReorderEffectTrack(track.Id, 0)); Same(before.Project, after.Project);
        }
        var effect = project.Effects[0] with { Id = Guid.NewGuid(), TrackId = Guid.NewGuid() };
        Compare(() => before.AddEffect(effect), () => after.AddEffect(effect)); Same(before.Project, after.Project);
        Compare(() => before.RemoveSelection([project.Clips[0].Id], [effect.Id]), () => after.RemoveSelection([project.Clips[0].Id], [effect.Id])); Same(before.Project, after.Project);
        while (before.CanUndo) { Compare(before.Undo, after.Undo); Same(before.Project, after.Project); }
        while (before.CanRedo) { Compare(before.Redo, after.Redo); Same(before.Project, after.Project); }
        var missing = Guid.NewGuid();
        Compare(() => before.ReorderLayer(missing, -1), () => after.ReorderLayer(missing, -1));
        Compare(() => before.ReorderLayer(after.Project.LayerOrder[0], int.MaxValue), () => after.ReorderLayer(after.Project.LayerOrder[0], int.MaxValue));
    }

    // 컷 조각이 공유하는 배치와 서로 다른 종류의 빈 행을 포함한 프로젝트입니다.
    private static VideoTimelineProject Create(double speed)
    {
        var tracks = Enumerable.Range(0, 4).Select(i => new VideoTimelineTrack(Guid.NewGuid(), $"영상 {i}")).ToArray();
        var effects = Enumerable.Range(0, 3).Select(i => new VideoEffectTrack(Guid.NewGuid(), $"효과 {i}")).ToArray();
        var placement = new VideoPlacement(Guid.NewGuid(), -20, 10, 200, 100, Crop: new(.1, .2, .9, 1));
        var asset = Guid.NewGuid();
        var clips = Enumerable.Range(0, 6).Select(i => new VideoTimelineClip(Guid.NewGuid(), asset, TimeSpan.Zero, TimeSpan.FromSeconds(1),
            TrackId: tracks[i / 2].Id, PlacementId: placement.Id, Start: TimeSpan.FromSeconds(2 + i % 2 * 3), PlaybackSpeed: 1.25)).ToArray();
        var shapes = Enumerable.Range(0, 2).Select(i => new VideoEffect(Guid.NewGuid(), effects[i].Id, VideoEffectKind.Text,
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), i * 10, 0, 100, 50, new(Text: $"한글 {i}"))).ToArray();
        return new(Guid.NewGuid(), 7, new(PlaybackSpeed: speed), clips, TimeSpan.Zero, 80, tracks, [placement], effects: shapes, effectTracks: effects,
            layerOrder: [tracks[0].Id, effects[0].Id, tracks[1].Id, effects[1].Id, tracks[2].Id, effects[2].Id, tracks[3].Id]);
    }

    // 성공 값과 오류 종류·메시지·내부 원인이 같은지 확인합니다.
    private static Exception? Compare(Func<bool> before, Func<bool> after)
    {
        bool expected = false, actual = false;
        var oldError = Record.Exception(() => expected = before()); var newError = Record.Exception(() => actual = after());
        Assert.Equal(oldError?.GetType(), newError?.GetType()); Assert.Equal(oldError?.Message, newError?.Message);
        Assert.Equal(oldError?.InnerException?.GetType(), newError?.InnerException?.GetType());
        if (oldError is null) Assert.Equal(expected, actual); return newError;
    }

    // 새 식별자는 참조 관계로 비교하고 나머지 모든 편집 값은 그대로 비교합니다.
    private static void Same(VideoTimelineProject a, VideoTimelineProject b, bool generatedIds = false)
    {
        var ai = a.Placements.Select((p, index) => (p.Id, index)).ToDictionary(p => p.Id, p => p.index);
        var bi = b.Placements.Select((p, index) => (p.Id, index)).ToDictionary(p => p.Id, p => p.index);
        Assert.Equal(a.Clips.Select(c => (c with { Id = generatedIds ? Guid.Empty : c.Id, PlacementId = Guid.Empty }, ai[c.PlacementId])),
            b.Clips.Select(c => (c with { Id = generatedIds ? Guid.Empty : c.Id, PlacementId = Guid.Empty }, bi[c.PlacementId])));
        Assert.Equal(a.Placements.Select(p => p with { Id = Guid.Empty }), b.Placements.Select(p => p with { Id = Guid.Empty }));
        Assert.Equal(a.Effects.Select(e => e with { Id = generatedIds ? Guid.Empty : e.Id }), b.Effects.Select(e => e with { Id = generatedIds ? Guid.Empty : e.Id }));
        Assert.Equal(a.Tracks, b.Tracks); Assert.Equal(a.EffectTracks, b.EffectTracks); Assert.Equal(a.LayerOrder, b.LayerOrder);
        Assert.Equal(a.Settings, b.Settings); Assert.Equal(a.RetainedCanvasBounds, b.RetainedCanvasBounds); Assert.Equal(a.CompositionView, b.CompositionView);
        Assert.Equal(a.BackgroundColor, b.BackgroundColor); Assert.Equal(a.Playhead, b.Playhead);
    }
}
