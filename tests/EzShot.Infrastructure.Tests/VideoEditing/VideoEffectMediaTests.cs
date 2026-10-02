using System.Diagnostics;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class VideoEffectMediaTests
{
    // 영상 네 개와 효과 사이에 놓인 위 영상은 사각형·흐림·모자이크에 영향을 받지 않습니다.
    [Theory]
    [InlineData(VideoTimelineExportFormat.Mp4, VideoEffectKind.Rectangle)]
    [InlineData(VideoTimelineExportFormat.Gif, VideoEffectKind.Rectangle)]
    [InlineData(VideoTimelineExportFormat.Mp4, VideoEffectKind.Blur)]
    [InlineData(VideoTimelineExportFormat.Gif, VideoEffectKind.Blur)]
    [InlineData(VideoTimelineExportFormat.Mp4, VideoEffectKind.Mosaic)]
    [InlineData(VideoTimelineExportFormat.Gif, VideoEffectKind.Mosaic)]
    public async Task MixedLayersProcessOnlyVideosBelowTheEffect(VideoTimelineExportFormat format, VideoEffectKind kind)
    {
        var directory = Path.Combine(Path.GetTempPath(), "EzShotMixedExport-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var bottomPath = Path.Combine(directory, "bottom.nut");
            var topPath = Path.Combine(directory, "top.nut");
            await Run(Ffmpeg(), ["-y", "-f", "lavfi", "-i", "color=blue:s=64x64:r=30:d=0.3", "-c:v", "ffv1", bottomPath]);
            await Run(Ffmpeg(), ["-y", "-f", "lavfi", "-i", "color=white:s=64x64:r=30:d=0.3,drawbox=x=32:y=0:w=32:h=64:color=black:t=fill", "-c:v", "ffv1", topPath]);
            var bottom = new VideoAsset { Name = "아래", VideoPath = bottomPath, Duration = TimeSpan.FromSeconds(.3), Width = 64, Height = 64, FrameRateNumerator = 30 };
            var top = bottom with { Id = Guid.NewGuid(), Name = "위", VideoPath = topPath };
            var tracks = Enumerable.Range(0, 5).Select(i => new VideoTimelineTrack(Guid.NewGuid(), "영상 " + i)).ToArray();
            var lowerPlacement = new VideoPlacement(Guid.NewGuid(), -10, -12, 64, 64);
            var upperPlacement = new VideoPlacement(Guid.NewGuid(), 22, -12, 32, 64, Crop: new(.25, 0, .75, 1));
            var clips = tracks.Select((t, i) => new VideoTimelineClip(Guid.NewGuid(), i == 4 ? top.Id : bottom.Id,
                TimeSpan.Zero, bottom.Duration, TrackId: t.Id, PlacementId: i == 4 ? upperPlacement.Id : lowerPlacement.Id)).ToArray();
            var effectTrack = Guid.NewGuid();
            var effect = new VideoEffect(Guid.NewGuid(), effectTrack, kind, TimeSpan.Zero, bottom.Duration, -10, -12, 64, 64,
                new(StrokeWidth: 0, Strength: kind == VideoEffectKind.Mosaic ? 32 : 8));
            var mixedOrder = tracks.Take(4).Select(t => t.Id).Append(effectTrack).Append(tracks[4].Id).ToArray();
            var aboveOrder = tracks.Select(t => t.Id).Append(effectTrack).ToArray();
            byte[][] rendered = new byte[2][];
            for (var order = 0; order < 2; order++)
            {
                var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(64, 64), clips,
                    TimeSpan.Zero, 100, tracks, [lowerPlacement, upperPlacement], effects: [effect], effectTracks: [new(effectTrack, "효과")],
                    layerOrder: order == 0 ? mixedOrder : aboveOrder);
                var interval = Assert.Single(VideoTimelineMediaService.CalculateCompositionIntervals(project, 30, 1));
                var batches = VideoTimelineMediaService.BuildCompositionLayerBatches(project, interval, 30, 1);
                Assert.Equal(3, batches.Count);
                Assert.All(batches, batch => Assert.InRange(batch.Clips.Count, 0, 4));
                Assert.Equal(effectTrack, batches[order == 0 ? 1 : 2].EffectTrackId);
                var service = new VideoTimelineMediaService(Ffmpeg(), Path.Combine(directory, "cache"), WriteRedRaster);
                var output = Path.Combine(directory, $"output-{order}." + (format == VideoTimelineExportFormat.Mp4 ? "mp4" : "gif"));
                await service.ExportAsync(project, new Dictionary<Guid, VideoAsset> { [bottom.Id] = bottom, [top.Id] = top }, output, new() { Format = format });
                rendered[order] = await Run(Ffmpeg(), ["-i", output, "-frames:v", "1", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"]);
            }
            var point = (32 * 64 + 47) * 4;
            Assert.True(rendered[0][point + 1] > 220, "효과 위 영상의 흰 경계가 유지되어야 합니다.");
            Assert.True(rendered[0][point + 1] > rendered[1][point + 1] + 30, "효과를 위로 옮기면 이전 위 영상도 처리되어야 합니다.");
        }
        finally { Directory.Delete(directory, true); }
    }

    // 다섯 영상이 두 배치로 나뉘어도 효과는 완성된 아래 합성에 한 번만 적용합니다.
    [Fact]
    public async Task EffectsRunOnceAfterAllVideoBatches()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EzShotEffectBatch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var source = Path.Combine(directory, "source.mkv");
            File.WriteAllText(source, "원본");
            var asset = new VideoAsset { Name = "영상", VideoPath = source, Duration = TimeSpan.FromSeconds(1), Width = 64, Height = 64, FrameRateNumerator = 30 };
            var tracks = Enumerable.Range(0, 5).Select(i => new VideoTimelineTrack(Guid.NewGuid(), "영상 " + i)).ToArray();
            var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, 64, 64);
            var clips = tracks.Select(t => new VideoTimelineClip(Guid.NewGuid(), asset.Id, TimeSpan.Zero, asset.Duration,
                TrackId: t.Id, PlacementId: placement.Id)).ToArray();
            var track = Guid.NewGuid();
            var effect = new VideoEffect(Guid.NewGuid(), track, VideoEffectKind.Blur, TimeSpan.Zero, asset.Duration, 0, 0, 32, 32, new());
            var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(64, 64), clips,
                TimeSpan.Zero, 100, tracks, [placement], effects: [effect], effectTracks: [new(track, "효과")]);
            var calls = new List<IReadOnlyList<string>>();
            var service = new VideoTimelineMediaService(Ffmpeg(), Path.Combine(directory, "cache"), async (args, _, _, token) =>
            {
                calls.Add(args);
                if (args[^1] != "-") await File.WriteAllTextAsync(args[^1], "결과", token);
            }, (_, _, _, _, _, _, _, path) => File.WriteAllText(path, "마스크"));
            await service.ExportAsync(project, new Dictionary<Guid, VideoAsset> { [asset.Id] = asset }, Path.Combine(directory, "result.mp4"), new());
            var videoBatches = calls.Where(c => c.Contains(source)).ToArray();
            Assert.Equal(2, videoBatches.Length);
            Assert.Equal(4, videoBatches[0].Count(s => s == source));
            Assert.Equal(1, videoBatches[1].Count(s => s == source));
            var effectCall = Assert.Single(calls.Where(c => c.Any(s => s.Contains("gblur="))));
            Assert.Contains(videoBatches[1][^1], effectCall);
            Assert.True(calls.IndexOf(effectCall) > calls.IndexOf(videoBatches[1]));
        }
        finally { Directory.Delete(directory, true); }
    }

    // 실제 MP4와 GIF 출력에서 영상 없는 효과 시간축·배경색·출력 배율이 보존되는지 검사합니다.
    [Theory]
    [InlineData(VideoTimelineExportFormat.Gif, 1)] [InlineData(VideoTimelineExportFormat.Gif, .5)]
    [InlineData(VideoTimelineExportFormat.Mp4, 1)] [InlineData(VideoTimelineExportFormat.Mp4, .5)]
    public async Task ExportsIndependentEffectsWithoutAnySource(VideoTimelineExportFormat format, double scale)
    {
        var directory = Path.Combine(Path.GetTempPath(), "EzShotEffectExport-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var track = Guid.NewGuid();
            var effect = new VideoEffect(Guid.NewGuid(), track, VideoEffectKind.Rectangle, TimeSpan.FromSeconds(.2),
                TimeSpan.FromSeconds(.7), 0, 0, 128, 96, new(StrokeWidth: 0, FillColor: "#FFFF0000"));
            var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion,
                new(128, 96, PlaybackSpeed: 2), [], TimeSpan.Zero, 100, effects: [effect], effectTracks: [new(track, "효과")],
                backgroundColor: "#FF0000FF", retainedCanvasBounds: new(0, 0, 128, 96));
            var service = new VideoTimelineMediaService(Ffmpeg(), Path.Combine(directory, "cache"), WriteRedRaster);
            var output = Path.Combine(directory, format == VideoTimelineExportFormat.Gif ? "effect.gif" : "effect.mp4");
            await service.ExportAsync(project, new Dictionary<Guid, VideoAsset>(), output, new() { Format = format, Scale = scale });
            var frames = await Run(Ffmpeg(), ["-i", output, "-vf", "fps=30", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1"]);
            var frameBytes = (int)(128 * scale) * (int)(96 * scale) * 4;
            Assert.InRange(frames.Length / frameBytes, 20, 22);
            Assert.True(frames[0] > frames[2] + 150);
            Assert.True(frames[frameBytes * 8 + 2] > frames[frameBytes * 8] + 150);
        }
        finally { Directory.Delete(directory, true); }
    }

    // 소수 프레임 경계와 영상 이후 구간까지 출력 구간에 정확히 포함합니다.
    [Fact]
    public void EffectBoundariesIncludeLastPartialFrame()
    {
        var track = Guid.NewGuid();
        var effect = new VideoEffect(Guid.NewGuid(), track, VideoEffectKind.Blur, TimeSpan.FromSeconds(1.01),
            TimeSpan.FromSeconds(2.01), 0, 0, 32, 32, new());
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(64, 32), [],
            TimeSpan.Zero, 100, effects: [effect], effectTracks: [new(track, "효과")]);
        var intervals = VideoTimelineMediaService.CalculateCompositionIntervals(project, 30, 1);
        Assert.Equal(61, intervals.Sum(i => i.Frames));
        Assert.Contains(intervals, i => i.StartFrame == 31);
    }

    // 내보내기 파이프 검사는 도형 엔진과 분리한 불투명 빨간 PNG를 정확한 요청 크기로 공급합니다.
    private static void WriteRedRaster(VideoEffect effect, int width, int height, double sx, double sy, double ox, double oy, string path) =>
        Run(Ffmpeg(), ["-y", "-f", "lavfi", "-i", $"color=c=red:s={width}x{height},format=rgba", "-frames:v", "1", "-threads", "1", "-update", "1", path]).GetAwaiter().GetResult();

    // 저장소에 포함된 FFmpeg 경로를 검사 실행 디렉터리와 독립적으로 찾습니다.
    private static string Ffmpeg()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "third_party"))) root = root.Parent;
        return Path.Combine(root!.FullName, "third_party", "ffmpeg", "bin", "ffmpeg.exe");
    }

    // 숨김 검사 프로세스의 출력과 오류를 동시에 회수하고 시간 초과 시 종료를 기다립니다.
    private static async Task<byte[]> Run(string executable, IReadOnlyList<string> args)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin" }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        using var bytes = new MemoryStream();
        var read = process.StandardOutput.BaseStream.CopyToAsync(bytes);
        var error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
        catch { if (!process.HasExited) process.Kill(true); await process.WaitForExitAsync(); throw; }
        await read;
        Assert.True(process.ExitCode == 0, await error);
        return bytes.ToArray();
    }
}
