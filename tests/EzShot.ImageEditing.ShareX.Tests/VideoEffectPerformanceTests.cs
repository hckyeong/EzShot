using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using EzShot.Core.VideoEditing;
using EzShot.ImageEditing.ShareX.Rendering;
using EzShot.Infrastructure.VideoEditing;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class VideoEffectPerformanceTests
{
    private const int FrameCount = 30;
    private const long MemoryLimit = 1536L * 1024 * 1024;
    private sealed record Sample(int Width, int Height, string Case, int Count, string Region, double ResourceMilliseconds,
        double CachedResourceMilliseconds, long ResourcePrivateDelta, double FirstFrameMilliseconds, double TotalMilliseconds,
        double SteadyFramesPerSecond, long PeakWorkingSet, long PeakPrivateBytes, int Frames, string Status, string Error);

    // 명시적으로 요청한 경우에만 실제 공통 엔진의 제한된 성능 표본을 순차 측정합니다.
    [Fact]
    [Trait("Category", "VideoEffectPerformance")]
    public async Task MeasureCommonVideoEffectPipeline()
    {
        if (Environment.GetEnvironmentVariable("EZSHOT_VIDEO_EFFECT_BENCHMARK") != "1") return;
        var root = FindRoot();
        var directory = Path.Combine(root, "artifacts", "validation", "video-effect-performance");
        Directory.CreateDirectory(directory);
        var samples = new List<Sample>();
        foreach (var (width, height) in new[] { (1920, 1080), (3840, 2160) })
        {
            samples.Add(await Measure(root, width, height, "무효과", 0, "없음", null));
            foreach (var count in new[] { 1, 10, 50 })
                samples.Add(await Measure(root, width, height, "도형", count, "작은 영역", VideoEffectKind.Rectangle));
            foreach (var kind in new[] { VideoEffectKind.Blur, VideoEffectKind.Mosaic })
            foreach (var full in new[] { false, true })
            foreach (var count in new[] { 1, 4 })
                samples.Add(await Measure(root, width, height, kind == VideoEffectKind.Blur ? "흐림" : "모자이크", count,
                    full ? "전체 화면" : "작은 영역", kind));
            await SaveResults(directory, samples);
        }
        await SaveResults(directory, samples);
        Assert.DoesNotContain(samples, sample => sample.Status == "실행 오류");
    }

    // 영상과 같은 해상도의 움직이는 기준 화면 위에 동일한 활성 효과 그래프를 구성합니다.
    private static VideoTimelineProject CreateProject(int width, int height, int count, string region, VideoEffectKind? kind)
    {
        var effects = new List<VideoEffect>();
        var tracks = new List<VideoEffectTrack>();
        for (var index = 0; index < count; index++)
        {
            var track = new VideoEffectTrack(Guid.NewGuid(), $"효과 {index + 1}");
            tracks.Add(track);
            var full = region == "전체 화면";
            var ew = full ? width : width / 8d;
            var eh = full ? height : height / 8d;
            var x = full ? 0 : (index * 173 % (width - (int)ew));
            var y = full ? 0 : (index * 97 % (height - (int)eh));
            var style = new VideoEffectStyle(StrokeColor: $"#FF{64 + index % 128:X2}B0D0", FillColor: "#804488CC",
                StrokeWidth: 4, Strength: 16, FontSize: 28, Text: $"효과 {index + 1}");
            effects.Add(new(Guid.NewGuid(), track.Id, kind!.Value, TimeSpan.Zero, TimeSpan.FromSeconds(1), x, y, ew, eh, style));
        }
        return new(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(width, height), [], TimeSpan.Zero, 80,
            effects: effects, effectTracks: tracks, retainedCanvasBounds: new(0, 0, width, height));
    }

    // 정적 PNG 생성과 캐시 재사용을 분리한 뒤 30프레임의 첫 프레임·연속 합성·메모리를 관측합니다.
    private static async Task<Sample> Measure(string root, int width, int height, string name, int count, string region, VideoEffectKind? kind)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var project = CreateProject(width, height, count, region, kind);
        using var resources = new VideoEffectResources(ShareXSceneRenderer.WriteVideoEffectPng);
        using var host = Process.GetCurrentProcess();
        host.Refresh(); var before = host.PrivateMemorySize64;
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-filter_complex_threads", "1" };
        var graph = new StringBuilder($"testsrc2=s={width}x{height}:r=30:d=1,format=bgra[base];");
        var watch = Stopwatch.StartNew();
        var output = VideoEffectFilter.Append(graph, args, "base", project, 0, FrameCount, width, height, 30, 1, 0, resources);
        var resourceMilliseconds = watch.Elapsed.TotalMilliseconds;
        host.Refresh(); var delta = host.PrivateMemorySize64 - before;
        watch.Restart();
        VideoEffectFilter.Append(new StringBuilder(), [], "base", project, 0, FrameCount, width, height, 30, 1, 0, resources);
        var cachedMilliseconds = watch.Elapsed.TotalMilliseconds;
        graph.Append('[').Append(output).Append("]format=bgra[out]");
        args.AddRange(["-filter_complex", graph.ToString(), "-map", "[out]", "-frames:v", FrameCount.ToString(CultureInfo.InvariantCulture),
            "-threads", "1", "-f", "rawvideo", "pipe:1"]);
        var info = new ProcessStartInfo(Path.Combine(root, "third_party", "ffmpeg", "bin", "ffmpeg.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var argument in args) info.ArgumentList.Add(argument);
        watch.Restart();
        using var process = Process.Start(info)!;
        var errors = process.StandardError.ReadToEndAsync();
        var frameTimes = new List<double>();
        var reading = ReadFrames(process.StandardOutput.BaseStream, checked(width * height * 4), frameTimes, watch);
        var peakWorking = 0L; var peakPrivate = 0L; var status = "완료";
        while (!process.HasExited)
        {
            try
            {
                process.Refresh();
                peakWorking = Math.Max(peakWorking, process.WorkingSet64);
                peakPrivate = Math.Max(peakPrivate, process.PrivateMemorySize64);
            }
            catch (InvalidOperationException) when (process.HasExited) { break; }
            if (peakPrivate > MemoryLimit || watch.Elapsed > TimeSpan.FromSeconds(90))
            {
                status = peakPrivate > MemoryLimit ? "메모리 상한 중단" : "시간 상한 중단";
                process.Kill(true);
                break;
            }
            await Task.Delay(20);
        }
        await process.WaitForExitAsync();
        try { await reading; }
        catch (IOException) when (status != "완료") { }
        var elapsed = watch.Elapsed.TotalMilliseconds;
        var error = await errors;
        if (status == "완료" && (process.ExitCode != 0 || frameTimes.Count != FrameCount)) status = "실행 오류";
        var fps = frameTimes.Count > 1 ? (frameTimes.Count - 1) * 1000 / (frameTimes[^1] - frameTimes[0]) : 0;
        return new(width, height, name, count, region, resourceMilliseconds, cachedMilliseconds, delta,
            frameTimes.FirstOrDefault(), elapsed, fps, peakWorking, peakPrivate, frameTimes.Count, status, error);
    }

    // 프레임 전체를 보관하지 않고 고정 64 KiB 버퍼로 경계 도착 시각만 기록합니다.
    private static async Task ReadFrames(Stream stream, int frameBytes, List<double> times, Stopwatch watch)
    {
        var buffer = new byte[64 * 1024];
        var remaining = frameBytes;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining)));
            if (read == 0) return;
            remaining -= read;
            if (remaining != 0) continue;
            times.Add(watch.Elapsed.TotalMilliseconds);
            remaining = frameBytes;
        }
    }

    // 측정 조건과 무효과 대비 값을 기계 판독 JSON 및 한국어 표에 함께 보존합니다.
    private static async Task SaveResults(string directory, IReadOnlyList<Sample> samples)
    {
        var result = new { Timestamp = DateTimeOffset.Now, Runtime = RuntimeInformation.FrameworkDescription,
            OS = RuntimeInformation.OSDescription, ProcessorCount = Environment.ProcessorCount, FrameCount,
            FilterThreads = 1, MemoryLimitBytes = MemoryLimit, TimeoutSeconds = 90, Samples = samples,
            Scope = "실제 공통 ShareX 정적 PNG와 FFmpeg 필터의 30프레임 표본입니다. 출력은 BGRA 파이프로 소비하며 표시·인코딩·원본 디코딩은 제외합니다.",
            Notes = "연속 FPS는 첫 프레임 이후 29프레임 도착 간격입니다. 정적 자원 메모리 차이는 호스트 프로세스 측정이므로 런타임·네이티브 할당자 영향을 포함합니다. 작은 영역은 가로·세로 각각 화면의 1/8입니다. 메모리 중단 기준은 FFmpeg 사유 메모리 1.5 GiB를 관측하는 시점이며 OS 강제 상한이 아니므로 표본 사이에 초과할 수 있습니다. 첫 도형 생성에는 엔진 초기화 비용이 포함됩니다." };
        await File.WriteAllTextAsync(Path.Combine(directory, "results.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        var markdown = new StringBuilder("# 독립 효과 합성 성능 실측\n\n30프레임, FFmpeg 필터 스레드 1개, 출력 BGRA 스트리밍 소비. 화면 표시·인코딩·원본 디코딩은 제외했습니다. 작은 영역은 화면 가로·세로의 1/8입니다.\n\n정적 생성은 공통 ShareX PNG 생성과 그래프 구성, 재사용은 동일 자원 캐시 조회입니다. 연속 FPS는 첫 프레임 이후 도착 간격이며, 메모리는 FFmpeg를 20ms 간격으로 관측한 최고값입니다. 반복 1회 표본으로 환경 잡음이 포함됩니다.\n\n| 해상도 | 효과 | 개수 | 영역 | 정적 ms | 재사용 ms | 첫 프레임 ms | 연속 FPS | 무효과 대비 | 최고 사유 MiB | 프레임 | 상태 |\n|---|---|---:|---|---:|---:|---:|---:|---:|---:|---:|---|\n");
        foreach (var sample in samples)
        {
            var baseline = samples.First(item => item.Width == sample.Width && item.Count == 0).SteadyFramesPerSecond;
            markdown.AppendLine(FormattableString.Invariant($"| {sample.Width}×{sample.Height} | {sample.Case} | {sample.Count} | {sample.Region} | {sample.ResourceMilliseconds:F2} | {sample.CachedResourceMilliseconds:F2} | {sample.FirstFrameMilliseconds:F1} | {sample.SteadyFramesPerSecond:F2} | {(baseline > 0 ? sample.SteadyFramesPerSecond / baseline * 100 : 0):F1}% | {sample.PeakPrivateBytes / 1048576d:F1} | {sample.Frames} | {sample.Status} |"));
        }
        markdown.AppendLine("\nFFmpeg 사유 메모리 1.5 GiB 관측 또는 조건별 90초에서 중단합니다. OS 강제 상한이 아니므로 표본 사이에 순간 초과가 가능합니다. 첫 도형 생성에는 엔진 초기화 비용이 포함됩니다. 정적 생성 후 호스트 사유 메모리 변화량·총시간·작업 집합·오류 전문은 JSON에 보존했습니다.");
        await File.WriteAllTextAsync(Path.Combine(directory, "results.md"), markdown.ToString());
    }

    // 실행 위치와 무관하게 프로젝트의 번들 FFmpeg 경로를 찾습니다.
    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "third_party"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("프로젝트 루트를 찾지 못했습니다.");
    }
}
