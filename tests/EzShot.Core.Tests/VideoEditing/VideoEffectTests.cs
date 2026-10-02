using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoEffectTests
{
    // 효과는 영상 배속과 삭제에 독립적이며 마지막 캔버스와 이력을 보존한다.
    [Fact]
    public void EffectsRetainTimeCanvasAndHistory()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero, 640, 480, -20, -30);
        var clip = editor.Project.Clips.Single();
        var effect = Effect(1, 6);
        editor.AddEffect(effect);
        editor.SetSettings(editor.Project.Settings with { PlaybackSpeed = 2 });
        Assert.Equal(effect, editor.Project.Effects.Single());
        Assert.Equal(TimeSpan.FromSeconds(6), editor.Duration);
        var bounds = editor.Project.CanvasBounds;
        editor.Remove(clip.Id);
        Assert.True(editor.Project.HasContent);
        Assert.Equal(bounds, editor.Project.CanvasBounds);
        Assert.Equal(bounds, editor.Project.RetainedCanvasBounds);
        Assert.DoesNotContain(effect.Id, editor.UsedAssetIds);
        editor.Undo();
        Assert.Single(editor.Project.Clips);
        Assert.Null(editor.Project.RetainedCanvasBounds);
        editor.Redo();
        Assert.Equal(bounds, editor.Project.CanvasBounds);
    }

    // 분할과 트림 및 같은 행 충돌은 시간과 이력을 원자적으로 유지한다.
    [Fact]
    public void SplitTrimAndCollisionAreAtomic()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        var effect = Effect(0, 4);
        editor.AddEffect(effect);
        Assert.True(editor.SplitEffect(effect.Id, TimeSpan.FromSeconds(2)));
        var right = editor.Project.Effects.Single(e => e.Id != effect.Id);
        Assert.Throws<ArgumentException>(() => editor.MoveEffect(right.Id, TimeSpan.FromSeconds(1)));
        Assert.Equal(TimeSpan.FromSeconds(2), editor.Project.Effects.Single(e => e.Id == right.Id).Start);
        Assert.True(editor.TrimEffect(effect.Id, TimeSpan.Zero, TimeSpan.FromSeconds(1)));
        Assert.True(editor.MoveEffect(right.Id, TimeSpan.FromSeconds(1)));
        Assert.False(editor.SplitEffect(effect.Id, TimeSpan.FromTicks(1), true));
        Assert.Throws<ArgumentException>(() => editor.TrimEffect(effect.Id, TimeSpan.Zero, TimeSpan.FromTicks(1), true));
    }

    // 순서와 숨김은 합성 목록에 반영되고 숨겨도 길이와 복사 상태를 유지한다.
    [Fact]
    public void VisibilityOrderAndPreviewCopyPreserveEffects()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 240)));
        var effect = Effect(0, 4);
        editor.AddEffect(effect);
        editor.DuplicateEffect(effect.Id);
        var duplicate = editor.Project.Effects.Last();
        editor.ReorderEffectTrack(duplicate.TrackId, 0);
        Assert.Equal(duplicate.Id, VideoTimelineLayout.GetActiveEffects(editor.Project, TimeSpan.Zero)[0].Id);
        editor.SetEffectTrackVisible(effect.TrackId, false);
        Assert.Single(VideoTimelineLayout.GetActiveEffects(editor.Project, TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromSeconds(4), editor.Duration);
        editor.SetBackgroundColor("#FF112233");
        var preview = VideoPreviewFrameRate.CreateProject(editor.Project, 15);
        Assert.Equal(editor.Project.Effects, preview.Effects);
        Assert.Equal(editor.Project.EffectTracks, preview.EffectTracks);
        Assert.Equal("#FF112233", preview.BackgroundColor);
        Assert.Equal(new VideoCanvasBounds(0, 0, 320, 240), preview.CanvasBounds);
        editor.Undo();
        Assert.Equal("#FF000000", editor.Project.BackgroundColor);
    }

    // 스타일 변경은 활성 구간만 무효화하고 배경 변경은 전체를 무효화한다.
    [Fact]
    public void CacheOnlyInvalidatesAffectedIntervals()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 240)));
        var baseEffect = Effect(0, 5);
        var changedEffect = Effect(1, 2);
        editor.AddEffect(baseEffect);
        editor.AddEffect(changedEffect);
        var before = Plan(editor.Project);
        editor.UpdateEffect(changedEffect with { Style = changedEffect.Style with { FillColor = "#FFFFFFFF" } });
        var after = Plan(editor.Project);
        Assert.True(after.IsValid(before.GetKey(0)));
        Assert.False(after.IsValid(before.GetKey(40)));
        Assert.True(after.IsValid(before.GetKey(90)));
        editor.SetBackgroundColor("#FF112233");
        Assert.False(Plan(editor.Project).IsValid(after.GetKey(90)));
    }

    // 잘못된 색상과 수치 및 참조는 프로젝트에 반영하지 않는다.
    [Fact]
    public void InvalidEffectsAreRejected()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        var effect = Effect(0, 1);
        foreach (var invalid in new[] { effect with { Width = double.NaN }, effect with { Kind = (VideoEffectKind)99 },
            effect with { Style = effect.Style with { FillColor = "red" } }, effect with { Style = effect.Style with { Opacity = 2 } },
            effect with { Start = TimeSpan.FromSeconds(-1) }, effect with { TrackId = Guid.Empty } })
            Assert.Throws<ArgumentException>(() => editor.AddEffect(invalid));
        Assert.Empty(editor.Project.Effects);
    }

    // 검사에 필요한 기본 독립 효과를 생성한다.
    private static VideoEffect Effect(int start, int end) => new(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Rectangle,
        TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), 10, 20, 100, 100, new());

    // 원본 없는 효과 프로젝트의 렌더 키를 생성한다.
    private static VideoPreviewRenderPlan Plan(VideoTimelineProject project) => new(project, 320, 240, 1, new Dictionary<Guid, string>());
}
