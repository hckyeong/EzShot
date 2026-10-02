using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoTimelineClipboardTests
{
    // 컷 조각 하나만 복사하고 원본 구간·크기·배속·음소거와 독립 배치를 보존합니다.
    [Fact]
    public void VideoPiecePreservesPropertiesAndHasIndependentIds()
    {
        var editor = CreateVideo();
        var clip = editor.Project.Clips[0];
        editor.SetClipPlaybackSpeed(clip.Id, 2);
        editor.Split(TimeSpan.FromSeconds(2), clip.Id, true);
        clip = editor.Project.Clips[1];
        editor.SetTrackMuted(clip.TrackId, true);
        var placement = editor.Project.Placements[0] with { X = -40, Y = 25, Width = 640, Height = 400, PreserveAspect = false,
            Crop = new(.1, .2, .9, 1) };
        editor.UpdatePlacement(placement);
        editor.SetViewState(TimeSpan.FromSeconds(1.633), 80);
        var before = editor.Project;
        var snapshot = editor.CopySelection([clip.Id], [])!;
        editor.PasteSelection(snapshot, before.Playhead);
        var added = editor.Project.Clips[^1];
        Assert.Equal(before.Clips.Count + 1, editor.Project.Clips.Count);
        Assert.Equal(clip with { Id = added.Id, TrackId = added.TrackId, PlacementId = added.PlacementId, Start = added.Start }, added);
        Assert.NotEqual(clip.Id, added.Id); Assert.NotEqual(clip.PlacementId, added.PlacementId); Assert.NotEqual(clip.TrackId, added.TrackId);
        Assert.Equal(before.Playhead, editor.GetClipStart(added.Id));
        Assert.Equal(before.Playhead, editor.Project.Playhead);
        Assert.Equal(placement with { Id = added.PlacementId }, editor.Project.Placements[^1]);
        Assert.True(editor.Project.Tracks[^1].IsMuted);
        Assert.Equal(added.TrackId, editor.Project.LayerOrder[^1]);
        editor.UpdatePlacement(placement with { Id = added.PlacementId, X = 75 });
        Assert.Equal(placement, editor.Project.Placements.Single(p => p.Id == placement.Id));
    }

    // 잘라내기는 공유 배치의 다른 컷과 빈 구간을 유지하고 한 번의 이력으로 되돌립니다.
    [Fact]
    public void CutPasteUndoRedoKeepOtherPieceAndClipboardSnapshot()
    {
        var editor = CreateVideo();
        editor.Split(TimeSpan.FromSeconds(4), editor.Project.Clips[0].Id, true);
        var before = editor.Project;
        var cut = before.Clips[1];
        var snapshot = editor.CopySelection([cut.Id], [])!;
        Assert.True(editor.RemoveSelection([cut.Id], []));
        Assert.Equal(before.Clips[0], Assert.Single(editor.Project.Clips));
        Assert.Equal(before.Placements, editor.Project.Placements);
        Assert.True(editor.Undo()); Assert.Equal(before.Clips, editor.Project.Clips);
        Assert.True(editor.Redo()); Assert.Single(editor.Project.Clips);
        Assert.True(editor.PasteSelection(snapshot, TimeSpan.FromSeconds(1)));
        var pasted = editor.Project.Clips[^1];
        Assert.Equal(cut.SourceIn, pasted.SourceIn);
        Assert.True(editor.Undo()); Assert.Single(editor.Project.Clips);
        Assert.True(editor.Redo()); Assert.Equal(pasted, editor.Project.Clips[^1]);
        Assert.True(editor.PasteSelection(snapshot, TimeSpan.FromSeconds(1)));
        Assert.NotEqual(pasted.Id, editor.Project.Clips[^1].Id);
        Assert.NotEqual(pasted.PlacementId, editor.Project.Clips[^1].PlacementId);
    }

    // 효과의 모든 편집값과 표시 상태를 보존하고 원본 변경 뒤에도 복사 시점 값을 붙입니다.
    [Theory]
    [InlineData(VideoEffectKind.Rectangle)]
    [InlineData(VideoEffectKind.Ellipse)]
    [InlineData(VideoEffectKind.Line)]
    [InlineData(VideoEffectKind.Arrow)]
    [InlineData(VideoEffectKind.Text)]
    [InlineData(VideoEffectKind.Mosaic)]
    [InlineData(VideoEffectKind.Blur)]
    public void EffectPiecePreservesIndependentStyleAndTrack(VideoEffectKind kind)
    {
        var editor = CreateVideo();
        var effect = new VideoEffect(Guid.NewGuid(), Guid.NewGuid(), kind, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3),
            -5, 30, 120, 80, new(Text: "두 줄\n텍스트", Strength: 28, Opacity: .4, ArrowAtStart: true), FlipX: true);
        editor.AddEffect(effect, "복사할 효과");
        editor.SetEffectTrackVisible(effect.TrackId, false);
        var snapshot = editor.CopySelection([], [effect.Id])!;
        editor.UpdateEffect(effect with { X = 300, Style = effect.Style with { Text = "바뀐 내용" } });
        var at = TimeSpan.FromSeconds(1.633);
        editor.SetViewState(at, 80);
        editor.PasteSelection(snapshot, at);
        var pasted = editor.Project.Effects[^1];
        Assert.Equal(effect with { Id = pasted.Id, TrackId = pasted.TrackId, Start = at, End = at + (effect.End - effect.Start) }, pasted);
        Assert.NotEqual(effect.Id, pasted.Id); Assert.NotEqual(effect.TrackId, pasted.TrackId);
        Assert.False(editor.Project.EffectTracks[^1].IsVisible);
        Assert.Equal(at, editor.Project.Playhead);
    }

    // 복수 선택의 시간차·레이어 순서와 다른 프로젝트 배속에서도 실제 출력 속도를 보존합니다.
    [Fact]
    public void GroupPasteRetainsOffsetsOrderAndEffectiveSpeed()
    {
        var source = CreateVideo();
        source.SetSettings(source.Project.Settings with { PlaybackSpeed = 2 });
        source.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(1), 320, 180);
        var snapshot = source.CopySelection(source.Project.Clips.Select(c => c.Id).ToArray(), [])!;
        var target = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 180, PlaybackSpeed: .5)));
        target.PasteSelection(snapshot, TimeSpan.FromSeconds(2));
        Assert.Equal(new[] { 2d, 3d }, target.Project.Clips.Select(c => target.GetClipStart(c.Id).TotalSeconds));
        Assert.All(target.Project.Clips, c => Assert.Equal(2, VideoTimelineLayout.GetEffectiveSpeed(target.Project, c)));
        Assert.Equal(target.Project.Tracks.Select(t => t.Id), target.Project.LayerOrder);
        Assert.True(target.Undo()); Assert.Empty(target.Project.Clips);
        Assert.True(target.Redo()); Assert.Equal(2, target.Project.Clips.Count);
    }

    // 선택 없음과 잘못된 붙여넣기 시각은 프로젝트나 실행 취소 기록을 변경하지 않습니다.
    [Fact]
    public void EmptyAndInvalidOperationsDoNotMutateProject()
    {
        var editor = CreateVideo();
        var before = editor.Project;
        Assert.Null(editor.CopySelection([], []));
        var snapshot = editor.CopySelection([before.Clips[0].Id], [])!;
        Assert.Throws<ArgumentOutOfRangeException>(() => editor.PasteSelection(snapshot, TimeSpan.FromSeconds(-1)));
        Assert.Same(before, editor.Project);
        Assert.True(editor.Undo()); Assert.Empty(editor.Project.Clips);
    }

    // 컷·배속 검사에 사용할 유효한 영상 원본 하나를 만듭니다.
    private static VideoTimelineEditor CreateVideo()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 180)));
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(10), TimeSpan.Zero, 320, 180);
        return editor;
    }
}
