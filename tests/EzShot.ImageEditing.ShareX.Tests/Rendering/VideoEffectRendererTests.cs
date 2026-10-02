using System.Diagnostics;
using System.Text;
using EzShot.Core.VideoEditing;
using EzShot.ImageEditing.ShareX.Rendering;
using EzShot.Infrastructure.VideoEditing;
using SkiaSharp;
using ShareX.ImageEditor.Core.Annotations;

namespace EzShot.ImageEditing.ShareX.Tests.Rendering;

public sealed class VideoEffectRendererTests
{
    // 한 그래프에서 영상 사이의 두 효과 트랙을 개별 적용해 색과 필터 이름이 섞이지 않게 합니다.
    [Fact]
    public async Task SeparateEffectTracksPreserveInterleavedVideoPixels()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var video = Guid.NewGuid();
        var effects = new[]
        {
            Effect(VideoEffectKind.Rectangle, new(StrokeWidth: 0, FillColor: "#FFFF0000")) with { TrackId = first, Width = 128, Height = 64 },
            Effect(VideoEffectKind.Rectangle, new(StrokeWidth: 0, FillColor: "#FF0000FF")) with { TrackId = second, Width = 32, Height = 64 }
        };
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(128, 64), [], TimeSpan.Zero, 100,
            tracks: [new(video, "영상")], effects: effects, effectTracks: [new(first, "아래 효과"), new(second, "위 효과")],
            retainedCanvasBounds: new(0, 0, 128, 64), layerOrder: [first, video, second]);
        using var resources = new VideoEffectResources(ShareXSceneRenderer.WriteVideoEffectPng);
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-filter_complex_threads", "1" };
        var graph = new StringBuilder("color=black:s=128x64:r=30:d=1,format=bgra[base];");
        var lower = VideoEffectFilter.Append(graph, args, "base", project, 0, 1, 128, 64, 30, 1, 0, resources, effectTrackId: first);
        graph.Append("color=white:s=32x64:r=30:d=1,format=bgra[video];[").Append(lower)
            .Append("][video]overlay=x=64:y=0:format=rgb[mid];");
        var upper = VideoEffectFilter.Append(graph, args, "mid", project, 0, 1, 128, 64, 30, 1, 1, resources, effectTrackId: second);
        graph.Append('[').Append(upper).Append("]format=bgra[out]");
        var pixels = await RunGraph(args, graph);
        var blue = (32 * 128 + 16) * 4; var red = (32 * 128 + 48) * 4; var white = (32 * 128 + 80) * 4;
        Assert.True(pixels[blue] > 240 && pixels[blue + 2] < 10);
        Assert.True(pixels[red + 2] > 240 && pixels[red] < 10);
        Assert.True(pixels[white] > 240 && pixels[white + 1] > 240 && pixels[white + 2] > 240);
    }

    // 다국어와 명시적인 줄바꿈은 이미지 편집기의 공용 조판 경계와 정확히 일치합니다.
    [Theory]
    [InlineData("한글과 English, 日本語 끝글자")]
    [InlineData("첫째 줄\r\n둘째 줄 😀\n셋째 줄 é")]
    public void FitsVideoTextWithSharedShapingAndPadding(string text)
    {
        var effect = Effect(VideoEffectKind.Text, new(Text: text, FontSize: 24, TextAlignment: "Right")) with { X = -13, Y = 27 };
        var annotation = new TextAnnotation { Text = text, FontFamily = effect.Style.FontFamily, FontSize = 24,
            HorizontalAlignment = TextHorizontalAlignment.Right, IsBold = false, StrokeWidth = 0,
            StartPoint = new SKPoint(-13, 27), EndPoint = new SKPoint(67, 87) };
        ShareXSceneRenderer.FitTextBounds(annotation);
        var fitted = ShareXSceneRenderer.FitVideoEffectText(effect);
        Assert.Equal(annotation.GetBounds().Width, fitted.Width);
        Assert.Equal(annotation.GetBounds().Height, fitted.Height);
        Assert.Equal(effect, fitted with { Width = effect.Width, Height = effect.Height });
        var shape = effect with { Kind = VideoEffectKind.Rectangle };
        Assert.Same(shape, ShareXSceneRenderer.FitVideoEffectText(shape));
        Assert.Throws<ArgumentNullException>(() => ShareXSceneRenderer.FitVideoEffectText(null!));
    }

    // 출력의 짝수 크기 보정 때문에 영상과 효과의 좌표 배율이 서로 달라지지 않게 합니다.
    [Fact]
    public void ExportScaleRemainsExactWhenOutputSizeIsRoundedToEven()
    {
        var track = Guid.NewGuid();
        var effect = Effect(VideoEffectKind.Rectangle, new(StrokeWidth: 0)) with { TrackId = track };
        var project = Project([effect], track);
        double actualX = 0, actualY = 0;
        using var resources = new VideoEffectResources((e, w, h, sx, sy, ox, oy, path) =>
        {
            actualX = sx; actualY = sy;
            ShareXSceneRenderer.WriteVideoEffectPng(e, w, h, sx, sy, ox, oy, path);
        });
        VideoEffectFilter.Append(new StringBuilder(), [], "base", project, 0, 1, 44, 22, 30, 1, 0, resources, .33, .33);
        Assert.Equal(.33, actualX);
        Assert.Equal(.33, actualY);
    }

    // 동일한 도형은 다시 인코딩하지 않고 사용권이 끝난 뒤에만 임시 PNG를 삭제합니다.
    [Fact]
    public void ReusesRasterAndDeletesItAfterResourceDisposal()
    {
        var writes = 0;
        var resources = new VideoEffectResources((effect, w, h, sx, sy, ox, oy, path) =>
        {
            writes++;
            ShareXSceneRenderer.WriteVideoEffectPng(effect, w, h, sx, sy, ox, oy, path);
        });
        string first;
        try
        {
            var effect = Effect(VideoEffectKind.Arrow, new());
            first = resources.Get(effect, 100, 80, 1, 1, 10, 10);
            resources.BeginBatch();
            var second = resources.Get(effect with { Id = Guid.NewGuid(), Start = TimeSpan.FromSeconds(2) }, 100, 80, 1, 1, 10, 10);
            Assert.Equal(first, second);
            Assert.Equal(1, writes);
            Assert.True(File.Exists(first));
        }
        finally { resources.Dispose(); }
        Assert.False(File.Exists(first));
    }

    // 모든 영상 도구가 이미지 편집기와 같은 렌더러에서 실제 픽셀을 만드는지 확인합니다.
    [Theory]
    [InlineData(VideoEffectKind.Rectangle)] [InlineData(VideoEffectKind.Ellipse)]
    [InlineData(VideoEffectKind.Line)] [InlineData(VideoEffectKind.Arrow)]
    [InlineData(VideoEffectKind.Text)] [InlineData(VideoEffectKind.Mosaic)] [InlineData(VideoEffectKind.Blur)]
    public void RasterizesAllKinds(VideoEffectKind kind)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
        try
        {
            var effect = Effect(kind, new(Text: "한글 테스트", FontSize: 18, Opacity: .5));
            ShareXSceneRenderer.WriteVideoEffectPng(effect, 100, 80, 1, 1, 10, 10, path);
            using var bitmap = SKBitmap.Decode(path);
            Assert.Contains(bitmap.Pixels, pixel => pixel.Alpha > 0);
            Assert.All(bitmap.Pixels, pixel => Assert.InRange(pixel.Alpha, 0, 128));
        }
        finally { File.Delete(path); }
    }

    // 타원 마스크의 투명 모서리와 불투명 중심을 PNG의 알파 채널로 보존합니다.
    [Fact]
    public void EllipseMaskPreservesTransparentCorners()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png");
        try
        {
            ShareXSceneRenderer.WriteVideoEffectPng(Effect(VideoEffectKind.Blur, new(EllipseMask: true)), 80, 60, 1, 1, 0, 0, path);
            using var bitmap = SKBitmap.Decode(path);
            Assert.Equal(0, bitmap.GetPixel(0, 0).Alpha);
            Assert.Equal(255, bitmap.GetPixel(40, 30).Alpha);
        }
        finally { File.Delete(path); }
    }

    // 실제 번들 FFmpeg에서 모든 도형·영역 효과와 음수 원점·축소 배율을 함께 검사합니다.
    [Theory]
    [InlineData(1)] [InlineData(.5)] [InlineData(.25)] [InlineData(.125)]
    public async Task SharedFilterRendersEveryKindAtEachPreviewScale(double scale)
    {
        var track = Guid.NewGuid();
        var effects = Enum.GetValues<VideoEffectKind>().Select((kind, index) => Effect(kind,
            new(StrokeColor: "#FFFF0000", Text: "한글 ' : [] 테스트", FontSize: 18, Strength: 3, EllipseMask: true)) with
            { TrackId = track, X = -16 + index * 13, Y = -8, Width = 30, Height = 32 }).ToArray();
        var project = Project(effects, track);
        var pixels = await Render(project, (int)(128 * scale), (int)(64 * scale));
        Assert.Equal((int)(128 * scale) * (int)(64 * scale) * 4, pixels.Length);
        Assert.Contains(Enumerable.Range(0, pixels.Length / 4), i => pixels[i * 4 + 2] > pixels[i * 4] + 20);
    }

    // 흐림 위의 도형은 선명하게 유지되고 아래 도형은 실제로 흐려지는지 픽셀을 비교합니다.
    [Fact]
    public async Task BlurUsesPreviouslyCompositedShapesInTrackOrder()
    {
        var track = Guid.NewGuid();
        var shape = Effect(VideoEffectKind.Rectangle, new(StrokeWidth: 0, FillColor: "#FFFF0000")) with
            { TrackId = track, X = 24, Y = 8, Width = 16, Height = 24 };
        var blur = Effect(VideoEffectKind.Blur, new(Strength: 5)) with
            { TrackId = track, X = -16, Y = -8, Width = 128, Height = 64 };
        var sharp = await Render(Project([blur, shape], track), 128, 64);
        var blurred = await Render(Project([shape, blur], track), 128, 64);
        var edge = (20 * 128 + 40) * 4;
        Assert.True(sharp[edge + 2] > blurred[edge + 2] + 30);
        Assert.True(blurred[edge - 4 + 2] > sharp[edge - 4 + 2] + 20);
    }

    // 타원 영역 밖의 아래 화면이 마스크 처리 후에도 그대로 남는지 검사합니다.
    [Fact]
    public async Task EllipseBlurLeavesRectangleCornersUnchanged()
    {
        var track = Guid.NewGuid();
        var shape = Effect(VideoEffectKind.Rectangle, new(StrokeWidth: 0, FillColor: "#FFFFFFFF")) with
            { TrackId = track, X = 14, Y = 5, Width = 5, Height = 25 };
        var blur = Effect(VideoEffectKind.Blur, new(Strength: 5, EllipseMask: true)) with
            { TrackId = track, X = 14, Y = 5, Width = 40, Height = 40 };
        var baseline = await Render(Project([shape], track), 128, 64);
        var actual = await Render(Project([shape, blur], track), 128, 64);
        var corner = (14 * 128 + 31) * 4;
        Assert.Equal(baseline.AsSpan(corner, 4).ToArray(), actual.AsSpan(corner, 4).ToArray());
        Assert.NotEqual(baseline, actual);
    }

    // 효과 전용 프로젝트도 유지된 캔버스와 출력 시간축을 사용하도록 구성합니다.
    private static VideoTimelineProject Project(IReadOnlyList<VideoEffect> effects, Guid track) => new(Guid.NewGuid(),
        VideoTimelineProject.CurrentSchemaVersion, new(128, 64), [], TimeSpan.Zero, 100,
        effects: effects, effectTracks: [new(track, "효과")], retainedCanvasBounds: new(-16, -8, 128, 64));

    // 검사마다 독립적인 식별자와 일정한 효과 경계를 만듭니다.
    private static VideoEffect Effect(VideoEffectKind kind, VideoEffectStyle style) => new(Guid.NewGuid(), Guid.NewGuid(),
        kind, TimeSpan.Zero, TimeSpan.FromSeconds(1), 0, 0, 80, 60, style);

    // 실제 공통 효과 그래프를 숨김 프로세스로 실행하고 제한된 BGRA 한 프레임만 회수합니다.
    private static async Task<byte[]> Render(VideoTimelineProject project, int width, int height)
    {
        using var resources = new VideoEffectResources(ShareXSceneRenderer.WriteVideoEffectPng);
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-filter_complex_threads", "1" };
        var graph = new StringBuilder($"color=c=black:s={width}x{height}:r=30:d=1,format=bgra[base];");
        var output = VideoEffectFilter.Append(graph, args, "base", project, 0, 1, width, height, 30, 1, 0, resources);
        graph.Append('[').Append(output).Append("]format=bgra[out]");
        return await RunGraph(args, graph);
    }

    // 구성한 실제 FFmpeg 필터를 실행하고 한 프레임 픽셀과 오류를 회수합니다.
    private static async Task<byte[]> RunGraph(List<string> args, StringBuilder graph)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "third_party"))) root = root.Parent;
        var ffmpeg = Path.Combine(root!.FullName, "third_party", "ffmpeg", "bin", "ffmpeg.exe");
        args.AddRange(["-filter_complex", graph.ToString(), "-map", "[out]", "-frames:v", "1", "-threads", "1", "-f", "rawvideo", "pipe:1"]);
        var info = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var value in args) info.ArgumentList.Add(value);
        using var process = Process.Start(info)!;
        using var bytes = new MemoryStream();
        var read = process.StandardOutput.BaseStream.CopyToAsync(bytes);
        var errors = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
        catch { if (!process.HasExited) process.Kill(true); await process.WaitForExitAsync(); throw; }
        await read;
        Assert.True(process.ExitCode == 0, await errors);
        return bytes.ToArray();
    }
}
