using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoLayerOrderTests
{
    // 공통 순서 변경은 실행 취소와 다시 실행 및 미리보기 복사에 그대로 보존된다.
    [Fact]
    public void MixedOrderUndoAndPreviewArePreserved()
    {
        var editor = Create();
        var original = editor.Project.LayerOrder.ToArray();
        Assert.True(editor.ReorderLayer(original[0], 2));
        Assert.Equal(new[] { original[1], original[2], original[0] }, editor.Project.LayerOrder);
        Assert.Equal(editor.Project.LayerOrder, VideoPreviewFrameRate.CreateProject(editor.Project, 15).LayerOrder);
        Assert.True(editor.Undo());
        Assert.Equal(original, editor.Project.LayerOrder);
        Assert.True(editor.Redo());
        Assert.Equal(original[0], editor.Project.LayerOrder.Last());
    }

    // 도형 앞뒤로 영상을 삽입하고 단독 행 이동을 한 번의 이력으로 확정한다.
    [Fact]
    public void InsertAndMoveUseGlobalIndicesAtomically()
    {
        var editor = Create();
        var before = editor.Project.LayerOrder.ToArray();
        var clip = editor.Project.Clips.First();
        Assert.True(editor.MoveToNewLayer(clip.Id, TimeSpan.FromSeconds(1), 1, true));
        Assert.Equal(clip.TrackId, editor.Project.LayerOrder[1]);
        Assert.Equal(TimeSpan.FromSeconds(1), editor.GetClipStart(clip.Id));
        editor.Undo();
        Assert.Equal(before, editor.Project.LayerOrder);
        Assert.Equal(TimeSpan.Zero, editor.GetClipStart(clip.Id));
        var effect = editor.Project.Effects.Single();
        editor.MoveEffectToNewLayer(effect.Id, TimeSpan.FromSeconds(1), 0, true);
        Assert.Equal(effect.TrackId, editor.Project.LayerOrder.First());
        editor.Undo();
        Assert.Equal(before, editor.Project.LayerOrder);
        Assert.Equal(TimeSpan.Zero, editor.Project.Effects.Single().Start);
    }

    // 분할 조각의 새 행과 복제·삭제가 기존 다른 종류 행을 이동시키지 않는다.
    [Fact]
    public void SplitMoveDuplicateAndDeleteMaintainReferences()
    {
        var editor = Create();
        var clip = editor.Project.Clips.First();
        editor.Split(TimeSpan.FromSeconds(2), clip.Id);
        var right = editor.Project.Clips.Single(c => c.AssetId == clip.AssetId && c.Id != clip.Id);
        editor.MoveToNewLayer(right.Id, TimeSpan.FromSeconds(2), 1, true);
        var moved = editor.Project.Clips.Single(c => c.Id == right.Id);
        Assert.NotEqual(clip.TrackId, moved.TrackId);
        Assert.Equal(moved.TrackId, editor.Project.LayerOrder[1]);
        Assert.NotEqual(clip.PlacementId, moved.PlacementId);
        var effect = editor.Project.Effects.Single();
        editor.SplitEffect(effect.Id, TimeSpan.FromSeconds(2));
        var second = editor.Project.Effects.Single(e => e.Id != effect.Id);
        editor.MoveEffectToNewLayer(second.Id, TimeSpan.FromSeconds(2), 0, true);
        Assert.NotEqual(effect.TrackId, editor.Project.Effects.Single(e => e.Id == second.Id).TrackId);
        var beforeDuplicate = editor.Project.LayerOrder.ToArray();
        editor.DuplicateEffect(effect.Id);
        Assert.Equal(beforeDuplicate, editor.Project.LayerOrder.Take(beforeDuplicate.Length));
        var duplicate = editor.Project.Effects.Last();
        editor.RemoveEffect(duplicate.Id);
        Assert.Equal(beforeDuplicate, editor.Project.LayerOrder);
        editor.Remove(right.Id);
        Assert.DoesNotContain(moved.TrackId, editor.Project.LayerOrder);
        VideoTimelineEditor.Validate(editor.Project);
    }

    // 타입별 재정렬은 다른 종류 슬롯을 유지하며 공통 합성 순서에 반영된다.
    [Fact]
    public void LegacyReorderKeepsOtherKindSlot()
    {
        var editor = Create();
        var original = editor.Project.LayerOrder.ToArray();
        editor.ReorderTrack(original[0], 1);
        Assert.Equal(new[] { original[2], original[1], original[0] }, editor.Project.LayerOrder);
        Assert.Equal(original[2], VideoTimelineLayout.GetActiveClips(editor.Project, TimeSpan.Zero)[0].TrackId);
        editor.AddEffect(Effect());
        var top = editor.Project.EffectTracks.Last();
        editor.ReorderEffectTrack(top.Id, 0);
        Assert.Equal(top.Id, editor.Project.LayerOrder[1]);
        Assert.Equal(original[1], editor.Project.LayerOrder.Last());
    }

    // 혼합 순서가 달라도 활성 효과가 없는 시간 구간의 기존 캐시 키는 보존한다.
    [Fact]
    public void CacheTracksOnlyActiveMixedOrder()
    {
        var editor = Create();
        var effect = editor.Project.Effects.Single();
        editor.TrimEffect(effect.Id, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2));
        var before = Plan(editor.Project);
        editor.ReorderLayer(effect.TrackId, 2);
        var after = Plan(editor.Project);
        Assert.True(after.IsValid(before.GetKey(0)));
        Assert.False(after.IsValid(before.GetKey(40)));
        Assert.True(after.IsValid(before.GetKey(90)));
    }

    // 명시적 순서는 타입별 목록 순서와 달라도 일반 속성 변경에서 유지된다.
    [Fact]
    public void ExplicitOrderSurvivesOrdinaryEdits()
    {
        var initial = Create().Project;
        var order = initial.LayerOrder.Reverse().ToArray();
        var project = new VideoTimelineProject(initial.ProjectId, initial.SchemaVersion, initial.Settings, initial.Clips,
            initial.Playhead, initial.PixelsPerSecond, initial.Tracks, initial.Placements, initial.CompositionView,
            initial.Effects, initial.EffectTracks, initial.BackgroundColor, initial.RetainedCanvasBounds, order);
        var editor = new VideoTimelineEditor(project);
        editor.SetBackgroundColor("#FF123456");
        Assert.Equal(order, editor.Project.LayerOrder);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero);
        Assert.Equal(order, editor.Project.LayerOrder.Take(order.Length));
    }

    // 누락·중복·외부 식별자와 종류가 겹친 트랙 식별자를 거부한다.
    [Fact]
    public void InvalidOrdersAreRejected()
    {
        var p = Create().Project;
        foreach (var order in new[] { p.LayerOrder.Take(2).ToArray(), new[] { p.LayerOrder[0], p.LayerOrder[0], p.LayerOrder[2] },
            new[] { p.LayerOrder[0], Guid.NewGuid(), p.LayerOrder[2] } })
        {
            var invalid = new VideoTimelineProject(p.ProjectId, p.SchemaVersion, p.Settings, p.Clips, p.Playhead, p.PixelsPerSecond,
                p.Tracks, p.Placements, p.CompositionView, p.Effects, p.EffectTracks, p.BackgroundColor, p.RetainedCanvasBounds, order);
            Assert.Throws<ArgumentException>(() => VideoTimelineEditor.Validate(invalid));
        }
        var effect = p.Effects[0] with { TrackId = p.Tracks[0].Id };
        var collision = new VideoTimelineProject(p.ProjectId, p.SchemaVersion, p.Settings, p.Clips, p.Playhead, p.PixelsPerSecond,
            p.Tracks, p.Placements, effects: [effect], effectTracks: [new(effect.TrackId, "효과")]);
        Assert.Throws<ArgumentException>(() => VideoTimelineEditor.Validate(collision));
    }

    // 영상·효과·영상 순서의 시험 프로젝트를 만든다.
    private static VideoTimelineEditor Create()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 240)));
        editor.InsertAtLayer(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero, 320, 240, 0);
        editor.AddEffectAtLayer(Effect(), 1);
        editor.InsertAtLayer(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero, 320, 240, 2);
        return editor;
    }

    // 시험에 사용할 독립 효과를 생성한다.
    private static VideoEffect Effect() => new(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Rectangle,
        TimeSpan.Zero, TimeSpan.FromSeconds(4), 0, 0, 30, 30, new());

    // 원본별로 고정 버전을 사용하여 합성 키를 생성한다.
    private static VideoPreviewRenderPlan Plan(VideoTimelineProject p) => new(p, 320, 240, 1,
        p.Clips.ToDictionary(c => c.AssetId, _ => "고정"));
}
