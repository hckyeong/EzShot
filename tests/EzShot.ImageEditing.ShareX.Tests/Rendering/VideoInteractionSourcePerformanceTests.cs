using System.Diagnostics;
using System.Text.Json;
using EzShot.Core.VideoEditing;
using EzShot.ImageEditing.ShareX.Rendering;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests.Rendering;

public sealed class VideoInteractionSourcePerformanceTests
{
    // 선택 실행에서 실제 원본 이동·크기·자르기와 중첩 효과의 CPU 지연 분포를 측정합니다.
    [Fact]
    [Trait("Category", "VideoInteractionSourcePerformance")]
    public void MeasureSourceInteractionMatrix()
    {
        if (Environment.GetEnvironmentVariable("EZSHOT_VIDEO_INTERACTION_EXTENDED") != "1") return;
        var sizes = new List<(int Width, int Height)> { (1920, 1080), (3840, 2160) };
        if (Environment.GetEnvironmentVariable("EZSHOT_VIDEO_INTERACTION_8K") == "1") sizes.Add((7680, 4320));
        var seconds = Number("EZSHOT_VIDEO_INTERACTION_SECONDS", 0);
        var repeats = Math.Max(1, (int)Number("EZSHOT_VIDEO_INTERACTION_REPEATS", 1));
        var samples = Math.Max(1, (int)Number("EZSHOT_VIDEO_INTERACTION_SAMPLES", 12));
        var results = new List<object>();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "third_party"))) root = root.Parent;
        var directory = Path.Combine(root!.FullName, "artifacts", "validation", "video-interaction-performance");
        Directory.CreateDirectory(directory);
        foreach (var (width, height) in sizes)
        foreach (var sourceCount in new[] { 1, 4 })
        {
            var sources = Enumerable.Range(0, sourceCount).Select(index => Pattern(width, height, index)).ToArray();
            try
            {
                foreach (var operation in new[] { "이동", "크기", "자르기" })
                foreach (var kind in new VideoEffectKind?[] { null, VideoEffectKind.Mosaic, VideoEffectKind.Blur })
                foreach (var effectCount in kind is null ? new[] { 0 } : new[] { 1, 4 })
                foreach (var full in kind is null ? new[] { false } : new[] { false, true })
                for (var repeat = 0; repeat < repeats; repeat++)
                {
                    var trackIds = Enumerable.Range(0, sourceCount).Select(_ => Guid.NewGuid()).ToArray();
                    var placements = Enumerable.Range(0, sourceCount).Select(index => new VideoPlacement(Guid.NewGuid(),
                        sourceCount == 1 ? 0 : index % 2 * width / 2, sourceCount == 1 ? 0 : index / 2 * height / 2,
                        sourceCount == 1 ? width : width / 2, sourceCount == 1 ? height : height / 2)).ToArray();
                    var clips = placements.Select((p, i) => new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero,
                        TimeSpan.FromSeconds(1), TrackId: trackIds[i], PlacementId: p.Id)).ToArray();
                    var tracks = trackIds.Select(id => new VideoTimelineTrack(id, "영상")).ToArray();
                    var effectTracks = Enumerable.Range(0, effectCount).Select(_ => new VideoEffectTrack(Guid.NewGuid(), "효과")).ToArray();
                    var effects = effectTracks.Select(t => new VideoEffect(Guid.NewGuid(), t.Id, kind!.Value, TimeSpan.Zero, TimeSpan.FromSeconds(1),
                        0, 0, full ? width : width / 4, full ? height : height / 4, new(Strength: 16, Opacity: .8))).ToArray();
                    var basis = new VideoTimelineProject(Guid.NewGuid(), 7, new(width, height), clips, TimeSpan.Zero, 80, tracks, placements,
                        effects: effects, effectTracks: effectTracks);
                    var map = placements.Select((p, i) => (p.Id, Source: sources[i])).ToDictionary(p => p.Id, p => p.Source);
                    using var renderer = new VideoInteractionRenderer(basis, map, 1, 1);
                    var watch = Stopwatch.StartNew(); renderer.Update(basis); var first = watch.Elapsed.TotalMilliseconds;
                    var times = new List<double>(); long rendered = 0, filtered = 0, tiles = 0;
                    double filterMs = 0, compositeMs = 0, copyMs = 0;
                    var duration = Stopwatch.StartNew();
                    for (var index = 0; index < samples || seconds > 0 && duration.Elapsed.TotalSeconds < seconds; index++)
                    {
                        var offset = 1 + index % 31;
                        var original = placements[0];
                        var next = operation switch
                        {
                            "이동" => original with { X = original.X + offset, Y = original.Y + offset / 2.0 },
                            "크기" => original with { Width = original.Width + offset, Height = original.Height + offset },
                            _ => original with { Crop = new(offset / 256.0, offset / 512.0, 1, 1) }
                        };
                        var changed = placements.ToArray(); changed[0] = next;
                        var draft = new VideoTimelineProject(basis.ProjectId, 7, basis.Settings, clips, TimeSpan.Zero, 80, tracks, changed,
                            effects: effects, effectTracks: effectTracks);
                        watch.Restart(); var frame = renderer.Update(draft); times.Add(watch.Elapsed.TotalMilliseconds);
                        rendered += frame.RenderedPixels; filtered += frame.FilteredPixels; tiles += frame.Tiles.Count;
                        filterMs += frame.FilterMilliseconds; compositeMs += frame.CompositeMilliseconds; copyMs += frame.TileCopyMilliseconds;
                    }
                    times.Sort();
                    results.Add(new { width, height, sourceCount, operation, kind = kind?.ToString() ?? "없음", effectCount, full, repeat,
                        sampleCount = times.Count, elapsedSeconds = duration.Elapsed.TotalSeconds, firstMilliseconds = first,
                        p50Milliseconds = Percentile(times, .5), p95Milliseconds = Percentile(times, .95),
                        p99Milliseconds = Percentile(times, .99), maxMilliseconds = times[^1],
                        meanRenderedPixels = rendered / times.Count, meanFilteredPixels = filtered / times.Count,
                        meanChangedTiles = tiles / (double)times.Count, meanFilterMilliseconds = filterMs / times.Count,
                        meanCompositeMilliseconds = compositeMs / times.Count, meanTileCopyMilliseconds = copyMs / times.Count });
                    File.WriteAllText(Path.Combine(directory, "source-results.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
                }
            }
            finally { foreach (var source in sources) source.Dispose(); }
        }
    }

    // 원본 크기의 색 경사와 반복 경계로 보간 및 필터가 실제 픽셀을 처리하도록 합니다.
    private static SKBitmap Pattern(int width, int height, int index)
    {
        var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            using var shader = SKShader.CreateLinearGradient(new(0, 0), new(width, height),
                [SKColors.DarkBlue, SKColors.Orange, SKColors.Green, SKColors.White], null, SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = shader };
            canvas.DrawPaint(paint);
            using var line = new SKPaint { Color = new SKColor((byte)(32 + index * 40), 80, 160), StrokeWidth = 7 };
            for (var x = 0; x < width; x += 127) canvas.DrawLine(x, 0, width - x, height, line);
            canvas.Flush();
        }
        bitmap.SetImmutable();
        return bitmap;
    }

    // 선택 실행의 숫자 설정은 유한한 비음수 범위만 허용합니다.
    private static double Number(string name, double fallback) => double.TryParse(Environment.GetEnvironmentVariable(name),
        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) && value >= 0
        ? value : fallback;

    // 정렬된 표본에서 보수적인 상위 순위 백분위 지연을 반환합니다.
    private static double Percentile(List<double> sorted, double percentile) => sorted[Math.Clamp((int)Math.Ceiling(sorted.Count * percentile) - 1, 0, sorted.Count - 1)];
}
