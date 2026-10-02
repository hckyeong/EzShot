using System.Diagnostics;
using System.Text.Json;
using EzShot.Core.VideoEditing;
using EzShot.ImageEditing.ShareX.Rendering;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests.Rendering;

public sealed class VideoInteractionPerformanceTests
{
    // 명시적인 환경 변수로만 CPU 합성 시간과 실제 처리 픽셀 수를 JSON에 기록합니다.
    [Fact]
    [Trait("Category", "VideoInteractionPerformance")]
    public void MeasureInteractionCpuWork()
    {
        if (Environment.GetEnvironmentVariable("EZSHOT_VIDEO_INTERACTION_BENCHMARK") != "1") return;
        var results = new List<object>();
        foreach (var (width, height) in new[] { (1920, 1080), (3840, 2160) })
        foreach (var kind in new VideoEffectKind?[] { null, VideoEffectKind.Mosaic, VideoEffectKind.Blur })
        foreach (var full in kind is null ? new[] { false } : new[] { false, true })
        {
            var track = Guid.NewGuid();
            var shape = new VideoEffect(Guid.NewGuid(), track, VideoEffectKind.Rectangle, TimeSpan.Zero, TimeSpan.FromSeconds(1),
                30, 30, width / 8, height / 8, new(StrokeWidth: 0, FillColor: "#FFFFFFFF"));
            var filter = new VideoEffect(Guid.NewGuid(), track, kind ?? VideoEffectKind.Rectangle, TimeSpan.Zero, TimeSpan.FromSeconds(1),
                0, 0, full ? width : width / 4, full ? height : height / 4, new(Strength: 16));
            var basis = Project(width, height, track, kind is null ? [shape] : [shape, filter]);
            using var renderer = new VideoInteractionRenderer(basis, new Dictionary<Guid, SKBitmap>(), 1, 1);
            var watch = Stopwatch.StartNew(); renderer.Update(basis); var first = watch.Elapsed.TotalMilliseconds;
            var times = new List<double>(); long rendered = 0, filtered = 0, changed = 0;
            double filterMs = 0, rasterMs = 0, compositeMs = 0, copyMs = 0;
            for (var i = 0; i < 12; i++)
            {
                var moved = shape with { X = 31 + i * 3 };
                var draft = Project(width, height, track, kind is null ? [moved] : [moved, filter]);
                watch.Restart(); var frame = renderer.Update(draft); times.Add(watch.Elapsed.TotalMilliseconds);
                rendered += frame.RenderedPixels; filtered += frame.FilteredPixels; changed += frame.ChangedPixels;
                filterMs += frame.FilterMilliseconds; rasterMs += frame.EffectRasterMilliseconds;
                compositeMs += frame.CompositeMilliseconds; copyMs += frame.TileCopyMilliseconds;
            }
            times.Sort();
            results.Add(new { width, height, kind = kind?.ToString() ?? "도형", full, firstMilliseconds = first,
                medianMilliseconds = times[times.Count / 2], p95Milliseconds = times[(int)Math.Ceiling(times.Count * .95) - 1],
                meanRenderedPixels = rendered / times.Count, meanFilteredPixels = filtered / times.Count,
                meanChangedPixels = changed / times.Count, estimatedBytes = VideoInteractionRenderer.EstimateRequiredBytes(basis, 1, 1),
                meanFilterMilliseconds = filterMs / times.Count, meanRasterMilliseconds = rasterMs / times.Count,
                meanCompositeMilliseconds = compositeMs / times.Count, meanCopyMilliseconds = copyMs / times.Count });
        }
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "third_party"))) root = root.Parent;
        var directory = Path.Combine(root!.FullName, "artifacts", "validation", "video-interaction-performance");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "cpu-results.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
    }

    // 각 표본의 캔버스·시간·레이어 순서를 동일하게 유지합니다.
    private static VideoTimelineProject Project(int width, int height, Guid track, IReadOnlyList<VideoEffect> effects) =>
        new(Guid.NewGuid(), 7, new(width, height), [], TimeSpan.Zero, 80, effects: effects,
            effectTracks: [new(track, "효과")], retainedCanvasBounds: new(0, 0, width, height));
}
