using System.Diagnostics;
using System.Text.Json;
using EzShot.Core.VideoEditing;
using EzShot.ImageEditing.ShareX.Rendering;
using EzShot.Infrastructure.VideoEditing;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class NativeVideoFrameBenchmarkTests
{
    private sealed record Measurement(string Engine, string Case, int Run, double FirstMilliseconds, double TotalMilliseconds, double CloseMilliseconds, int Frames);

    // 명시적 실행에서만 실제 제품 공급기의 첫 프레임·연속 프레임·종료 시간을 교차 측정합니다.
    [Fact]
    [Trait("Category", "NativeFrameBenchmark")]
    public async Task CompareActualFrameSuppliers()
    {
        if (Environment.GetEnvironmentVariable("EZSHOT_NATIVE_SOURCE_BENCHMARK") != "1") return;
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Build.props"))) directory = directory.Parent;
        string root = directory?.FullName ?? throw new DirectoryNotFoundException();
        string samples = Environment.GetEnvironmentVariable("EZSHOT_MEDIA_SAMPLES") ?? Path.Combine(root, "artifacts/migration/media-sampling-final/samples");
        string path = Path.Combine(samples, "seek-2160-h264.mp4");
        Assert.True(File.Exists(path), "4K 비교 원본이 없습니다.");
        var results = new List<Measurement>();
        var differences = new List<object>();
        foreach (bool effects in new[] { false, true })
        {
            var (project, paths) = Project(path, effects);
            string name = effects ? "4K 네 시계·효과 경계" : "4K 네 시계";
            for (int run = 0; run < 7; run++)
            {
                var values = new Dictionary<bool, List<byte[]>>();
                foreach (bool native in run % 2 == 0 ? new[] { false, true } : new[] { true, false })
                {
                    var measured = await Measure(root, project, paths, native, name, run);
                    results.Add(measured.Measurement); values[native] = measured.Pixels;
                }
                int max = 0; long sum = 0;
                for (int f = 0; f < values[false].Count; f++)
                {
                    byte[] old = values[false][f], current = values[true][f];
                    for (int i = 0; i < old.Length; i++)
                    {
                        int error = Math.Abs(old[i] - current[i]);
                        if (i % 4 == 3) Assert.Equal(old[i], current[i]);
                        else { max = Math.Max(max, error); sum += error; }
                    }
                }
                double mean = sum / (values[false].Count * values[false][0].Length / 4d * 3);
                differences.Add(new { Case = name, Run = run, MaximumRgb = max, MeanRgb = mean });
                Assert.True(max <= 3 && mean < 1, $"{name}, {run}: 픽셀 최대 {max}, 평균 {mean}");
            }
        }
        string output = Path.Combine(root, "artifacts/migration/raster-compat/native-source-benchmark.json");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { Measurements = results, Differences = differences }, new JsonSerializerOptions { WriteIndented = true }));
    }

    // 같은 프로젝트·출력 버퍼 크기·프레임 순서로 기존 공급기와 새 공급기를 독립 실행합니다.
    private static async Task<(Measurement Measurement, List<byte[]> Pixels)> Measure(string root, VideoTimelineProject project,
        Dictionary<Guid, string> paths, bool native, string name, int run)
    {
        var pixels = new List<byte[]>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var watch = Stopwatch.StartNew();
        double first = 0, total;
        var source = native ? new NativeVideoFrameSource(project, paths, 960, 540, ShareXSceneRenderer.RenderVideoEffectPixels, Reserve) : null;
        var reference = native ? null : new LegacyVideoCompositionFrameSource(Path.Combine(root, "third_party/ffmpeg/bin/ffmpeg.exe"), project, paths, 960, 540);
        try
        {
            for (int frame = 0; frame < 40; frame++)
            {
                var position = TimeSpan.FromMilliseconds(frame * 100);
                byte[] value = source is not null ? await source.RenderFrameAsync(position, timeout.Token) : await reference!.RenderFrameAsync(position, timeout.Token);
                if (frame == 0) first = watch.Elapsed.TotalMilliseconds;
                pixels.Add(value);
            }
            total = watch.Elapsed.TotalMilliseconds;
        }
        finally
        {
            watch.Restart(); source?.Dispose(); reference?.Dispose();
            await (source?.Completion ?? reference!.Completion).WaitAsync(TimeSpan.FromSeconds(20));
        }
        return (new(native ? "Rust" : "기존 FFmpeg 공급기", name, run, first, total, watch.Elapsed.TotalMilliseconds, pixels.Count), pixels);
    }

    // 전역 앱 캐시 없이 공급기만 비교하므로 예약의 호출 계약만 유지합니다.
    private static Task<IDisposable> Reserve(long bytes, CancellationToken token)
    { token.ThrowIfCancellationRequested(); Assert.True(bytes > 0); return Task.FromResult<IDisposable>(new Reservation()); }

    private sealed class Reservation : IDisposable
    {
        // 성능 검사의 독립 예약에는 전역 앱 상태가 없습니다.
        public void Dispose() { }
    }

    // 하나의 4K 원본을 서로 다른 네 시각으로 읽고 출력 전체를 채우는 프로젝트를 구성합니다.
    private static (VideoTimelineProject, Dictionary<Guid, string>) Project(string path, bool effects)
    {
        Guid asset = Guid.NewGuid();
        var tracks = Enumerable.Range(0, 4).Select(i => new VideoTimelineTrack(Guid.NewGuid(), "영상 " + i)).ToArray();
        var placements = Enumerable.Range(0, 4).Select(i => new VideoPlacement(Guid.NewGuid(), i % 2 * 1920, i / 2 * 1080, 1920, 1080)).ToArray();
        var clips = Enumerable.Range(0, 4).Select(i => new VideoTimelineClip(Guid.NewGuid(), asset, TimeSpan.FromSeconds(i * .2),
            TimeSpan.FromSeconds(i * .2 + 4), TrackId: tracks[i].Id, PlacementId: placements[i].Id)).ToArray();
        var effectTracks = Enumerable.Range(0, 3).Select(i => new VideoEffectTrack(Guid.NewGuid(), "효과 " + i)).ToArray();
        VideoEffect[] values = effects ? [
            new(Guid.NewGuid(), effectTracks[0].Id, VideoEffectKind.Rectangle, TimeSpan.Zero, TimeSpan.FromSeconds(4), 100, 100, 800, 500,
                new(StrokeColor: "#FFFF453A", FillColor: "#70338899", StrokeWidth: 10)),
            new(Guid.NewGuid(), effectTracks[1].Id, VideoEffectKind.Blur, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), 800, 400, 1200, 600,
                new(Strength: 24, Opacity: .6, EllipseMask: true)),
            new(Guid.NewGuid(), effectTracks[2].Id, VideoEffectKind.Text, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3.8), 1600, 1100, 900, 300,
                new(FontSize: 80, Text: "미리보기 비교", StrokeColor: "#FFFFFFFF")) ] : [];
        return (new(Guid.NewGuid(), 7, new(3840, 2160, 10), clips, TimeSpan.Zero, 80, tracks, placements, effects: values, effectTracks: effectTracks),
            new() { [asset] = path });
    }
}
