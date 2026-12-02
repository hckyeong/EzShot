using EzShot.Infrastructure.Tests.Reference;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeCompositionExportBenchmarkTests
{
    private sealed record Measurement(string Engine, int Run, double Milliseconds, long Bytes);

    // 명시적으로 요청한 때만 같은 4개 소스 합성의 실제 저장·완료 확인·정리 시간을 교차 측정합니다.
    [Fact]
    [Trait("Category", "NativeExportBenchmark")]
    public async Task CompareActualCompositionExport()
    {
        if (Environment.GetEnvironmentVariable("EZSHOT_NATIVE_EXPORT_BENCHMARK") != "1") return;
        bool gif = Environment.GetEnvironmentVariable("EZSHOT_NATIVE_EXPORT_FORMAT") == "gif";
        string extension = gif ? ".gif" : ".mp4";
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "EzShot.sln"))) directory = directory.Parent;
        string root = directory?.FullName ?? throw new DirectoryNotFoundException();
        string source = Path.Combine(root, "artifacts/migration/media-sampling-final/samples/seek-1080-h264.mp4");
        var info = await NativeVideoReader.ProbeAsync(source);
        var asset = new VideoAsset { Name = "1080p 비교 원본", VideoPath = source, Width = (int)info.Width, Height = (int)info.Height,
            FrameRateNumerator = (int)info.FrameRateNumerator, FrameRateDenominator = (int)info.FrameRateDenominator,
            Duration = TimeSpan.FromTicks(info.DurationTicks) };
        var tracks = Enumerable.Range(0, 4).Select(i => new VideoTimelineTrack(Guid.NewGuid(), "영상 " + i)).ToArray();
        var placements = Enumerable.Range(0, 4).Select(i => new VideoPlacement(Guid.NewGuid(), i % 2 * 960, i / 2 * 540, 960, 540)).ToArray();
        var clips = Enumerable.Range(0, 4).Select(i => new VideoTimelineClip(Guid.NewGuid(), asset.Id, TimeSpan.FromSeconds(i * .2),
            TimeSpan.FromSeconds(i * .2 + 2), TrackId: tracks[i].Id, PlacementId: placements[i].Id)).ToArray();
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(1920, 1080, 30),
            clips, TimeSpan.Zero, 80, tracks, placements);
        var assets = new Dictionary<Guid, VideoAsset> { [asset.Id] = asset };
        var output = Path.Combine(root, "artifacts/migration/composition-export"); Directory.CreateDirectory(output);
        var folder = Path.Combine(output, "run-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        var ffmpeg = Path.Combine(root, "third_party/ffmpeg/bin/ffmpeg.exe");
        var service = new VideoTimelineMediaService(Path.Combine(folder, "없는-ffmpeg.exe"), Path.Combine(folder, "cache"));
        var measurements = new List<Measurement>();
        try
        {
            for (int run = 0; run < 4; run++)
                foreach (bool native in run % 2 == 0 ? new[] { true, false } : new[] { false, true })
                {
                    var path = Path.Combine(folder, (native ? "rust" : "reference") + extension);
                    var watch = Stopwatch.StartNew();
                    if (native) await service.ExportAsync(project, assets, path,
                        new() { VideoBitrate = 8_000_000, Format = gif ? VideoTimelineExportFormat.Gif : VideoTimelineExportFormat.Mp4 });
                    else await Reference(ffmpeg, folder, project, assets, path, gif);
                    watch.Stop();
                    measurements.Add(new(native ? "Rust" : "기존 FFmpeg", run, watch.Elapsed.TotalMilliseconds, new FileInfo(path).Length));
                }
            // 측정 밖에서 두 출력의 같은 중간 프레임을 독립 디코더로 비교합니다.
            var decoded = new List<byte[]>();
            foreach (var name in new[] { "reference", "rust" })
            {
                var raw = Path.Combine(folder, name + ".raw");
                await Run(ffmpeg, ["-y", "-ss", "1", "-i", Path.Combine(folder, name + extension), "-frames:v", "1", "-pix_fmt", "bgra", "-f", "rawvideo", raw]);
                decoded.Add(await File.ReadAllBytesAsync(raw));
            }
            Assert.Equal(1920 * 1080 * 4, decoded[0].Length); Assert.Equal(decoded[0].Length, decoded[1].Length);
            long total = 0; int maximum = 0;
            for (int i = 0; i < decoded[0].Length; i++)
            {
                if (i % 4 == 3) continue;
                int difference = Math.Abs(decoded[0][i] - decoded[1][i]); total += difference; maximum = Math.Max(maximum, difference);
            }
            double mean = total / (1920d * 1080 * 3);
            var medians = measurements.GroupBy(m => m.Engine).ToDictionary(g => g.Key,
                g => g.Where(m => m.Run > 0).OrderBy(m => m.Milliseconds).ElementAt(1).Milliseconds);
            var result = new { Source = source, SourceSha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source))),
                NativeSha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "ezshot_native.dll")))),
                Width = 1920, Height = 1080, Frames = 60, Fps = 30, Sources = 4, Audio = false, Effects = false, Format = gif ? "GIF" : "MP4",
                Measurements = measurements, MedianMilliseconds = medians, MeanRgbDifference = mean, MaximumRgbDifference = maximum };
            await File.WriteAllTextAsync(Path.Combine(output, gif ? "gif-benchmark.json" : "benchmark.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            Assert.True(mean < 8, $"중간 프레임의 평균 RGB 차이가 큽니다: {mean}");
        }
        finally { Directory.Delete(folder, true); }
    }

    // 기존 제품의 무손실 합성·연결·형식별 저장·완료 검사 순서를 동일하게 재현합니다.
    private static async Task Reference(string ffmpeg, string folder, VideoTimelineProject project,
        IReadOnlyDictionary<Guid, VideoAsset> assets, string output, bool gif)
    {
        project = VideoPreviewCanonicalizer.Normalize(project);
        var job = Path.Combine(folder, "reference-job"); Directory.CreateDirectory(job);
        try
        {
            var intervals = LegacyCompositionVideo.CalculateCompositionIntervals(project, 30, 1); var segments = new List<string>();
            for (int i = 0; i < intervals.Count; i++)
            {
                var interval = intervals[i]; var path = Path.Combine(job, $"segment-{i}.nut");
                await Run(ffmpeg, LegacyCompositionVideo.BuildCompositionVideoBatch(project, assets, interval, interval.Clips,
                    null, 1920, 1080, 30, 1, 1, path));
                segments.Add("file " + Path.GetFileName(path));
                segments.Add("duration " + (interval.Frames / 30d).ToString("R", CultureInfo.InvariantCulture));
            }
            var list = Path.Combine(job, "segments.txt"); await File.WriteAllLinesAsync(list, segments, new UTF8Encoding(false));
            var pending = Path.Combine(job, gif ? "result.gif" : "result.mp4");
            if (gif)
            {
                var palette = Path.Combine(job, "palette.png");
                await Run(ffmpeg, ["-y", "-f", "concat", "-safe", "1", "-i", list, "-vf", "palettegen=max_colors=256", "-an", "-frames:v", "1", "-update", "1", palette]);
                await Run(ffmpeg, ["-y", "-f", "concat", "-safe", "1", "-i", list, "-i", palette, "-lavfi", "[0:v][1:v]paletteuse=dither=none", "-an", "-loop", "0", pending]);
            }
            else await Run(ffmpeg, ["-y", "-f", "concat", "-safe", "1", "-i", list, "-map", "0:v:0", "-c:v", "h264_mf", "-b:v", "8000000",
                "-pix_fmt", "yuv420p", "-an", "-movflags", "+faststart", "-t", "2", pending]);
            await Run(ffmpeg, ["-xerror", "-i", pending, "-map", "0:v:0", "-frames:v", "1", "-f", "null", "-"]);
            if (File.Exists(output)) File.Replace(pending, output, null); else File.Move(pending, output);
        }
        finally { Directory.Delete(job, true); }
    }

    // 비교용 프로세스만 숨김 실행하며 두 출력 스트림을 비우고 시간 초과 시 회수합니다.
    private static async Task Run(string ffmpeg, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var argument in new[] { "-hide_banner", "-v", "error", "-nostdin" }.Concat(arguments)) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!; var errors = process.StandardError.ReadToEndAsync(); var output = process.StandardOutput.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90)); await output; Assert.True(process.ExitCode == 0, await errors); }
        finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
    }
}
