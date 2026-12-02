using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativeTimelineHistoryTests
{
    // 모든 편집 필드와 UTF-16 코드 단위를 네이티브 이력 왕복에서 보존합니다.
    [Fact]
    public void SnapshotPreservesAllEditingFieldsAndUtf16()
    {
        var project = Create();
        using var bytes = VideoNativeProjectCodec.Encode(project);
        using var history = new NativeTimelineHistory(bytes.GetBuffer().AsSpan(0, (int)bytes.Length));
        Same(project, VideoNativeProjectCodec.Decode(history.Read()));
        Assert.False(history.Commit(bytes.GetBuffer().AsSpan(0, (int)bytes.Length)));
        Assert.False(history.CanUndo); Assert.False(history.CanRedo);
    }

    // 보기·실패·같은 값 편집은 이력을 늘리지 않으며 기존 이력 식별자를 복원합니다.
    [Fact]
    public void UndoRedoPreserveViewAndHistoryIdentity()
    {
        var initial = Create(); var old = new ReferenceTimelineEditor(initial); using var current = new VideoTimelineEditor(initial);
        var first = current.CurrentHistoryId;
        var changed = initial.Placements[0] with { X = 400, Width = 240 };
        Assert.Equal(old.UpdatePlacement(changed), current.UpdatePlacement(changed)); var second = current.CurrentHistoryId;
        var effect = initial.Effects[0] with { Style = initial.Effects[0].Style with { Text = "두 번째\n텍스트\0\ud800" } };
        Assert.Equal(old.UpdateEffect(effect), current.UpdateEffect(effect)); var third = current.CurrentHistoryId;
        old.SetViewState(TimeSpan.FromSeconds(12), 123.5); current.SetViewState(TimeSpan.FromSeconds(12), 123.5);
        old.SetCompositionView(new(1.75, -4, 60)); current.SetCompositionView(new(1.75, -4, 60));
        Assert.Equal(third, current.CurrentHistoryId); Assert.True(current.RetainedHistoryIds.SetEquals([first, second, third]));
        Assert.Equal(old.Undo(), current.Undo()); Same(old.Project, current.Project); Assert.Equal(second, current.CurrentHistoryId);
        Assert.False(current.UpdatePlacement(current.Project.Placements[0])); Assert.True(current.CanRedo);
        var snapshot = current.Project;
        Assert.Throws<ArgumentException>(() => current.UpdatePlacement(changed with { Width = -1 }));
        Assert.Same(snapshot, current.Project); Assert.True(current.CanRedo); Assert.Equal(second, current.CurrentHistoryId);
        Assert.Equal(old.Redo(), current.Redo()); Same(old.Project, current.Project); Assert.Equal(third, current.CurrentHistoryId);
        Assert.Equal(old.Undo(), current.Undo()); Assert.Equal(old.Undo(), current.Undo()); Same(old.Project, current.Project);
        Assert.Equal(first, current.CurrentHistoryId); Assert.False(current.CanUndo);
        Assert.Equal(old.SetTrackMuted(initial.Tracks[0].Id, false), current.SetTrackMuted(initial.Tracks[0].Id, false));
        Same(old.Project, current.Project); Assert.False(current.CanRedo); Assert.False(current.RetainedHistoryIds.Contains(third));
    }

    // 삭제 원본을 현재와 양쪽 이력에서 정리하고 다른 효과·보기·레이어는 보존합니다.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void SourceDeletionRewritesBothHistories(bool all)
    {
        var initial = Create(); var old = new ReferenceTimelineEditor(initial); using var current = new VideoTimelineEditor(initial);
        old.SetTrackMuted(initial.Tracks[0].Id, true); current.SetTrackMuted(initial.Tracks[0].Id, true);
        old.UpdatePlacement(initial.Placements[0] with { X = 800 }); current.UpdatePlacement(initial.Placements[0] with { X = 800 });
        old.UpdateEffect(initial.Effects[0] with { X = 12 }); current.UpdateEffect(initial.Effects[0] with { X = 12 });
        old.Undo(); current.Undo(); old.SetViewState(TimeSpan.FromSeconds(20), 140); current.SetViewState(TimeSpan.FromSeconds(20), 140);
        var ids = initial.Clips.Take(all ? 2 : 1).Select(c => c.AssetId).ToHashSet();
        Assert.Equal(old.ForgetAssets(ids), current.ForgetAssets(ids)); Same(old.Project, current.Project);
        Assert.True(old.UsedAssetIds.SetEquals(current.UsedAssetIds)); Assert.False(current.UsedAssetIds.Overlaps(ids));
        Assert.Equal(old.RetainedHistoryIds.Count, current.RetainedHistoryIds.Count);
        Assert.Equal(old.Redo(), current.Redo()); Same(old.Project, current.Project);
        while (old.CanUndo) { Assert.True(current.Undo()); old.Undo(); Same(old.Project, current.Project); }
        while (old.CanRedo) { Assert.True(current.Redo()); old.Redo(); Same(old.Project, current.Project); }
        Assert.False(current.ForgetAssets(ids));
        Same(ReferenceTimelineEditor.WithoutAssets(initial, ids), VideoTimelineEditor.WithoutAssets(initial, ids));
    }

    // 손상 입력과 해제 뒤 호출을 거부하고 정상 이력은 보존합니다.
    [Fact]
    public void MalformedCommitAndDisposedCallsAreRejected()
    {
        var project = Create(); using var bytes = VideoNativeProjectCodec.Encode(project);
        var data = bytes.ToArray(); using var history = new NativeTimelineHistory(data);
        var id = history.CurrentId;
        foreach (var length in new[] { 0, 4, 100, data.Length - 1 })
            Assert.Throws<InvalidDataException>(() => history.Commit(data.AsSpan(0, length)));
        var damaged = data.ToArray(); damaged[0] = 0;
        Assert.Throws<InvalidDataException>(() => history.Commit(damaged));
        Assert.Equal(id, history.CurrentId); Assert.False(history.CanUndo); Same(project, VideoNativeProjectCodec.Decode(history.Read()));
        history.Dispose(); history.Dispose(); Assert.Throws<ObjectDisposedException>(() => history.Read());
    }

    // 서로 다른 영상·효과·자르기·순서·이름을 가진 유효 상태를 만듭니다.
    private static VideoTimelineProject Create()
    {
        var a = new VideoTimelineTrack(Guid.NewGuid(), "첫 영상 🎬", true); var b = new VideoTimelineTrack(Guid.NewGuid(), "두 번째 영상");
        var effectTrack = new VideoEffectTrack(Guid.NewGuid(), "독립 효과", false);
        var p = new VideoPlacement(Guid.NewGuid(), -40.5, -20, 200, 100, false, false, new(.1, .2, .9, .8));
        var q = new VideoPlacement(Guid.NewGuid(), 200, 70, 320, 200);
        var clips = new[] { new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(12),
            TrackId: a.Id, PlacementId: p.Id, Start: TimeSpan.FromSeconds(1), PlaybackSpeed: 1.37),
            new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(15), TrackId: b.Id, PlacementId: q.Id, PlaybackSpeed: .5) };
        var style = new VideoEffectStyle("#FF123456", "#87654321", 5.5, .37, 27.5, "Noto Sans KR", "한글\n🎬\0\ud800", "Right", 23.5, true, true, false);
        var effect = new VideoEffect(Guid.NewGuid(), effectTrack.Id, VideoEffectKind.Text, TimeSpan.FromSeconds(.25), TimeSpan.FromSeconds(25), 3, 7, 180, 35, style, false, true, true);
        return new(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(FrameRateNumerator: 30000, FrameRateDenominator: 1001, PlaybackSpeed: 1.13), clips,
            TimeSpan.FromSeconds(5), 88.5, [a,b], [p,q], new(1.25,-40,80), [effect], [effectTrack], "#FF102030", new(-100,-100,900,700), [a.Id,effectTrack.Id,b.Id]);
    }
    // 복원 가능한 모든 공개 편집·보기 속성을 비교합니다.
    private static void Same(VideoTimelineProject a, VideoTimelineProject b)
    {
        Assert.Equal(a.ProjectId,b.ProjectId); Assert.Equal(a.SchemaVersion,b.SchemaVersion); Assert.Equal(a.Settings,b.Settings);
        Assert.Equal(a.Clips,b.Clips); Assert.Equal(a.Tracks,b.Tracks); Assert.Equal(a.Placements,b.Placements); Assert.Equal(a.Effects,b.Effects);
        Assert.Equal(a.EffectTracks,b.EffectTracks); Assert.Equal(a.LayerOrder,b.LayerOrder); Assert.Equal(a.BackgroundColor,b.BackgroundColor);
        Assert.Equal(a.RetainedCanvasBounds,b.RetainedCanvasBounds); Assert.Equal(a.CompositionView,b.CompositionView);
        Assert.Equal(a.Playhead,b.Playhead); Assert.Equal(a.PixelsPerSecond,b.PixelsPerSecond);
    }
}
