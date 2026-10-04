using System.Diagnostics;
using System.Reflection;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using Microsoft.UI.Xaml;
using Windows.Media.Playback;

internal sealed partial class VideoSmokeApplication
{
    // 실제 재생기의 세대 전환과 정지 탐색 병합을 숨김 창에서 검증합니다.
    private static async Task SeekPreviewChecksAsync(VideoAsset[] assets)
    {
        var window = await OpenAsync();
        try
        {
            await RequestAsync(window, "insert", assets[0].Id, TimeSpan.Zero, 1);
            var native = Player(window).PlaybackSession.Position;
            var source = Get<object>(window, "_playbackSource");
            var version = Get<long>(source, "_version");
            var coordinator = Get<object>(window, "_frameCoordinator");
            var plan = Get<VideoPreviewRenderPlan>(coordinator, "_plan");
            Program.Stage = "정지 탐색 1000회 병합과 재생기 분리";
            Invoke(window, "Timeline_SeekInteractionChanged", Get<VideoTimelineControl>(window, "Timeline"), true);
            await ((Task)CallExportCheck(coordinator, "WaitForInteractionPauseAsync", CancellationToken.None)!).WaitAsync(Timeout);
            var cache = Get<object>(window, "_previewFrameCache");
            CallExportCheck(cache, "Clear");
            CallExportCheck(cache, "ApplyPlan", plan);
            var requests = Enumerable.Range(0, 1000).Select(i => InvokeTask(window, "SeekProgramAsync",
                TimeSpan.FromSeconds(.2 + (i % 101) * .03))).ToArray();
            await Task.WhenAll(requests).WaitAsync(Timeout);
            var position = Editor(window).Project.Playhead;
            Check(Get<long>(window, "_stillPresentedFrame") == plan.FrameIndex(position), "최신 정지 프레임이 표시되지 않았습니다.");
            Check(Player(window).PlaybackSession.Position == native && Get<long>(source, "_version") == version,
                "정지 탐색 중 네이티브 위치 또는 시작 세대가 변경됐습니다.");
            Check(Get<object?>(window, "_stillPending") is null && !Get<bool>(window, "_stillPumpRunning"), "병합 요청이 남았습니다.");
            Check(Get<int>(coordinator, "_interactionPauses") > 0, "드래그 종료 전에 누적 보류가 풀렸습니다.");
            var count = PreviewCacheCount(cache);
            Check(count == 1, "일괄 입력의 최종 프레임 외에 불필요한 렌더가 진행됐습니다.");
            await Task.Delay(180);
            Check(PreviewCacheCount(Get<object>(window, "_previewFrameCache")) == count, "탐색 드래그 중 누적 렌더가 진행됐습니다.");
            Record(Program.Stage, new { requests = requests.Length, position, native, sourceVersion = version, count });
            await CheckSeekCacheOvertakeAsync(window, coordinator, position);
            Invoke(window, "Timeline_SeekInteractionChanged", Get<VideoTimelineControl>(window, "Timeline"), false);
            await UntilAsync(() => Get<object?>(window, "_seekPrefetchPause") is null, window);
            Record("탐색 종료 후 누적 재개", new { held = false });

            for (var index = 0; index < 5; index++)
            {
                Program.Stage = "소리 포함 탐색 후 재생 전환 " + index;
                var start = TimeSpan.FromSeconds(.4 + index * .5);
                await InvokeTask(window, "SeekProgramAsync", start);
                Invoke(window, "Play_Click", window, new RoutedEventArgs());
                await UntilAsync(() => Player(window).PlaybackSession.PlaybackState == MediaPlaybackState.Playing &&
                    Player(window).PlaybackSession.Position > start + TimeSpan.FromMilliseconds(60), window);
                Check(Player(window).PlaybackSession.Position < start + TimeSpan.FromSeconds(1), "재생이 최종 탐색 위치에서 시작되지 않았습니다.");
                Check(Get<object?>(window, "_stoppedPlaybackPause") is null, "재생 공급 보류가 남았습니다.");
                Record(Program.Stage, new { requested = start, actual = Player(window).PlaybackSession.Position });
                Invoke(window, "Play_Click", window, new RoutedEventArgs());
                await InvokeTask(window, "WaitForLatestStillAsync", CancellationToken.None);
            }

            Program.Stage = "재생 전환 취소 뒤 최신 위치 유지";
            await InvokeTask(window, "SeekProgramAsync", TimeSpan.FromSeconds(1));
            Invoke(window, "Play_Click", window, new RoutedEventArgs());
            await InvokeTask(window, "SeekProgramAsync", TimeSpan.FromSeconds(3));
            await Task.Delay(150);
            Check(!Get<bool>(window, "_playRequested") && Player(window).PlaybackSession.PlaybackState != MediaPlaybackState.Playing &&
                Editor(window).Project.Playhead == TimeSpan.FromSeconds(3), "취소한 재생이 늦게 재개됐습니다.");
            Record(Program.Stage, new { preserved = true });

            await CheckEndOfTimelineStartupAsync(window);
            await CheckSourcePendingSeekAsync(window);
            await VideoPreviewStartupChecksAsync(window);
            await VideoPreviewQualityChecksAsync(window);
            await VideoPreviewFrameRateChecksAsync(window);
            await CheckVideoInteractionCacheAsync(window, Editor(window).Project);
            await CheckVideoInteractionCancelCyclesAsync(window);
            Invoke(window, "RefreshComposition");
            Check(Get<int>(window, "_compositionGuideIndex") > 0, "효과 조작 취소 뒤 캔버스 가이드가 숨겨진 채 남았습니다.");
            Record("조작 취소 뒤 캔버스 가이드 복원", new { visibleGuides = Get<int>(window, "_compositionGuideIndex") });
            Check(!window.AppWindow.IsVisible, "검사 창이 표시됐습니다.");
            CheckFocus();
        }
        finally { await CloseAsync(window); await VideoMemoryBudgetClosedChecksAsync(window); }
        for (var index = 0; index < 20; index++)
        {
            Program.Stage = "탐색 창 반복 열기·닫기 " + index;
            var repeated = await OpenAsync();
            try
            {
                await UntilAsync(() => Get<bool>(repeated, "_previewReady"), repeated);
                await InvokeTask(repeated, "SeekProgramAsync", TimeSpan.FromSeconds(.2 + index % 4));
                Invoke(repeated, "StartPreparedPlayback");
                await InvokeTask(repeated, "SeekProgramAsync", TimeSpan.FromSeconds(.3));
            }
            finally { await CloseAsync(repeated); await VideoMemoryBudgetClosedChecksAsync(repeated); }
        }
        Check(MediaErrors.Count == 0, "탐색 검사 중 네이티브 미디어 오류가 발생했습니다.");
    }

    // 완성 캐시 개수만 읽어 조작 중 누적 렌더 여부를 확인합니다.
    private static int PreviewCacheCount(object cache) => (int)cache.GetType().GetProperty("Count")!.GetValue(cache)!;

    // 이전 디코딩을 고정한 상태에서도 캐시 적중을 표시하고 늦은 완료가 화면을 덮지 않는지 검증합니다.
    private static async Task CheckSeekCacheOvertakeAsync(VideoEditorWindow window, object coordinator, TimeSpan cachedPosition)
    {
        var field = coordinator.GetType().GetField("_render", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var render = (Func<TimeSpan, Memory<byte>, CancellationToken, Task>)field.GetValue(coordinator)!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<TimeSpan, Memory<byte>, CancellationToken, Task> blocked = async (position, pixels, token) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            await render(position, pixels, token);
        };
        var expected = StillPixelHash(window);
        Task previous = Task.CompletedTask;
        field.SetValue(coordinator, blocked);
        try
        {
            previous = InvokeTask(window, "SeekProgramAsync", TimeSpan.FromSeconds(.7));
            await entered.Task.WaitAsync(Timeout);
            var cached = InvokeTask(window, "SeekProgramAsync", cachedPosition);
            Check(cached.IsCompletedSuccessfully && !previous.IsCompleted && StillPixelHash(window) == expected,
                "캐시 적중 표시가 이전 디코딩에 대기하거나 다른 프레임을 표시했습니다.");
            release.TrySetResult();
            await previous;
            Check(StillPixelHash(window) == expected && Editor(window).Project.Playhead == cachedPosition,
                "늦은 프레임 완료가 최신 화면 또는 요청 시각을 덮었습니다.");
            Record("진행 중 렌더 우회 캐시 표시와 오래된 결과 배제", new { immediate = true, latestPreserved = true });
        }
        finally { release.TrySetResult(); await previous; field.SetValue(coordinator, render); }
    }

}
