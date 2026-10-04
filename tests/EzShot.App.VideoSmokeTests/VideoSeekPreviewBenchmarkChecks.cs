using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoLibrary;

internal sealed partial class VideoSmokeApplication
{
    private sealed record SeekRenderEvent(string Kind, double Position, double Milliseconds, bool Optional);

    // 기준·변경 제품 DLL에 같은 입력을 주고 최신 비트맵 제출까지의 시간을 비교합니다.
    private static async Task SeekPreviewBenchmarkAsync()
    {
        var root = Program.Workspace;
        try
        {
            foreach (var height in new[] { 1080, 2160 })
            foreach (var layers in new[] { 1, 4 })
            foreach (var divisor in new[] { 1, 4 })
            {
                var width = height * 16 / 9;
                Program.Workspace = Path.Combine(root, $"{height}-{layers}-{divisor}");
                var library = new VideoLibraryStore(Path.Combine(Program.Workspace, "MediaLibrary"));
                await library.LoadAsync();
                var asset = await library.ImportRecordingAsync(new VideoAsset { VideoPath = Path.Combine(Program.Samples, $"seek-{height}.mkv"),
                    Duration = TimeSpan.FromSeconds(30), Width = width, Height = height, FrameRateNumerator = 30, Name = "탐색 비교 표본" });
                var window = await OpenAsync();
                try
                {
                    var tracks = Enumerable.Range(0, layers).Select(i => new VideoTimelineTrack(Guid.NewGuid(), $"검사 {i}")).ToArray();
                    var placements = tracks.Select(_ => new VideoPlacement(Guid.NewGuid(), 0, 0, width, height)).ToArray();
                    var clips = tracks.Select((track, i) => new VideoTimelineClip(Guid.NewGuid(), asset.Id, TimeSpan.Zero, asset.Duration,
                        TrackId: track.Id, PlacementId: placements[i].Id)).ToArray();
                    var project = new VideoTimelineProject(Guid.NewGuid(), 7, new(width, height, 30), clips, TimeSpan.Zero, 80, tracks, placements);
                    SetClipSpeedCheckField(window, "_editor", new VideoTimelineEditor(project));
                    SetClipSpeedCheckField(window, "_previewQualityDivisor", divisor);
                    SetClipSpeedCheckField(window, "_previewFrameRateLimit", 30);
                    Invoke(window, "RefreshEditor");
                    await InvokeTask(window, "RebuildProgramAsync");
                    await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
                    var coordinator = Get<object>(window, "_frameCoordinator");
                    var cache = Get<object>(window, "_previewFrameCache");
                    var plan = Get<VideoPreviewRenderPlan>(coordinator, "_plan");
                    var renderField = coordinator.GetType().GetField("_render", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    var original = (Func<TimeSpan, Memory<byte>, CancellationToken, Task>)renderField.GetValue(coordinator)!;
                    var events = new ConcurrentQueue<SeekRenderEvent>();
                    var clock = Stopwatch.StartNew();
                    Func<TimeSpan, Memory<byte>, CancellationToken, Task> measured = async (position, destination, token) =>
                    {
                        var optional = IsOptionalSeekRender(coordinator);
                        events.Enqueue(new("시작", position.TotalSeconds, clock.Elapsed.TotalMilliseconds, optional));
                        try
                        {
                            await original(position, destination, token);
                            events.Enqueue(new("완료", position.TotalSeconds, clock.Elapsed.TotalMilliseconds, optional));
                        }
                        catch (OperationCanceledException)
                        {
                            events.Enqueue(new("취소", position.TotalSeconds, clock.Elapsed.TotalMilliseconds, optional));
                            throw;
                        }
                    };
                    renderField.SetValue(coordinator, measured);
                    for (var iteration = 0; iteration < 10; iteration++)
                    {
                        Program.Stage = $"탐색 비교 {height}p {layers}개 1/{divisor} {iteration + 1}/10";
                        await ResetSeekBenchmarkCacheAsync(window, coordinator, cache, plan);
                        events.Clear();
                        var nativeSeeks = Volatile.Read(ref _seeks);
                        var target = TimeSpan.FromSeconds(17.1 + iteration / 30.0);
                        var single = Stopwatch.StartNew();
                        await InvokeTask(window, "SeekProgramAsync", target).WaitAsync(Timeout);
                        var singleMs = single.Elapsed.TotalMilliseconds;
                        Check(Get<long>(window, "_stillPresentedFrame") == plan.FrameIndex(target), "단일 탐색 표시가 다릅니다.");
                        var pixels = StillPixelHash(window);
                        var cached = Stopwatch.StartNew();
                        await InvokeTask(window, "SeekProgramAsync", target).WaitAsync(Timeout);
                        var cachedMs = cached.Elapsed.TotalMilliseconds;
                        Check(StillPixelHash(window) == pixels, "캐시 적중 픽셀이 달라졌습니다.");
                        Record("단일 탐색·캐시 적중", new { height, layers, divisor, iteration, singleMs, cachedMs,
                            steadyState = Program.SeekPreviewSteadyBenchmarkOnly,
                            nativeSeekEvents = Volatile.Read(ref _seeks) - nativeSeeks, events = events.ToArray() });
                        if (Program.SeekPreviewSteadyBenchmarkOnly) continue;

                        await ResetSeekBenchmarkCacheAsync(window, coordinator, cache, plan);
                        events.Clear();
                        nativeSeeks = Volatile.Read(ref _seeks);
                        var rapid = Stopwatch.StartNew();
                        var requests = new List<Task>();
                        double lastInput = 0;
                        foreach (var seconds in new[] { 2.1, 4.1, 6.1, 8.1, 10.1, 14.1, 16.1, 18.1, 20.1, 26.1 })
                        {
                            lastInput = rapid.Elapsed.TotalMilliseconds;
                            requests.Add(InvokeTask(window, "SeekProgramAsync", TimeSpan.FromSeconds(seconds)));
                            if (seconds != 26.1) await Task.Delay(30);
                        }
                        await Task.WhenAll(requests).WaitAsync(Timeout);
                        var finalMs = rapid.Elapsed.TotalMilliseconds - lastInput;
                        Check(Get<long>(window, "_stillPresentedFrame") == plan.FrameIndex(TimeSpan.FromSeconds(26.1)), "연속 탐색 표시가 다릅니다.");
                        Record("연속 탐색 최종 표시", new { height, layers, divisor, iteration, finalMs,
                            totalMs = rapid.Elapsed.TotalMilliseconds, nativeSeekEvents = Volatile.Read(ref _seeks) - nativeSeeks,
                            rendered = events.Count(e => e.Kind == "완료"), cancelled = events.Count(e => e.Kind == "취소"), events = events.ToArray() });
                    }
                    Check(!window.AppWindow.IsVisible, "측정 창이 표시됐습니다.");
                    CheckFocus();
                }
                finally { await CloseAsync(window); await VideoMemoryBudgetClosedChecksAsync(window); }
            }
        }
        finally { Program.Workspace = root; }
        Check(MediaErrors.Count == 0, "비교 측정 중 미디어 오류가 발생했습니다.");
    }

    // RAM을 비운 뒤 누적 시작 직후 또는 여섯 프레임 이상 진행한 조건을 나누어 탐색합니다.
    private static async Task ResetSeekBenchmarkCacheAsync(VideoEditorWindow window, object coordinator, object cache, VideoPreviewRenderPlan plan)
    {
        await InvokeTask(window, "SeekProgramAsync", TimeSpan.Zero).WaitAsync(Timeout);
        using (var pause = (IDisposable)CallExportCheck(coordinator, "AcquireInteractionPause")!)
        {
            await ((Task)CallExportCheck(coordinator, "WaitForInteractionPauseAsync", CancellationToken.None)!).WaitAsync(Timeout);
            CallExportCheck(cache, "Clear");
            CallExportCheck(cache, "ApplyPlan", plan);
            CallExportCheck(coordinator, "SetPosition", TimeSpan.Zero);
        }
        var watch = Stopwatch.StartNew();
        while (!IsOptionalSeekRender(coordinator, Program.SeekPreviewSteadyBenchmarkOnly ? 6 : 0))
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("비교할 누적 작업이 시작되지 않았습니다.");
            await Task.Delay(2);
        }
    }

    // 계측 콜백은 제품 잠금 안에서 실행 작업의 종류만 읽고 스케줄링을 변경하지 않습니다.
    private static bool IsOptionalSeekRender(object coordinator, long minimumFrame = 0)
    {
        var sync = Get<object>(coordinator, "_sync");
        lock (sync)
        {
            var active = Get<object?>(coordinator, "_active");
            return active is not null && (bool)active.GetType().GetField("Optional")!.GetValue(active)! &&
                ((VideoPreviewFrameKey)active.GetType().GetProperty("Key")!.GetValue(active)!).FrameIndex >= minimumFrame;
        }
    }
}
