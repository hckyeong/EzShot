using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;

internal sealed partial class VideoSmokeApplication
{
    // 실제 프레임 공급자의 캐시가 편집본에서 표시되고 원본 탭에서는 섞이지 않는지 확인합니다.
    private static async Task VerifyLiveCacheIndicatorAsync(VideoEditorWindow window, bool showingSource, int divisor)
    {
        Invoke(window, "UpdatePreviewCacheIndicator", true);
        await Get<Task>(window, "_cacheIndicatorUpdateTask");
        Invoke(window, "UpdatePreviewCacheIndicator", true);
        await Get<Task>(window, "_cacheIndicatorUpdateTask");
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var ranges = Get<IReadOnlyList<VideoPreviewCachedRange>>(timeline, "_cachedRanges");
        Check(showingSource ? ranges.Count == 0 : ranges.Count > 0, "현재 미리보기의 실제 캐시와 녹색 구간 표시가 연결되지 않았습니다.");
        Record("실제 프레임 캐시 표시 연결", new { showingSource, divisor, ranges });
    }

    // 숨김 시간축에서 구멍·배율·스크롤·요소 재사용과 표시 초기화를 검증합니다.
    private static async Task VideoCacheIndicatorChecksAsync(VideoEditorWindow window)
    {
        Program.Stage = "시간축 녹색 캐시 구간";
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var timer = Get<DispatcherQueueTimer>(window, "_previewTimer");
        var scroll = Get<ScrollViewer>(timeline, "_scroll");
        var zoom = timeline.PixelsPerSecond;
        var horizontal = scroll.HorizontalOffset;
        var vertical = scroll.VerticalOffset;
        timer.Stop();
        try
        {
            timeline.SetZoom(1600, 0);
            Get<FrameworkElement>(window, "EditorRoot").UpdateLayout();
            await DispatcherTurnAsync();
            scroll.ChangeView(0, 0, null, true);
            await DispatcherTurnAsync();
            VideoPreviewCachedRange[] ranges = [new(TimeSpan.Zero, TimeSpan.FromSeconds(.1)),
                new(TimeSpan.FromSeconds(.2), TimeSpan.FromSeconds(.3))];
            var visuals = Get<Canvas>(timeline, "_visuals").Children.ToArray();
            timeline.SetCachedFrames(ranges);
            var bars = Get<List<Rectangle>>(timeline, "_cacheBars");
            var visible = bars.Where(b => b.Visibility == Visibility.Visible).ToArray();
            Check(visible.Length == 2 && Math.Abs(visible[0].Width - 160) < .01 &&
                Math.Abs(Canvas.GetLeft(visible[1]) - Canvas.GetLeft(visible[0]) - 320) < .01,
                "준비되지 않은 프레임 구멍 또는 확대된 시간 범위가 잘못 표시됐습니다.");
            timeline.SetCachedFrames([new(TimeSpan.Zero, TimeSpan.FromSeconds(.15)), ranges[1]]);
            Check(ReferenceEquals(visible[0], bars[0]) && visuals.SequenceEqual(Get<Canvas>(timeline, "_visuals").Children),
                "캐시 갱신이 기존 클립·파형 또는 표시 사각형을 다시 생성했습니다.");
            Check(!Get<Canvas>(timeline, "_cacheOverlay").IsHitTestVisible && visible.All(b => b.Height == 3),
                "캐시 표시가 입력을 가리거나 얇은 높이를 벗어났습니다.");
            scroll.ChangeView(100, Math.Min(30, scroll.ScrollableHeight), null, true);
            await DispatcherTurnAsync();
            Invoke(timeline, "RenderCachedFrames");
            Check(Math.Abs(Canvas.GetLeft(bars[0]) - (scroll.HorizontalOffset + 140)) < .01 &&
                Math.Abs(Canvas.GetTop(bars[0]) - (scroll.VerticalOffset + 25)) < .01,
                "가로·세로 스크롤 후 캐시 구간이 고정 눈금과 어긋났습니다.");
            timeline.SetZoom(800, 0);
            Get<FrameworkElement>(window, "EditorRoot").UpdateLayout();
            await DispatcherTurnAsync();
            scroll.ChangeView(0, 0, null, true);
            await DispatcherTurnAsync();
            Invoke(timeline, "RenderCachedFrames");
            Check(Math.Abs(bars[0].Width - 120) < .01, "배율 변경이 녹색 구간의 폭에 반영되지 않았습니다.");
            timeline.SetCachedFrames([]);
            Check(bars.All(b => b.Visibility == Visibility.Collapsed), "비운 캐시의 녹색 구간이 남아 있습니다.");
            Invoke(window, "UpdatePreviewCacheIndicator", true);
            Invoke(window, "ResetPreviewCacheIndicator");
            Check(Get<IReadOnlyList<VideoPreviewCachedRange>>(timeline, "_cachedRanges").Count == 0,
                "미리보기 재구성 전 이전 캐시 표시가 지워지지 않았습니다.");
            Invoke(window, "UpdatePreviewCacheIndicator", true);
            await Get<Task>(window, "_cacheIndicatorUpdateTask");
            await CaptureLayoutAsync(window);
            File.Copy(Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-editor-layout.png"),
                Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-cache-indicator.png"), true);
            Record("시간축 녹색 캐시 구간", new { barHeight = 3, zoomAndScrollAligned = true, clipVisualsReused = true, cleared = true });
        }
        finally
        {
            timeline.SetZoom(zoom, 0);
            Get<FrameworkElement>(window, "EditorRoot").UpdateLayout();
            await DispatcherTurnAsync();
            scroll.ChangeView(horizontal, vertical, null, true);
            Invoke(window, "ResetPreviewCacheIndicator");
            Invoke(window, "UpdatePreviewCacheIndicator", true);
            timer.Start();
        }
    }
}
