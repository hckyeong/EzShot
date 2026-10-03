using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

internal sealed partial class VideoSmokeApplication
{
    // 소스 추가·재열기 때 한 번 맞추고 일반 편집과 탐색에서는 수동 배율을 보존하는지 확인합니다.
    private static async Task TimelineFitAsync(VideoAsset[] assets)
    {
        var window = await OpenAsync();
        try
        {
            var timeline = Get<VideoTimelineControl>(window, "Timeline");
            var scroll = Get<ScrollViewer>(timeline, "_scroll");
            var changes = 0;
            timeline.ZoomChanged += (_, _) => changes++;
            await RequestAsync(window, "insert", assets[1].Id, TimeSpan.Zero, 1);
            await UntilAsync(() => TimelineFits(window) && !Get<bool>(timeline, "_fitToContentPending"), window);
            Check(changes == 1, "첫 소스 배치의 전체 맞춤이 중복 실행됐습니다.");
            Record("첫 소스 전체 맞춤 1회", new { changes, timeline.PixelsPerSecond, timeline.VisibleWidth });

            timeline.SetZoom(400);
            await UntilAsync(() => Get<double?>(timeline, "_pendingZoomOffset") is null && scroll.ScrollableWidth > 200, window);
            scroll.ChangeView(200, null, null, true);
            await UntilAsync(() => scroll.HorizontalOffset > 100, window);
            var before = changes;
            await SeekAsync(window, TimeSpan.FromSeconds(1));
            Invoke(window, "RefreshEditor");
            await DispatcherTurnAsync();
            Check(changes == before && timeline.PixelsPerSecond == 400, "선택·탐색·갱신이 수동 배율을 변경했습니다.");
            var playhead = Editor(window).Project.Playhead;
            await RequestAsync(window, "insert", assets[0].Id, Editor(window).Duration, 2);
            await UntilAsync(() => TimelineFits(window) && scroll.HorizontalOffset < .1, window);
            Check(changes == before + 1, "후속 소스 배치가 전체 맞춤을 여러 번 실행했습니다.");
            Check(Editor(window).Project.Playhead == playhead, "자동 맞춤이 현재 재생 위치를 변경했습니다.");
            Record("후속 소스 전체 맞춤·스크롤 초기화", new { changes = changes - before, timeline.PixelsPerSecond, scroll.HorizontalOffset, playhead });

            timeline.SetZoom(200);
            before = changes;
            await ResizePanelWindowAsync(window, new SizeInt32(1600, 1000));
            await Task.Delay(200);
            Invoke(window, "RefreshEditor");
            Check(changes == before && timeline.PixelsPerSecond == 200, "작업 후 레이아웃 갱신이 타임라인을 반복해서 맞췄습니다.");
            Invoke(window, "FitTimeline_Click", window, new RoutedEventArgs());
            await UntilAsync(() => TimelineFits(window) && scroll.HorizontalOffset < .1, window);
            Check(changes == before + 1, "전체 맞춤 버튼이 한 번만 적용되지 않았습니다.");
            Invoke(window, "SelectEffectTool", VideoEffectKind.Mosaic);
            await CaptureLayoutAsync(window);
            Invoke(window, "SelectEffectTool", (object?)null);
            timeline.SetZoom(300);
            await InvokeTask(window, "SaveProjectAsync");
            Record("일반 갱신 배율 보존·명시적인 전체 맞춤", new { preserved = true });
            CheckFocus();
        }
        finally { await CloseAsync(window); }

        window = await OpenAsync();
        try
        {
            await UntilAsync(() => TimelineFits(window), window);
            var timeline = Get<VideoTimelineControl>(window, "Timeline");
            Check(!Get<bool>(timeline, "_fitToContentPending"), "재열기 맞춤 예약이 소비되지 않았습니다.");
            timeline.SetZoom(220);
            Invoke(window, "RefreshEditor");
            await DispatcherTurnAsync();
            Check(timeline.PixelsPerSecond == 220, "재열기 자동 맞춤이 반복됐습니다.");
            Record("저장된 소스 재열기 시 한 번 맞춤", new { passed = true });
        }
        finally { await CloseAsync(window); }
    }

    // 현재 전체 길이가 실제 타임라인 표시 너비 안에 맞는지 확인합니다.
    private static bool TimelineFits(VideoEditorWindow window)
    {
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var expected = Math.Clamp((timeline.VisibleWidth - 35) / Math.Max(1, Editor(window).Duration.TotalSeconds), .05, 1600);
        return Math.Abs(timeline.PixelsPerSecond - expected) < .00001;
    }
}
