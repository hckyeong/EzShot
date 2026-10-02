using System.Diagnostics;
using System.Text;
using EzShot.Core.VideoEditing;
using EzShot.ImageEditing.ShareX.Rendering;
using EzShot.Infrastructure.VideoEditing;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests.Rendering;

public sealed class VideoInteractionRendererTests
{
    // 큰 모자이크의 부분 갱신을 새 렌더러 전체 합성과 대조하여 블록 정렬과 마스크를 검증합니다.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MosaicPartialUpdateMatchesFullRebuild(bool ellipse)
    {
        var track = Guid.NewGuid();
        var shape = Effect(track, VideoEffectKind.Rectangle, 27, 24, 47, 38, new(StrokeWidth: 0, FillColor: "#FFFFFFFF"));
        var filter = Effect(track, VideoEffectKind.Mosaic, 13, 5, 970, 490, new(Strength: 17, Opacity: .65, EllipseMask: ellipse));
        var basis = Project([shape, filter], [track], 1024, 512);
        using var renderer = new VideoInteractionRenderer(basis, new Dictionary<Guid, SKBitmap>(), 1, 1);
        var initial = renderer.Update(basis).Tiles.ToDictionary(t => (t.X, t.Y));
        var draft = Project([shape with { X = 83 }, filter], [track], 1024, 512);
        var partial = renderer.Update(draft);
        foreach (var tile in partial.Tiles) initial[(tile.X, tile.Y)] = tile;
        using var full = new VideoInteractionRenderer(draft, new Dictionary<Guid, SKBitmap>(), 1, 1);
        var expected = full.Update(draft);
        foreach (var tile in expected.Tiles) Assert.Equal(tile.Pixels, initial[(tile.X, tile.Y)].Pixels);
        Assert.True(partial.FilteredPixels < expected.FilteredPixels / 4);
        Assert.Empty(renderer.Update(draft).Tiles);
    }

    // 영상 확대와 소수 위치에서도 인접 원본 픽셀 사이를 선형 보간합니다.
    [Fact]
    public void SourceScalingUsesLinearSampling()
    {
        using var source = new SKBitmap(2, 2); source.Erase(SKColors.Black);
        source.SetPixel(1, 0, SKColors.White); source.SetPixel(1, 1, SKColors.White); source.SetImmutable();
        var track = Guid.NewGuid(); var p = new VideoPlacement(Guid.NewGuid(), .25, 0, 8, 8);
        var clip = new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(1), TrackId: track, PlacementId: p.Id);
        var project = new VideoTimelineProject(Guid.NewGuid(), 7, new(), [clip], TimeSpan.Zero, 80, [new(track, "영상")], [p]);
        using var renderer = new VideoInteractionRenderer(project, new Dictionary<Guid, SKBitmap> { [p.Id] = source }, 1, 1);
        var frame = renderer.Update(project);
        Assert.InRange(Pixel(frame, 3, 3).Red, (byte)1, (byte)254);
        Assert.InRange(Pixel(frame, 4, 3).Red, (byte)1, (byte)254);
        Assert.True(Pixel(frame, 3, 3).Red < Pixel(frame, 4, 3).Red);
    }

    // 이전 위치를 지우고 변경 없는 프레임 및 반환 버퍼의 수명을 확인합니다.
    [Fact]
    public void MoveClearsOldPixelsAndRetainsReturnedBuffer()
    {
        var track = Guid.NewGuid();
        var effect = Effect(track, VideoEffectKind.Rectangle, 10, 10, 30, 30, new(StrokeWidth: 0, FillColor: "#FFFF0000"));
        var basis = Project([effect], [track], 1024, 512);
        using var renderer = new VideoInteractionRenderer(basis, new Dictionary<Guid, SKBitmap>(), 1, 1);
        var initial = renderer.Update(basis);
        var retained = initial.Tiles[0].Pixels.ToArray();
        Assert.Empty(renderer.Update(basis).Tiles);
        var changed = renderer.Update(Project([effect with { X = 80 }], [track], 1024, 512));
        Assert.Single(changed.Tiles);
        Assert.Equal(SKColors.Black, Pixel(changed, 20, 20));
        Assert.Equal(SKColors.Red, Pixel(changed, 90, 20));
        Assert.Equal(retained, initial.Tiles[0].Pixels);
        Assert.Equal(256L * 256, changed.RenderedPixels);
    }

    // 음수 세계 타일과 원본 자르기·비율 유지·세계 좌표 배치를 검사합니다.
    [Fact]
    public void SourceCropAndNegativeWorldCoordinatesRemainStable()
    {
        using var source = new SKBitmap(40, 20);
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.Red);
            using var paint = new SKPaint { Color = SKColors.Blue };
            canvas.DrawRect(20, 0, 20, 20, paint);
        }
        var track = Guid.NewGuid(); var placement = new VideoPlacement(Guid.NewGuid(), -20, -10, 40, 40, Stretch: false, Crop: new(.5, 0, 1, 1));
        var clip = new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(2), TrackId: track, PlacementId: placement.Id);
        var project = new VideoTimelineProject(Guid.NewGuid(), 7, new(), [clip], TimeSpan.Zero, 80,
            [new(track, "영상")], [placement]);
        using (var renderer = new VideoInteractionRenderer(project, new Dictionary<Guid, SKBitmap> { [placement.Id] = source }, 1, 1))
        {
            var frame = renderer.Update(project);
            Assert.Contains(frame.Tiles, t => t.X == -1 && t.Y == -1);
            Assert.Equal(SKColors.Blue, Pixel(frame, -10, 0));
        }
        Assert.Equal(40, source.Width);
    }

    // 취소된 갱신은 이전 게시 상태를 확정하지 않으며 다음 정상 갱신이 복구합니다.
    [Fact]
    public void CancellationDoesNotCommitPartialFrame()
    {
        var track = Guid.NewGuid(); var effect = Effect(track, VideoEffectKind.Rectangle, 0, 0, 20, 20, new(FillColor: "#FFFFFFFF"));
        var project = Project([effect], [track]);
        using var renderer = new VideoInteractionRenderer(project, new Dictionary<Guid, SKBitmap>(), 1, 1);
        Assert.Throws<OperationCanceledException>(() => renderer.Update(project, new CancellationToken(true)));
        Assert.NotEmpty(renderer.Update(project).Tiles);
        Assert.Empty(renderer.Update(project).Tiles);
    }

    // 실제 출력 그래프와 메모리 효과를 대조하여 재귀 흐림·블록 평균의 차이를 수치로 제한합니다.
    [Theory]
    [InlineData(VideoEffectKind.Blur)]
    [InlineData(VideoEffectKind.Mosaic)]
    public async Task RegionFiltersMatchFfmpegReference(VideoEffectKind kind)
    {
        var track = Guid.NewGuid();
        var effects = new[]
        {
            Effect(track, VideoEffectKind.Rectangle, 20, 8, 35, 47, new(StrokeWidth: 0, FillColor: "#FFFFFFFF")),
            Effect(track, kind, 13, 5, 83, 53, new(Strength: 7, Opacity: .65, EllipseMask: true))
        };
        var project = Project(effects, [track]);
        using var renderer = new VideoInteractionRenderer(project, new Dictionary<Guid, SKBitmap>(), 1, 1);
        var frame = renderer.Update(project);
        var reference = await Reference(project);
        var maximum = 0; long total = 0;
        for (var y = 0; y < 64; y++) for (var x = 0; x < 128; x++)
        {
            var actual = Pixel(frame, x, y);
            var i = (y * 128 + x) * 4;
            var difference = Math.Abs(actual.Red - reference[i + 2]);
            maximum = Math.Max(maximum, difference); total += difference;
            Assert.Equal(reference[i + 3], actual.Alpha);
        }
        Assert.True(maximum <= 3 && total / (128.0 * 64) <= 1, $"최대 차이 {maximum}, 평균 차이 {total / (128.0 * 64):F3}");
        Assert.True(frame.FilteredPixels > 0);
        Assert.Equal(0, renderer.Update(project).FilteredPixels);
    }

    // 위의 영상은 아래 효과의 결과를 덮고 최상위 도형은 다시 영상 위에 놓입니다.
    [Fact]
    public void InterleavedVideoAndEffectsRespectLayerOrder()
    {
        var lower = Guid.NewGuid(); var video = Guid.NewGuid(); var upper = Guid.NewGuid();
        using var source = new SKBitmap(64, 64); source.Erase(SKColors.White);
        var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, 64, 64);
        var clip = new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero, TimeSpan.FromSeconds(1), TrackId: video, PlacementId: placement.Id);
        var effects = new[] { Effect(lower, VideoEffectKind.Rectangle, 0, 0, 64, 64, new(StrokeWidth: 0, FillColor: "#FFFF0000")),
            Effect(upper, VideoEffectKind.Rectangle, 0, 0, 16, 64, new(StrokeWidth: 0, FillColor: "#FF0000FF")) };
        var project = new VideoTimelineProject(Guid.NewGuid(), 7, new(64, 64), [clip], TimeSpan.Zero, 80,
            [new(video, "영상")], [placement], effects: effects, effectTracks: [new(lower, "아래"), new(upper, "위")], layerOrder: [lower, video, upper]);
        using var renderer = new VideoInteractionRenderer(project, new Dictionary<Guid, SKBitmap> { [placement.Id] = source }, 1, 1);
        var frame = renderer.Update(project);
        Assert.Equal(SKColors.Blue, Pixel(frame, 8, 32));
        Assert.Equal(SKColors.White, Pixel(frame, 32, 32));
    }

    // 검사 효과는 같은 프레임 구간에 존재하도록 구성합니다.
    private static VideoEffect Effect(Guid track, VideoEffectKind kind, double x, double y, double width, double height, VideoEffectStyle style) =>
        new(Guid.NewGuid(), track, kind, TimeSpan.Zero, TimeSpan.FromSeconds(1), x, y, width, height, style);

    // 효과만 있는 프로젝트에 명시적 캔버스를 유지합니다.
    private static VideoTimelineProject Project(IReadOnlyList<VideoEffect> effects, Guid[] tracks, int width = 128, int height = 64) =>
        new(Guid.NewGuid(), 7, new(width, height), [], TimeSpan.Zero, 80, effects: effects,
            effectTracks: tracks.Select(id => new VideoEffectTrack(id, "효과")).ToArray(), retainedCanvasBounds: new(0, 0, width, height));

    // 세계 좌표의 타일에서 사전 곱셈 BGRA를 읽습니다.
    private static SKColor Pixel(VideoInteractionFrame frame, int x, int y)
    {
        var tx = (int)Math.Floor(x / 256.0); var ty = (int)Math.Floor(y / 256.0);
        var tile = frame.Tiles.Single(t => t.X == tx && t.Y == ty);
        var i = ((y - ty * 256) * tile.Width + x - tx * 256) * 4;
        return new(tile.Pixels[i + 2], tile.Pixels[i + 1], tile.Pixels[i], tile.Pixels[i + 3]);
    }

    // 검증에서만 FFmpeg를 실행하여 제품의 기존 출력 파이프라인을 기준 픽셀로 사용합니다.
    private static async Task<byte[]> Reference(VideoTimelineProject project)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "third_party"))) root = root.Parent;
        using var resources = new VideoEffectResources(ShareXSceneRenderer.WriteVideoEffectPng);
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-filter_complex_threads", "1" };
        var graph = new StringBuilder("color=black:s=128x64:r=30:d=1,format=bgra[base];");
        var output = VideoEffectFilter.Append(graph, args, "base", project, 0, 1, 128, 64, 30, 1, 0, resources);
        graph.Append('[').Append(output).Append("]format=bgra[out]");
        args.AddRange(["-filter_complex", graph.ToString(), "-map", "[out]", "-frames:v", "1", "-threads", "1", "-f", "rawvideo", "pipe:1"]);
        var info = new ProcessStartInfo(Path.Combine(root!.FullName, "third_party/ffmpeg/bin/ffmpeg.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in args) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!; using var memory = new MemoryStream();
        var read = process.StandardOutput.BaseStream.CopyToAsync(memory); var error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
        catch { if (!process.HasExited) process.Kill(true); await process.WaitForExitAsync(); throw; }
        await read; Assert.True(process.ExitCode == 0, await error); return memory.ToArray();
    }
}
