using EzShot.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Graphics;

internal sealed partial class VideoSmokeApplication
{
    // 숨김 창에서 패널 높이 교환·경계 제한·창 축소와 편집 상태 보존을 확인합니다.
    private static async Task PanelLayoutAsync(VideoEditorWindow window)
    {
        Program.Stage = "미리보기·타임라인 높이 조절";
        var root = Get<FrameworkElement>(window, "EditorRoot");
        var originalSize = window.AppWindow.ClientSize;
        var originalHeight = Get<double>(window, "_preferredTimelineHeight");
        var project = Editor(window).Project;
        var revision = Get<long>(window, "_revision");
        var selected = Get<Guid?>(window, "_selectedClip");
        var preview = Get<FrameworkElement>(window, "CompositionViewport");
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var row = Get<RowDefinition>(window, "TimelineRow");
        var divider = Get<Thumb>(window, "PanelDivider");
        var workspace = Get<Grid>(window, "LeftWorkspace");
        var scroll = Get<ScrollViewer>(window, "LeftWorkspaceScroll");
        var scale = root.XamlRoot.RasterizationScale;
        try
        {
            await ResizePanelWindowAsync(window, new SizeInt32((int)(1400 * scale), (int)(960 * scale)));
            var previewBefore = preview.ActualHeight;
            var timelineBefore = timeline.ActualHeight;
            Check(previewBefore > 240, "패널 조절 검사를 위한 미리보기 공간이 부족합니다.");
            var previewBottom = preview.TransformToVisual(workspace).TransformPoint(new(0, preview.ActualHeight)).Y;
            var dividerTop = divider.TransformToVisual(workspace).TransformPoint(new(0, 0)).Y;
            Check(dividerTop >= previewBottom && dividerTop - previewBottom < 8, "조절선이 미리보기 바로 아래에 있지 않습니다.");
            Check(divider.ActualHeight >= 16 && divider.ActualWidth >= preview.ActualWidth - 1, "조절선의 드래그 영역이 부족합니다.");

            // 같은 배치 주기 안의 여러 이동도 누락 없이 누적해야 합니다.
            Invoke(window, "PanelDivider_DragDelta", divider, new DragDeltaEventArgs(0, -40));
            Invoke(window, "PanelDivider_DragDelta", divider, new DragDeltaEventArgs(0, -60));
            root.UpdateLayout();
            Check(Math.Abs(timeline.ActualHeight - timelineBefore - 100) < 2 && Math.Abs(previewBefore - preview.ActualHeight - 100) < 2,
                "위로 드래그한 높이가 미리보기에서 타임라인으로 이동하지 않았습니다.");
            Check(scroll.ScrollableHeight < 2, "조절 중 불필요한 전체 스크롤이 생겼습니다.");
            Record("위로 100 DIP 높이 교환", new { previewBefore, previewAfter = preview.ActualHeight, timelineBefore, timelineAfter = timeline.ActualHeight });

            Invoke(window, "PanelDivider_DragDelta", divider, new DragDeltaEventArgs(0, 40));
            root.UpdateLayout();
            Check(Math.Abs(timeline.ActualHeight - timelineBefore - 60) < 2, "아래 드래그가 타임라인 높이를 줄이지 않았습니다.");
            Invoke(window, "PanelDivider_DragDelta", divider, new DragDeltaEventArgs(0, -10000));
            root.UpdateLayout();
            Check(Math.Abs(preview.ActualHeight - preview.MinHeight) < 2 && scroll.ScrollableHeight < 2, "최대 확장에서 미리보기 최소 높이 또는 화면 경계를 벗어났습니다.");
            var maximum = row.ActualHeight;
            Invoke(window, "PanelDivider_DragDelta", divider, new DragDeltaEventArgs(0, 20));
            root.UpdateLayout();
            Check(Math.Abs(row.ActualHeight - maximum + 20) < 2, "상한 도달 후 반대 방향 드래그가 즉시 적용되지 않았습니다.");
            Record("최대 확장과 반대 방향 이동", new { preview = preview.ActualHeight, timeline = timeline.ActualHeight });
            await CaptureLayoutAsync(window);
            File.Move(Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-editor-layout.png"),
                Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-panel-expanded.png"), true);

            await ResizePanelWindowAsync(window, new SizeInt32((int)(860 * scale), (int)(640 * scale)));
            Check(preview.ActualHeight >= preview.MinHeight - 1 && timeline.ActualHeight >= timeline.MinHeight - 1,
                "작은 창에서 미리보기 또는 타임라인이 최소 높이보다 작아졌습니다.");
            Check(row.ActualHeight <= row.MaxHeight + 1 && scroll.ScrollableHeight < 160, "창 축소 후 이전 확장 높이 때문에 과도한 스크롤이 남았습니다.");
            Record("작은 창 최소 영역 보존", new { preview = preview.ActualHeight, timeline = timeline.ActualHeight, scroll.ScrollableHeight });
            await ResizePanelWindowAsync(window, new SizeInt32((int)(1400 * scale), (int)(960 * scale)));
            Check(Math.Abs(row.ActualHeight - maximum + 20) < 2, "창을 다시 키웠을 때 사용자 높이가 복원되지 않았습니다.");
            Invoke(window, "PanelDivider_DragDelta", divider, new DragDeltaEventArgs(0, 10000));
            root.UpdateLayout();
            Check(Math.Abs(row.ActualHeight - row.MinHeight) < 2 && timeline.ActualHeight >= timeline.MinHeight - 1, "최소 타임라인 높이 제한이 적용되지 않았습니다.");
            Check(Editor(window).Project.Clips.SequenceEqual(project.Clips) && Editor(window).Project.Placements.SequenceEqual(project.Placements)
                && Editor(window).Project.Playhead == project.Playhead && Get<Guid?>(window, "_selectedClip") == selected,
                "창 맞춤 또는 패널 조절이 편집 내용·재생 위치·선택을 변경했습니다.");
            Check(!window.AppWindow.IsVisible, "패널 검사 창이 표시됐습니다.");
            CheckFocus();
            Record("최소 높이와 편집 상태 보존", new { timeline = timeline.ActualHeight, project.CompositionView, revision });
        }
        finally
        {
            await ResizePanelWindowAsync(window, originalSize);
            Invoke(window, "PanelDivider_DragDelta", divider, new DragDeltaEventArgs(0, row.Height.Value - originalHeight));
            root.UpdateLayout();
        }
    }

    // 창을 활성화하지 않고 클라이언트 크기 변경과 실제 XAML 배치를 기다립니다.
    private static async Task ResizePanelWindowAsync(VideoEditorWindow window, SizeInt32 size)
    {
        window.AppWindow.ResizeClient(size);
        await DispatcherTurnAsync();
        await DispatcherTurnAsync();
        var root = Get<FrameworkElement>(window, "EditorRoot");
        root.UpdateLayout();
        Invoke(window, "UpdateVideoLayout", false);
        root.UpdateLayout();
        CheckFocus();
    }
}
