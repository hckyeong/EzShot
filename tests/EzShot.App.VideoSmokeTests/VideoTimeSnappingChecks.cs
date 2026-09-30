using System.Reflection;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

internal sealed partial class VideoSmokeApplication
{
    // 실제 컨트롤에서 전체 시간축의 자르기 안내와 경계 스냅·분할·저장·복구를 검증합니다.
    private static async Task TimelineTimeSnappingAsync(VideoEditorWindow window)
    {
        Program.Stage = "재생 선과 자르기 시간 스냅";
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var original = Editor(window).Project;
        var selected = Get<Guid?>(window, "_selectedClip");
        var previousSnap = timeline.SnapEnabled;
        var previousRazor = timeline.RazorMode;
        try
        {
            foreach (var speed in new[] { 1, 1.37, 2 })
            foreach (var zoom in new[] { 20d, 80, 800 })
            {
                var project = new VideoTimelineProject(original.ProjectId, original.SchemaVersion, original.Settings with { PlaybackSpeed = speed },
                    original.Clips, TimeSpan.Zero, zoom, original.Tracks, original.Placements, original.CompositionView);
                timeline.SetProject(project, selected);
                timeline.SnapEnabled = true;
                var edges = project.Clips.SelectMany(clip => new[] { VideoTimelineLayout.GetClipStart(project, clip), VideoTimelineLayout.GetClipEnd(project, clip) }).Distinct().ToArray();
                foreach (var edge in edges)
                {
                    var raw = edge.TotalSeconds + (edge == edges.Max() ? -2 : 2) / zoom;
                    Check((TimeSpan)Invoke(timeline, "ResolveSeekTime", raw)! == edge, "클립의 원래 경계 틱에 스냅하지 않았습니다.");
                    timeline.SnapEnabled = false;
                    Check((TimeSpan)Invoke(timeline, "ResolveSeekTime", raw)! == TimeSpan.FromSeconds(raw), "스냅 해제 후 자유 탐색이 막혔습니다.");
                    timeline.SnapEnabled = true;
                }
            }
            Record("세 배속·세 확대율의 모든 클립 경계 스냅", new { combinations = 9, secondsGrid = false });
        }
        finally { timeline.SetProject(original, selected); }

        try
        {
            timeline.SnapEnabled = true;
            var head = TimeSpan.FromTicks(12345678);
            await InvokeTask(window, "SeekProgramAsync", head);
            timeline.RazorMode = true;
            var clip = VideoTimelineLayout.GetActiveClips(Editor(window).Project, head).Last();
            var raw = head.TotalSeconds + 4 / timeline.PixelsPerSecond;
            var request = (VideoTimelineRequest)Invoke(timeline, "ResolveRazorRequest", clip, raw)!;
            Check(request.Time == head && request.PreserveTime && request.Id == clip.Id, "자르기가 현재 재생 시각을 정확히 전달하지 않았습니다.");
            var scroll = Get<ScrollViewer>(timeline, "_scroll");
            var row = original.Tracks.Reverse().ToList().FindIndex(track => track.Id == clip.TrackId);
            typeof(VideoTimelineControl).GetField("_razorPoint", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(timeline,
                new Point(140 + raw * timeline.PixelsPerSecond - scroll.HorizontalOffset, 28 + Get<VideoTimelineRows>(timeline, "_rows").Top(row) + 20 - scroll.VerticalOffset));
            Invoke(timeline, "RefreshRazorPreview");
            var guide = Get<Microsoft.UI.Xaml.Shapes.Line>(timeline, "_cutGuide");
            Check(guide.Visibility == Visibility.Visible && Math.Abs(guide.X1 - 140 - head.TotalSeconds * timeline.PixelsPerSecond) < .001,
                "자르기 예정선이 재생 시각과 일치하지 않습니다.");
            TimelineRazorHover(timeline, raw, row, head);
            timeline.SnapEnabled = false;
            await CaptureLayoutAsync(window);
            var guideCapture = Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-editor-layout.png");
            if (File.Exists(guideCapture))
                File.Move(guideCapture, Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-cut-guide.png"), true);
            var free = (VideoTimelineRequest)Invoke(timeline, "ResolveRazorRequest", clip, raw)!;
            Check(!free.PreserveTime && free.Time == TimeSpan.FromSeconds(raw), "스냅 해제 후 자르기가 재생 선에 붙었습니다.");
            timeline.SnapEnabled = true;
            var outside = (VideoTimelineRequest)Invoke(timeline, "ResolveRazorRequest", clip, head.TotalSeconds + 12 / timeline.PixelsPerSecond)!;
            Check(!outside.PreserveTime, "흡착 범위 밖의 자르기가 재생 선에 붙었습니다.");
            timeline.SetPlayhead(TimeSpan.FromSeconds(3.2345678));
            Check((TimeSpan)Invoke(timeline, "ResolveSeekTime", 3.2445678)! == TimeSpan.FromSeconds(3.2445678), "재생 선이 자기 자신에 붙었습니다.");
            timeline.SetPlayhead(head);
            var count = Editor(window).Project.Clips.Count;
            Invoke(window, "Timeline_Requested", timeline, request);
            await UntilAsync(() => Editor(window).Project.Clips.Count == count + 1 && Get<long>(window, "_savedRevision") == Get<long>(window, "_revision") && Get<bool>(window, "_previewReady"), window);
            Check(Editor(window).GetClipEnd(clip.Id) == head, "실제 자른 경계가 현재 시각에서 프레임 반올림됐습니다.");
            await ButtonEditAsync(window, "Undo_Click", count);
            Check(Editor(window).Project.Clips.SequenceEqual(original.Clips), "스냅 분할 취소가 원래 클립을 복구하지 못했습니다.");
            timeline.RazorMode = false;
            Check(guide.Visibility == Visibility.Collapsed, "자르기 도구 종료 후 예정선이 남았습니다.");
            Record("재생 시각 분할·예정선·스냅 해제·범위·실행 취소", new { headTicks = head.Ticks, exactSplit = true });
        }
        finally
        {
            timeline.SnapEnabled = previousSnap;
            timeline.RazorMode = previousRazor;
            await InvokeTask(window, "SeekProgramAsync", original.Playhead);
        }
    }

    // 클릭하지 않은 포인터가 영상·오디오·여백을 지나도 전체 높이의 예정선을 유지하는지 확인합니다.
    private static void TimelineRazorHover(VideoTimelineControl timeline, double seconds, int row, TimeSpan head)
    {
        var scroll = Get<ScrollViewer>(timeline, "_scroll");
        var guide = Get<Microsoft.UI.Xaml.Shapes.Line>(timeline, "_cutGuide");
        var x = 140 + seconds * timeline.PixelsPerSecond - scroll.HorizontalOffset;
        foreach (var y in new[] { 12d, 28 + Get<VideoTimelineRows>(timeline, "_rows").Top(row) + 20 - scroll.VerticalOffset,
            28 + Get<VideoTimelineRows>(timeline, "_rows").Top(row) + 68 - scroll.VerticalOffset, 28 + Get<VideoTimelineRows>(timeline, "_rows").Top(row) + Get<VideoTimelineRows>(timeline, "_rows").RowHeight(row) - 3 - scroll.VerticalOffset })
        {
            Check(y >= 0 && y < scroll.ViewportHeight, "안내선 검사 위치가 표시 영역을 벗어났습니다.");
            Invoke(timeline, "UpdateRazorPointer", new Point(x, y));
            Check(guide.Visibility == Visibility.Visible && Math.Abs(guide.X1 - 140 - head.TotalSeconds * timeline.PixelsPerSecond) < .001,
                "눈금·영상·오디오·트랙 여백의 자르기 예정선 또는 재생 시각 스냅이 다릅니다.");
            Check(guide.Y1 == scroll.VerticalOffset + 28 && guide.Y2 == scroll.VerticalOffset + scroll.ViewportHeight,
                "자르기 예정선이 표시된 타임라인 전체 높이를 덮지 않습니다.");
        }
        var project = Get<VideoTimelineProject>(timeline, "_project");
        var emptyTime = VideoTimelineLayout.GetDuration(project).TotalSeconds + .5;
        var emptyX = 140 + emptyTime * timeline.PixelsPerSecond - scroll.HorizontalOffset;
        Check(emptyX < scroll.ViewportWidth, "빈 시간 검사 위치가 표시 영역을 벗어났습니다.");
        Invoke(timeline, "UpdateRazorPointer", new Point(emptyX, 60));
        Check(guide.Visibility == Visibility.Visible && Math.Abs(guide.X1 - emptyX - scroll.HorizontalOffset) < .001,
            "클립이 없는 시간의 자르기 예정선이 포인터를 따라오지 않습니다.");
        timeline.RazorMode = false;
        Check(guide.Visibility == Visibility.Collapsed, "선택 도구에서 자르기 예정선이 남았습니다.");
        timeline.RazorMode = true;
        Check(guide.Visibility == Visibility.Visible, "마우스를 움직이지 않고 자르기로 전환하면 예정선이 사라집니다.");
        foreach (var outside in new[] { new Point(139, 60), new Point(scroll.ViewportWidth, 60),
            new Point(x, -1), new Point(x, scroll.ViewportHeight) })
        {
            Invoke(timeline, "UpdateRazorPointer", outside);
            Check(guide.Visibility == Visibility.Collapsed, "헤더·스크롤바·바깥에서 자르기 예정선이 남았습니다.");
        }
        Invoke(timeline, "UpdateRazorPointer", new Point(x, 28 + Get<VideoTimelineRows>(timeline, "_rows").Top(row) + 20 - scroll.VerticalOffset));
        Check(ReferenceEquals(project, Get<VideoTimelineProject>(timeline, "_project")), "포인터 안내가 프로젝트를 변경했습니다.");
        Record("자르기 전체 영역 호버·빈 시간·전체 높이·도구 전환·이탈", new { clickRequired = false, projectUnchanged = true });
    }
}
