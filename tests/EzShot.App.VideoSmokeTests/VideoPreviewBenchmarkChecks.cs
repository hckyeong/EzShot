using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Recording;
using EzShot.Infrastructure.VideoLibrary;

internal sealed partial class VideoSmokeApplication
{
    // 같은 원본과 별도 보관소로 두 위치의 최초 준비와 준비된 프레임 공급을 열 번 측정한다.
    private static async Task CpuPreviewBenchmarkAsync()
    {
        var root = Program.Workspace;
        var source = Path.Combine(Program.Samples, "capture.mkv");
        var audio = Path.Combine(Program.Samples, "capture.system.wav");
        var metadata = await new FfmpegMediaMetadataProbe(Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg", "ffmpeg.exe"))
            .ReadRecordingAsync(source, CancellationToken.None);
        var hasStill = typeof(VideoEditorWindow).GetField("_stillPresentedFrame", BindingFlags.Instance | BindingFlags.NonPublic) is not null;
        Record("시작·탐색 비교 측정 조건", new
        {
            source, sourceSha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source))),
            sourceWidth = metadata.Width, sourceHeight = metadata.Height, outputWidth = 1920, outputHeight = 1080,
            qualityDivisor = 1, frameRate = 30, iterations = 10, hasStill,
            sampleReuse = "기존 공통 표본을 각 반복의 새 시험 보관소로 복사하며 원본 픽셀은 변경하지 않음",
            coldScope = "빈 RAM·새 오디오 디스크 캐시에서 미리보기 준비 호출부터 네이티브 준비 플래그까지. 창 생성·원본 복사는 제외",
            warmScope = "두 버전 공통 프레임 임대 API의 RAM 적중 시간. 새 버전의 비트맵 제출 시간은 별도 항목",
            limitations = "1080p 출력 합성 측정이며 원본 해상도는 위 메타데이터 참조. OS 파일 캐시를 비우지 않음. 숨김 창으로 실제 모니터 표시 지연은 측정하지 않음. 네이티브 준비와 비트맵 제출은 서로 다른 완료 지점"
        });
        try
        {
            foreach (var middle in new[] { false, true })
            {
                var nativeTimes = new List<double>();
                var stillTimes = new List<double>();
                var warmTimes = new List<double>();
                var warmStillTimes = new List<double>();
                var position = middle ? metadata.Duration / 2 : TimeSpan.Zero;
                for (var iteration = 0; iteration < 10; iteration++)
                {
                    Program.Workspace = Path.Combine(root, $"{(middle ? "middle" : "zero")}-{iteration + 1:D2}");
                    Check(!Directory.Exists(Program.Workspace), "최초 준비 반복의 보관소가 이미 존재합니다.");
                    var library = new VideoLibraryStore(Path.Combine(Program.Workspace, "MediaLibrary"));
                    await library.LoadAsync();
                    var asset = await library.ImportRecordingAsync(new VideoAsset
                    {
                        Name = "동일 표본 시작 성능 검사", VideoPath = source, AudioPath = audio,
                        Width = metadata.Width, Height = metadata.Height, Duration = metadata.Duration,
                        FrameRateNumerator = metadata.FrameRate, FrameRateDenominator = 1,
                        AudioKind = VideoAudioKind.Sidecar, AudioOffset = TimeSpan.FromSeconds(.75)
                    });
                    var window = await OpenAsync();
                    try
                    {
                        Program.Stage = $"{(middle ? "중간" : "0초")} 최초 준비 {iteration + 1}/10";
                        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(1920, 1080, 30)));
                        editor.Insert(asset.Id, asset.Duration, TimeSpan.Zero, 1920, 1080);
                        editor.SetViewState(position, 80);
                        SetClipSpeedCheckField(window, "_editor", editor);
                        SetClipSpeedCheckField(window, "_previewQualityDivisor", 1);
                        SetClipSpeedCheckField(window, "_previewFrameRateLimit", 30);
                        Invoke(window, "RefreshEditor");
                        var cache = Get<object>(window, "_previewFrameCache");
                        var coldCount = (int)cache.GetType().GetProperty("Count")!.GetValue(cache)!;
                        Check(coldCount == 0, "최초 준비 전에 RAM 프레임이 있습니다.");
                        var diskBefore = BenchmarkCacheFiles();
                        Check(!diskBefore.Any(path => path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)), "최초 준비 전에 오디오 디스크 캐시가 있습니다.");
                        var watch = Stopwatch.StartNew();
                        var preparing = InvokeTask(window, "RebuildProgramAsync");
                        double? stillMs = null;
                        double? nativeMs = null;
                        while (nativeMs is null || hasStill && stillMs is null)
                        {
                            CheckFocus();
                            if (nativeMs is null && Get<bool>(window, "_previewReady")) nativeMs = watch.Elapsed.TotalMilliseconds;
                            if (hasStill && stillMs is null && Get<int>(window, "_stillPresentedPreviewVersion") == Get<int>(window, "_previewVersion") && Get<long>(window, "_stillPresentedFrame") >= 0)
                                stillMs = watch.Elapsed.TotalMilliseconds;
                            if (watch.Elapsed > TimeSpan.FromSeconds(45)) throw new TimeoutException($"{Program.Stage}: 네이티브={nativeMs}, 비트맵={stillMs}");
                            if (nativeMs is null || hasStill && stillMs is null) await Task.Delay(5);
                        }
                        await preparing;
                        nativeTimes.Add(nativeMs.Value);
                        if (stillMs is { } submitted) stillTimes.Add(submitted);
                        var coordinator = Get<object>(window, "_frameCoordinator");
                        using var pause = (IDisposable)CallExportCheck(coordinator, "AcquireInteractionPause")!;
                        await (Task)CallExportCheck(coordinator, "WaitForInteractionPauseAsync", CancellationToken.None)!;
                        using (await AcquireBenchmarkFrameAsync(coordinator, position)) { }
                        watch.Restart();
                        using (await AcquireBenchmarkFrameAsync(coordinator, position)) { }
                        var warmMs = watch.Elapsed.TotalMilliseconds;
                        warmTimes.Add(warmMs);
                        double? warmStillMs = null;
                        if (hasStill)
                        {
                            watch.Restart();
                            await InvokeTask(window, "RequestStillFrameAsync", position, CancellationToken.None);
                            warmStillMs = watch.Elapsed.TotalMilliseconds;
                            warmStillTimes.Add(warmStillMs.Value);
                        }
                        Record("동일 조건 반복 측정", new { iteration = iteration + 1, positionSeconds = position.TotalSeconds,
                            nativeReadyMilliseconds = nativeMs, stillSubmittedMilliseconds = stillMs,
                            warmCacheLeaseMilliseconds = warmMs, warmStillSubmittedMilliseconds = warmStillMs,
                            coldRamFrames = coldCount, diskCacheBefore = diskBefore, diskCacheAfter = BenchmarkCacheFiles(), visible = window.AppWindow.IsVisible });
                        Check(!window.AppWindow.IsVisible, "측정 중 창이 표시됐습니다.");
                    }
                    finally
                    {
                        await CloseAsync(window);
                        await Get<Task>(window, "_previewReleaseTask").WaitAsync(TimeSpan.FromSeconds(30));
                    }
                }
                RecordBenchmarkSummary("네이티브 준비", position, nativeTimes);
                RecordBenchmarkSummary("준비된 RAM 프레임 임대", position, warmTimes);
                if (hasStill)
                {
                    RecordBenchmarkSummary("최초 비트맵 제출", position, stillTimes);
                    RecordBenchmarkSummary("준비된 비트맵 제출", position, warmStillTimes);
                }
            }
        }
        finally { Program.Workspace = root; }
    }

    // 기존·새 제품 모두 존재하는 프레임 임대 요청을 반사 호출하고 해제 가능한 결과를 반환한다.
    private static async Task<IDisposable> AcquireBenchmarkFrameAsync(object coordinator, TimeSpan position)
    {
        var task = (Task)CallExportCheck(coordinator, "GetFrameAsync", position, CancellationToken.None)!;
        await task.WaitAsync(TimeSpan.FromSeconds(30));
        return (IDisposable)task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    // 시험 보관소 안의 디스크 캐시 파일 이름만 읽어 오디오 캐시 생성 여부를 기록한다.
    private static string[] BenchmarkCacheFiles()
    {
        var folder = Path.Combine(Program.Workspace, "Cache");
        return Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(folder, path)).Order().ToArray() : [];
    }

    // 열 번의 원시 측정과 중앙값·최근접 순위 95백분위·최댓값을 함께 보관한다.
    private static void RecordBenchmarkSummary(string metric, TimeSpan position, List<double> samples)
    {
        var sorted = samples.Order().ToArray();
        Record("시작·탐색 비교 요약", new { metric, positionSeconds = position.TotalSeconds, samples,
            medianMilliseconds = (sorted[4] + sorted[5]) / 2,
            p95Milliseconds = sorted[(int)Math.Ceiling(sorted.Length * .95) - 1], maxMilliseconds = sorted[^1] });
    }
}
