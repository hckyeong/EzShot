using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

internal sealed partial class VideoSmokeApplication
{
    // 실제 컨트롤의 접힘·펼침·음소거와 혼합 높이의 입력 좌표를 전경 조작 없이 검증합니다.
    private static void TimelineWaveformChecks(VideoEditorWindow window)
    {
        Program.Stage = "상세 파형과 가변 트랙 높이";
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var original = Editor(window).Project;
        var selected = Get<Guid?>(window, "_selectedClip");
        var hasAudio = timeline.AssetHasAudio;
        var waveform = timeline.WaveformSlice;
        var expanded = Get<HashSet<Guid>>(timeline, "_expandedAudioTracks");
        var originalExpanded = expanded.ToArray();
        var sample = original.Clips[0];
        var tracks = Enumerable.Range(0, 20).Select(index => new VideoTimelineTrack(Guid.NewGuid(), $"파형 검사 {index + 1}")).ToArray();
        var clips = tracks.Select(track => sample with { Id = Guid.NewGuid(), TrackId = track.Id, Start = TimeSpan.Zero }).ToArray();
        var project = new VideoTimelineProject(original.ProjectId, original.SchemaVersion, original.Settings,
            clips, TimeSpan.Zero, original.PixelsPerSecond, tracks, original.Placements, original.CompositionView);
        try
        {
            timeline.CancelInteraction();
            expanded.Clear();
            timeline.AssetHasAudio = _ => true;
            timeline.WaveformSlice = request => new(request, Enumerable.Repeat(new VideoWaveformBin(-.6f, .8f, .3f), request.Columns).ToArray());
            timeline.SetProject(project, null);
            Check(Get<VideoTimelineRows>(timeline, "_rows").Height == 20 * 84, "새 트랙이 기본 접힘 높이가 아닙니다.");
            Check(timeline.WaveformRequests.Count > 0 && timeline.WaveformRequests.All(request => !request.Detailed), "접힘 트랙이 상세 분석을 요청했습니다.");
            foreach (var track in tracks.Where((_, index) => index % 3 == 0)) timeline.ToggleTrackAudio(track.Id);
            var rows = Get<VideoTimelineRows>(timeline, "_rows");
            Check(rows.Height == 13 * 84 + 7 * 132, "혼합 트랙의 누적 높이가 올바르지 않습니다.");
            for (var row = 0; row < tracks.Length; row++)
            {
                var hit = ((VideoTimelineClip? Clip, double Start))Invoke(timeline, "HitClip", .5, 28 + rows.Top(row) + 20)!;
                Check(hit.Clip?.TrackId == tracks[tracks.Length - 1 - row].Id, "가변 트랙의 클릭 판정이 표시 행과 다릅니다.");
                var scroll = Get<ScrollViewer>(timeline, "_scroll");
                SetTrackMoveField(timeline, "_pointerPoint", new Windows.Foundation.Point(160, 28 + rows.Top(row) + 20 - scroll.VerticalOffset));
                Invoke(timeline, "UpdateMoveTrackTarget");
                Check(Get<Guid?>(timeline, "_moveTargetTrackId") == tracks[tracks.Length - 1 - row].Id, "가변 행의 이동 목적 트랙이 다릅니다.");
            }
            Record("스무 혼합 높이 트랙의 기본 접힘·펼침·클릭·이동 좌표", new { rows.Height, count = tracks.Length });

            var muted = new VideoTimelineProject(project.ProjectId, project.SchemaVersion, project.Settings, project.Clips,
                project.Playhead, project.PixelsPerSecond, tracks.Select(track => track with { IsMuted = true }).ToArray(), project.Placements, project.CompositionView);
            timeline.SetProject(muted, null);
            var visuals = Get<Canvas>(timeline, "_visuals");
            Check(timeline.WaveformRequests.Count == 0, "음소거 트랙에서 파형 생성 요청이 발생했습니다.");
            Check(!visuals.Children.OfType<Microsoft.UI.Xaml.Shapes.Path>().Any(), "음소거 트랙에 진폭 파형이 남았습니다.");
            Check(visuals.Children.OfType<Line>().Any(line => line.Y1 == line.Y2 && line.X1 != line.X2), "음소거 수평선이 표시되지 않았습니다.");
            timeline.SetProject(project, null);
            Check(timeline.WaveformRequests.Count > 0 && visuals.Children.OfType<Microsoft.UI.Xaml.Shapes.Path>().Any(), "음소거 해제 후 파형이 즉시 복원되지 않았습니다.");
            Check(project.Clips.SequenceEqual(muted.Clips), "음소거가 오디오 클립을 변경했습니다.");
            Record("접힘·펼침 음소거 수평선과 요청 차단·즉시 복원", new { requests = timeline.WaveformRequests.Count });

            expanded.Clear();
            timeline.AssetHasAudio = _ => false;
            timeline.SetProject(project, null);
            timeline.ToggleTrackAudio(tracks[^1].Id);
            Check(Get<VideoTimelineRows>(timeline, "_rows").Height == 20 * 84 && timeline.WaveformRequests.Count == 0,
                "오디오 없는 트랙의 펼침 또는 분석 요청이 활성화됐습니다.");
            Record("오디오 없는 트랙의 펼침 비활성", new { requests = 0 });
        }
        finally
        {
            timeline.CancelInteraction();
            timeline.AssetHasAudio = hasAudio;
            timeline.WaveformSlice = waveform;
            expanded.Clear();
            expanded.UnionWith(originalExpanded);
            timeline.SetProject(original, selected);
        }
    }
}
