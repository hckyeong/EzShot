using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoTrackMoveTests
{
    // 다른 트랙 이동은 원본·화면 위치를 보존하고 빈 트랙 정리까지 한 번의 이력으로 복원한다.
    [Fact]
    public void MoveBetweenTracksPreservesClipAndPlacementWithUndoRedo()
    {
        var editor = CreateEditor();
        var before = editor.Project;
        var clip = before.Clips[0];
        var target = before.Tracks[1];
        Assert.True(editor.Move(clip.Id, TimeSpan.FromSeconds(5), target.Id));
        var moved = editor.Project.Clips.Single(c => c.Id == clip.Id);
        Assert.Equal(clip with { TrackId = target.Id, Start = TimeSpan.FromSeconds(5) }, moved);
        Assert.Single(editor.Project.Tracks);
        Assert.Equal(before.Placements, editor.Project.Placements);
        Assert.Equal(before.CanvasBounds, editor.Project.CanvasBounds);
        Assert.True(editor.Project.Tracks.Single().IsMuted);
        Assert.True(editor.Undo());
        Assert.Equal(before.Clips, editor.Project.Clips);
        Assert.Equal(before.Tracks, editor.Project.Tracks);
        Assert.True(editor.Redo());
        Assert.Equal(moved, editor.Project.Clips.Single(c => c.Id == clip.Id));
    }

    // 분할 조각을 다른 트랙으로 옮기면 같은 화면 좌표를 가진 독립 배치로 분리한다.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SplitPieceGetsIndependentPlacementWhenChangingTrack(bool newTrack)
    {
        var editor = CreateEditor();
        var clip = editor.Project.Clips[0];
        editor.Split(TimeSpan.FromSeconds(2), clip.Id);
        var before = editor.Project;
        var piece = before.Clips.Single(c => c.TrackId == clip.TrackId && c.Id != clip.Id);
        if (newTrack) Assert.True(editor.MoveToNewTrack(piece.Id, TimeSpan.Zero, before.Tracks.Count));
        else Assert.True(editor.Move(piece.Id, TimeSpan.FromSeconds(5), before.Tracks[1].Id));
        var moved = editor.Project.Clips.Single(c => c.Id == piece.Id);
        Assert.NotEqual(piece.PlacementId, moved.PlacementId);
        Assert.Equal(before.Placements.Single(p => p.Id == piece.PlacementId) with { Id = moved.PlacementId },
            editor.Project.Placements.Single(p => p.Id == moved.PlacementId));
        Assert.Equal(clip.PlacementId, editor.Project.Clips.Single(c => c.Id == clip.Id).PlacementId);
        Assert.Equal(before.CanvasBounds, editor.Project.CanvasBounds);
        Assert.Equal(piece.SourceIn, moved.SourceIn);
        Assert.Equal(piece.SourceOut, moved.SourceOut);
        Assert.Equal(newTrack ? 3 : 2, editor.Project.Tracks.Count);
        Assert.True(editor.Undo());
        Assert.Equal(before.Clips, editor.Project.Clips);
        Assert.Equal(before.Placements, editor.Project.Placements);
        Assert.Equal(before.Tracks, editor.Project.Tracks);
    }

    // 단독 클립을 위아래 새 행으로 끌면 시간 변경 없이 기존 트랙의 순서와 음소거를 보존한다.
    [Theory]
    [InlineData(0, 2, 1)]
    [InlineData(1, 0, 0)]
    public void SingleClipCanMoveAboveAndBelowOtherTracks(int clipIndex, int boundary, int resultIndex)
    {
        var editor = CreateEditor();
        var before = editor.Project;
        var clip = before.Clips[clipIndex];
        var track = before.Tracks.Single(t => t.Id == clip.TrackId);
        Assert.True(editor.MoveToNewTrack(clip.Id, TimeSpan.Zero, boundary));
        Assert.Equal(track, editor.Project.Tracks[resultIndex]);
        Assert.Equal(before.Clips, editor.Project.Clips);
        Assert.Equal(before.Placements, editor.Project.Placements);
        Assert.Equal(2, editor.Project.Tracks.Count);
    }

    // 없는 트랙과 겹치는 이동을 이력이나 화면 배치 변경 전에 거부한다.
    [Fact]
    public void InvalidDestinationAndOverlapDoNotChangeProjectOrHistory()
    {
        var editor = CreateEditor();
        var before = editor.Project;
        var clip = before.Clips[0];
        Assert.Throws<ArgumentException>(() => editor.Move(clip.Id, TimeSpan.Zero, before.Tracks[1].Id));
        Assert.Throws<ArgumentException>(() => editor.Move(clip.Id, TimeSpan.Zero, Guid.NewGuid()));
        Assert.Throws<ArgumentOutOfRangeException>(() => editor.MoveToNewTrack(clip.Id, TimeSpan.Zero, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => editor.MoveToNewTrack(clip.Id, TimeSpan.Zero, 3));
        Assert.Same(before, editor.Project);
        Assert.False(editor.CanUndo);
        Assert.False(editor.CanRedo);
    }

    // 같은 행·같은 경계의 이동은 빈 트랙이나 불필요한 실행 취소를 만들지 않는다.
    [Fact]
    public void SamePositionIsNoOpAndLegacyMoveRemainsOnSameTrack()
    {
        var editor = CreateEditor();
        var clip = editor.Project.Clips[0];
        Assert.False(editor.Move(clip.Id, TimeSpan.Zero, clip.TrackId));
        Assert.False(editor.MoveToNewTrack(clip.Id, TimeSpan.Zero, 0));
        Assert.False(editor.MoveToNewTrack(clip.Id, TimeSpan.Zero, 1));
        Assert.False(editor.CanUndo);
        Assert.True(editor.Move(clip.Id, TimeSpan.FromSeconds(2)));
        Assert.Equal(clip.TrackId, editor.Project.Clips[0].TrackId);
        Assert.Equal(2, editor.Project.Tracks.Count);
    }

    // 비정수 배속에서도 세로 이동만 하면 기존 원본 시각과 길이를 유지한다.
    [Fact]
    public void VerticalMovePreservesRawTimeAtFractionalSpeed()
    {
        var editor = CreateEditor();
        var clip = editor.Project.Clips[0];
        editor.Move(clip.Id, TimeSpan.FromSeconds(1));
        editor.SetSettings(editor.Project.Settings with { PlaybackSpeed = 1.37 });
        var before = editor.Project.Clips[0];
        Assert.True(editor.MoveToNewTrack(clip.Id, editor.GetClipStart(clip.Id), 2));
        Assert.Equal(before, editor.Project.Clips[0]);
    }

    // 크기와 위치가 다른 두 원본을 같은 시각에 배치하고 검증용 이력을 비운다.
    private static VideoTimelineEditor CreateEditor()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(4), TimeSpan.Zero, 640, 360, -100, 0);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.Zero, 320, 240, 540, 20);
        editor.SetTrackMuted(editor.Project.Tracks[1].Id, true);
        return new VideoTimelineEditor(editor.Project);
    }
}
