using System.Reflection;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

internal sealed partial class VideoSmokeApplication
{
    // 실제 드래그 좌표 판정과 편집 요청에서 트랙 이동·저장·취소가 일치하는지 확인합니다.
    private static async Task TimelineTrackMoveAsync(VideoEditorWindow window)
    {
        Program.Stage = "클립의 위아래 트랙 이동";
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var original = Editor(window).Project;
        var previousSnap = timeline.SnapEnabled;
        var clip = original.Clips[0];
        try
        {
            timeline.SnapEnabled = false;
            var targetTrack = original.Tracks[1];
            var targetRow = original.Tracks.Count - 1 - original.Tracks.ToList().IndexOf(targetTrack);
            var request = TrackMoveRequest(timeline, clip, 0, 28 + Get<VideoTimelineRows>(timeline, "_rows").Top(targetRow) + 50);
            Check(request.TargetTrackId == targetTrack.Id && request.TrackIndex is null,
                "트랙 몸통의 세로 드래그가 목적 트랙을 전달하지 않았습니다.");
            Check(request.Time == TimeSpan.FromSeconds(5), "목적 트랙의 기존 영상을 피해 빈 구간으로 안내하지 않았습니다.");
            timeline.CancelInteraction();
            await ApplyTrackMoveRequestAsync(window, request);
            Check(Editor(window).Project.Clips.Single(c => c.Id == clip.Id).TrackId == targetTrack.Id,
                "실제 편집 요청이 목적 트랙을 적용하지 않았습니다.");
            Check(Editor(window).Project.Tracks.Count == original.Tracks.Count - 1 &&
                Editor(window).Project.CanvasBounds == original.CanvasBounds, "이동 후 빈 트랙 정리 또는 캔버스 보존이 다릅니다.");
            var saved = await new VideoProjectStore(Path.Combine(Program.Workspace, "current-project.json")).LoadAsync();
            Check(saved is not null && saved.Clips.SequenceEqual(Editor(window).Project.Clips) &&
                saved.Tracks.SequenceEqual(Editor(window).Project.Tracks), "트랙 이동 결과가 저장되지 않았습니다.");
            await ButtonEditAsync(window, "Undo_Click", original.Clips.Count);
            Check(Editor(window).Project.Clips.SequenceEqual(original.Clips) && Editor(window).Project.Tracks.SequenceEqual(original.Tracks),
                "실행 취소로 트랙과 클립을 함께 복구하지 못했습니다.");
            await ButtonEditAsync(window, "Redo_Click", original.Clips.Count);
            Check(Editor(window).Project.Clips.Single(c => c.Id == clip.Id).TrackId == targetTrack.Id, "다시 실행이 목적 트랙을 복원하지 못했습니다.");
            await ButtonEditAsync(window, "Undo_Click", original.Clips.Count);
            Record("다른 트랙의 빈 구간 이동·저장·실행 취소·다시 실행", new { request.Time, targetTrack.Id });

            foreach (var boundary in new[] { 0, original.Tracks.Count })
            {
                request = TrackMoveRequest(timeline, clip, 0, 28 + Get<VideoTimelineRows>(timeline, "_rows").Top(boundary));
                Check(request.TargetTrackId is null && request.TrackIndex == original.Tracks.Count - boundary && request.Time == TimeSpan.Zero,
                    "위아래 새 트랙 위치가 잘못 계산됐습니다.");
                timeline.CancelInteraction();
                await ApplyTrackMoveRequestAsync(window, request, boundary == original.Tracks.Count);
                var expected = boundary == 0 ? Editor(window).Project.Tracks[^1] : Editor(window).Project.Tracks[0];
                Check(expected.Id == clip.TrackId && Editor(window).Project.Clips.Single(c => c.Id == clip.Id).Start == TimeSpan.Zero,
                    "단독 클립의 위아래 이동이 시간 또는 트랙 정체성을 바꿨습니다.");
                if (Editor(window).CanUndo && !Editor(window).Project.Tracks.SequenceEqual(original.Tracks))
                    await ButtonEditAsync(window, "Undo_Click", original.Clips.Count);
            }
            Record("맨 위·맨 아래 드롭과 단독 영상의 시각 유지", new { tracks = original.Tracks.Count });

            await RequestAsync(window, "split", clip.Id, TimeSpan.FromSeconds(2), original.Clips.Count + 1);
            var split = Editor(window).Project.Clips.Single(c => c.TrackId == clip.TrackId && c.Id != clip.Id);
            request = TrackMoveRequest(timeline, split, 0, 28 + Get<VideoTimelineRows>(timeline, "_rows").Top(1));
            Check(request.TrackIndex == original.Tracks.Count - 1 && request.TargetTrackId is null, "트랙 사이의 새 행 판정이 다릅니다.");
            timeline.CancelInteraction();
            await ApplyTrackMoveRequestAsync(window, request);
            var moved = Editor(window).Project.Clips.Single(c => c.Id == split.Id);
            Check(moved.TrackId != split.TrackId && moved.PlacementId != split.PlacementId,
                "분할 조각의 새 트랙 또는 독립 화면 객체를 생성하지 못했습니다.");
            Check(Editor(window).Project.Tracks.Count == original.Tracks.Count + 1 && Editor(window).Project.CanvasBounds == original.CanvasBounds,
                "분리 후 트랙 개수 또는 화면 크기가 다릅니다.");
            var loaded = (await new VideoProjectStore(Path.Combine(Program.Workspace, "current-project.json")).LoadAsync())!;
            Check(loaded.Placements.SequenceEqual(Editor(window).Project.Placements) && loaded.Clips.SequenceEqual(Editor(window).Project.Clips),
                "분할 이동의 독립 배치가 저장되지 않았습니다.");
            await ButtonEditAsync(window, "Undo_Click", original.Clips.Count + 1);
            await ButtonEditAsync(window, "Undo_Click", original.Clips.Count);
            Record("분할 조각의 새 트랙·독립 객체·저장 복원", new { independentPlacement = true });

            var beforeCancel = Editor(window).Project;
            _ = TrackMoveRequest(timeline, clip, 0, 28 + Get<VideoTimelineRows>(timeline, "_rows").Top(1));
            timeline.CancelInteraction();
            Check(Invoke(timeline, "CreateClipDragRequest") is null && ReferenceEquals(beforeCancel, Editor(window).Project),
                "드래그 취소가 이동 요청 또는 편집 변경을 남겼습니다.");
            Record("트랙 이동 취소의 원본 편집 보존", new { unchanged = true });
        }
        finally
        {
            timeline.CancelInteraction();
            timeline.SnapEnabled = previousSnap;
            await InvokeTask(window, "SeekProgramAsync", original.Playhead);
            await InvokeTask(window, "SaveProjectAsync");
        }
    }

    // 화면 스크롤을 반영한 포인터 좌표를 실제 목적지 판정과 요청 생성 경로에 전달합니다.
    private static VideoTimelineRequest TrackMoveRequest(VideoTimelineControl timeline, VideoTimelineClip clip, double seconds, double contentY)
    {
        var scroll = Get<ScrollViewer>(timeline, "_scroll");
        SetTrackMoveField(timeline, "_pressedClip", clip);
        SetTrackMoveField(timeline, "_operation", "move");
        SetTrackMoveField(timeline, "_dragging", true);
        SetTrackMoveField(timeline, "_grabOffset", 0d);
        SetTrackMoveField(timeline, "_pointerPoint", new Point(140 + seconds * timeline.PixelsPerSecond - scroll.HorizontalOffset, contentY - scroll.VerticalOffset));
        Invoke(timeline, "UpdateDragTarget");
        return (VideoTimelineRequest)Invoke(timeline, "CreateClipDragRequest")!;
    }

    // 전경 포인터 조작 없이 검사 대상 컨트롤의 드래그 상태를 설정합니다.
    private static void SetTrackMoveField(VideoTimelineControl timeline, string name, object value) =>
        typeof(VideoTimelineControl).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(timeline, value);

    // 실제 편집 이벤트가 저장과 미리보기까지 완료되는지 확인하고 무변경 요청도 구분합니다.
    private static async Task ApplyTrackMoveRequestAsync(VideoEditorWindow window, VideoTimelineRequest request, bool unchanged = false)
    {
        var revision = Get<long>(window, "_revision");
        Invoke(window, "Timeline_Requested", Get<VideoTimelineControl>(window, "Timeline"), request);
        if (unchanged) { Check(Get<long>(window, "_revision") == revision, "같은 행 이동이 불필요한 변경을 만들었습니다."); return; }
        await UntilAsync(() => Get<long>(window, "_revision") > revision &&
            Get<long>(window, "_savedRevision") == Get<long>(window, "_revision") && Get<bool>(window, "_previewReady"), window);
    }
}
