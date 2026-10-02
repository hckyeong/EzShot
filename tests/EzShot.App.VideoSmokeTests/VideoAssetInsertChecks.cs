using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

internal sealed partial class VideoSmokeApplication
{
    // 목록의 첫 드래그부터 기존 행 삽입·스냅·새 행·저장·단일 실행 취소를 검증합니다.
    private static async Task VideoAssetInsertChecksAsync(VideoEditorWindow window)
    {
        Program.Stage = "새 소스의 기존 트랙 삽입";
        var editor = Editor(window);
        var original = editor.Project;
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var previousSnap = timeline.SnapEnabled;
        var target = original.Clips[^1];
        var source = original.Clips[0];
        var duration = source.SourceOut - source.SourceIn;
        try
        {
            var rows = Get<VideoTimelineRows>(timeline, "_rows");
            var row = rows.FindTrack(target.TrackId);
            var bodyY = 28 + rows.Top(row) + 40;
            timeline.SnapEnabled = true;
            var end = editor.GetClipEnd(target.Id);
            var request = AssetInsertRequest(timeline, source.AssetId, duration, end.TotalSeconds + .04, bodyY);
            Check(request.TargetTrackId == target.TrackId && request.LayerIndex is null && request.Time == end,
                "목록에서 끌어온 소스가 기존 행의 클립 끝에 스냅되지 않았습니다.");
            Check(Get<Canvas>(timeline, "_visuals").Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>()
                .Count(rectangle => Math.Abs(rectangle.Opacity - .55) < .001) == 2,
                "기존 행에 삽입할 영상·오디오 안내가 표시되지 않았습니다.");
            await CaptureLayoutAsync(window);
            File.Copy(Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-editor-layout.png"),
                Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-track-insert-preview.png"), true);
            timeline.CancelInteraction();
            await ApplyTrackMoveRequestAsync(window, request);
            var added = editor.Project.Clips[^1];
            Check(added.AssetId == source.AssetId && added.TrackId == target.TrackId && editor.GetClipStart(added.Id) == end,
                "삽입 안내와 확정된 원본·트랙·시각이 다릅니다.");
            Check(editor.Project.Tracks.SequenceEqual(original.Tracks) && editor.Project.LayerOrder.SequenceEqual(original.LayerOrder)
                && editor.Project.Clips.Take(original.Clips.Count).SequenceEqual(original.Clips),
                "같은 행 삽입이 트랙을 추가하거나 기존 클립·레이어 순서를 바꿨습니다.");
            var saved = await new VideoProjectStore(Path.Combine(Program.Workspace, "current-project.json")).LoadAsync();
            Check(saved is not null && saved.Clips.SequenceEqual(editor.Project.Clips) && saved.Placements.SequenceEqual(editor.Project.Placements),
                "기존 트랙 삽입 결과가 자동 저장되지 않았습니다.");
            await ButtonEditAsync(window, "Undo_Click", original.Clips.Count);
            Check(editor.Project.Clips.SequenceEqual(original.Clips), "한 번의 실행 취소로 삽입 전 클립이 복원되지 않았습니다.");
            await ButtonEditAsync(window, "Redo_Click", original.Clips.Count + 1);
            Check(editor.Project.Clips[^1] == added, "다시 실행으로 기존 행 삽입이 복원되지 않았습니다.");
            await ButtonEditAsync(window, "Undo_Click", original.Clips.Count);

            timeline.SnapEnabled = false;
            request = AssetInsertRequest(timeline, source.AssetId, duration, 1, bodyY);
            Check(request.TargetTrackId == target.TrackId && request.Time == end, "겹치는 위치를 가장 가까운 빈 구간으로 안내하지 않았습니다.");
            request = AssetInsertRequest(timeline, source.AssetId, duration, 7.25, bodyY);
            Check(request.Time == TimeSpan.FromSeconds(7.25), "빈 시간에 삽입할 때 사용자가 둔 간격을 제거했습니다.");
            request = AssetInsertRequest(timeline, source.AssetId, duration, 0, 28 + rows.Top(row));
            Check(request.TargetTrackId is null && request.LayerIndex is not null, "행 경계의 드롭이 새 트랙 추가로 구분되지 않았습니다.");
            timeline.CancelInteraction();
            Check(Invoke(timeline, "CreateAssetInsertRequest") is null && editor.Project.Clips.SequenceEqual(original.Clips),
                "드래그 취소 뒤 삽입 요청 또는 원본 변경이 남았습니다.");
            Record("목록 소스의 기존 행 삽입·경계 스냅·비중첩·빈 간격·새 트랙·저장·취소", new { tracks = original.Tracks.Count, start = end.TotalSeconds });
        }
        finally
        {
            timeline.CancelInteraction();
            timeline.SnapEnabled = previousSnap;
            await InvokeTask(window, "SeekProgramAsync", original.Playhead);
            await InvokeTask(window, "SaveProjectAsync");
        }
    }

    // 실제 포인터를 움직이지 않고 목록 드래그의 좌표 판정과 요청 생성을 실행합니다.
    private static VideoTimelineRequest AssetInsertRequest(VideoTimelineControl timeline, Guid assetId, TimeSpan duration, double seconds, double contentY)
    {
        timeline.BeginAssetDrag(assetId, duration);
        var scroll = Get<ScrollViewer>(timeline, "_scroll");
        SetTrackMoveField(timeline, "_dragging", true);
        SetTrackMoveField(timeline, "_pointerPoint", new Point(140 + seconds * timeline.PixelsPerSecond - scroll.HorizontalOffset, contentY - scroll.VerticalOffset));
        Invoke(timeline, "UpdateDragTarget");
        return (VideoTimelineRequest)Invoke(timeline, "CreateAssetInsertRequest")!;
    }
}
