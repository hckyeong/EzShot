using System.Runtime.InteropServices;
using System.Diagnostics;
using EzShot.Core.VideoEditing;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

// 호출자는 원본 비트맵을 갱신 완료까지 보존하며 이 클래스는 원본을 해제하지 않습니다.
// 갱신 및 해제는 직렬 호출해야 하며 취소된 갱신은 다음 호출에서 전체를 다시 확인합니다.
public sealed partial class VideoInteractionRenderer : IDisposable
{
    public const int TileSize = 256;
    private readonly IReadOnlyDictionary<Guid, SKBitmap> _sources;
    private readonly IReadOnlyDictionary<Guid, (int Width, int Height)>? _sourceDisplaySizes;
    private readonly double _sx, _sy;
    private readonly TimeSpan _time;
    private readonly Dictionary<VideoInteractionTileKey, byte[]> _tiles = [];
    private readonly Dictionary<Guid, EffectCache> _effects = [];
    private readonly Dictionary<Guid, SKRectI> _mosaicChanges = [];
    private List<Layer> _previous = [];
    private VideoCanvasBounds? _previousBounds;
    private string? _background;
    private bool _disposed;
    private long _renderedPixels, _filteredPixels;
    private long _filterTicks, _effectRasterTicks, _compositeTicks, _tileCopyTicks;
    private sealed record Layer(Guid Id, VideoPlacement? Placement, VideoEffect? Effect, SKRectI Bounds, SKRectI Input);
    private sealed class EffectCache : IDisposable
    {
        public SKRectI Bounds { get; }
        public SKBitmap Bitmap { get; }
        public SKImage Image { get; private set; }

        // 수정 가능한 효과 비트맵에서 프레임당 한 번만 읽기 전용 이미지를 만듭니다.
        public EffectCache(SKRectI bounds, SKBitmap bitmap) { Bounds = bounds; Bitmap = bitmap; Image = SKImage.FromBitmap(bitmap); }

        // 부분 변경 후 다음 타일들이 같은 최신 이미지를 공유하도록 교체합니다.
        public void RefreshImage() { Image.Dispose(); Image = SKImage.FromBitmap(Bitmap); }

        // 효과 캐시가 소유한 이미지와 비트맵을 함께 해제합니다.
        public void Dispose() { Image.Dispose(); Bitmap.Dispose(); }
    }

    // 현재 시각과 원본 참조만 고정하고 첫 갱신에서 필요한 타일을 만듭니다.
    public VideoInteractionRenderer(VideoTimelineProject basis, IReadOnlyDictionary<Guid, SKBitmap> sources, double scaleX, double scaleY,
        IReadOnlyDictionary<Guid, (int Width, int Height)>? sourceDisplaySizes = null)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(sources);
        _ = EstimateRequiredBytes(basis, scaleX, scaleY);
        _sources = new Dictionary<Guid, SKBitmap>(sources);
        _sourceDisplaySizes = sourceDisplaySizes is null ? null : new Dictionary<Guid, (int Width, int Height)>(sourceDisplaySizes);
        _sx = scaleX; _sy = scaleY; _time = basis.Playhead;
    }

    // 호출자가 원본 외의 타일·효과 캐시와 임시 버퍼를 사전에 예약할 수 있도록 상한을 계산합니다.
    public static long EstimateRequiredBytes(VideoTimelineProject project, double scaleX, double scaleY)
    {
        if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY) || scaleX <= 0 || scaleY <= 0)
            throw new ArgumentOutOfRangeException(nameof(scaleX));
        var canvas = PixelBounds(project.CanvasBounds.X, project.CanvasBounds.Y, project.CanvasBounds.Width,
            project.CanvasBounds.Height, scaleX, scaleY);
        long pixels = (long)(canvas.Width + 2L * TileSize) * (canvas.Height + 2L * TileSize);
        if (pixels > 67_108_864) throw new ArgumentOutOfRangeException(nameof(project), "미리보기 캔버스가 메모리 상한을 초과합니다.");
        long result = checked(pixels * 16);
        foreach (var effect in VideoTimelineLayout.GetActiveEffects(project, project.Playhead))
        {
            var margin = effect.Kind == VideoEffectKind.Blur ? effect.Style.Strength * 3 : effect.Style.StrokeWidth * 5 + 2;
            var region = Intersect(canvas, PixelBounds(effect.X - margin, effect.Y - margin,
                effect.Width + margin * 2, effect.Height + margin * 2, scaleX, scaleY));
            result = checked(result + (long)region.Width * region.Height * 24);
        }
        return result;
    }

    // 변경 전후 경계와 하위 픽셀 영향을 전파하고 실제로 달라진 타일만 반환합니다.
    public VideoInteractionFrame Update(VideoTimelineProject draft, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _ = EstimateRequiredBytes(draft, _sx, _sy);
        cancellationToken.ThrowIfCancellationRequested();
        var bounds = draft.CanvasBounds;
        var canvas = PixelBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height, _sx, _sy);
        var layers = GetLayers(draft, canvas);
        var full = _previousBounds is null || _background != draft.BackgroundColor ||
            !_previous.Select(l => l.Id).SequenceEqual(layers.Select(l => l.Id));
        var dirty = new List<SKRectI>();
        if (full) { dirty.Add(canvas); ClearEffects(); }
        else
        {
            var previousCanvas = PixelBounds(_previousBounds!.X, _previousBounds.Y, _previousBounds.Width, _previousBounds.Height, _sx, _sy);
            AddOutside(dirty, previousCanvas, canvas);
            AddOutside(dirty, canvas, previousCanvas);
            for (var i = 0; i < layers.Count; i++)
            {
                var layer = layers[i]; var old = _previous[i];
                var changed = layer != old;
                if (changed) { dirty.Add(old.Bounds); dirty.Add(layer.Bounds); }
                if (layer.Effect is not null && (changed || (layer.Effect.Kind is VideoEffectKind.Mosaic or VideoEffectKind.Blur) &&
                    dirty.Any(r => Intersects(r, layer.Input))))
                {
                    if (!changed && layer.Effect.Kind == VideoEffectKind.Mosaic && _effects.ContainsKey(layer.Id))
                    {
                        var affected = dirty.Where(r => Intersects(r, layer.Input)).Select(r => Intersect(r, layer.Input))
                            .Aggregate((a, b) => new SKRectI(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom)));
                        var aligned = AlignMosaicBlocks(affected, layer);
                        _mosaicChanges[layer.Id] = aligned;
                        dirty.Add(aligned);
                    }
                    else
                    {
                        if (_effects.Remove(layer.Id, out var cache)) cache.Dispose();
                        dirty.Add(layer.Bounds);
                    }
                }
            }
        }
        var keys = TileKeys(canvas).ToHashSet();
        var removed = _tiles.Keys.Where(k => !keys.Contains(k)).ToArray();
        var output = new List<VideoInteractionTile>();
        var pending = new Dictionary<VideoInteractionTileKey, byte[]>();
        _renderedPixels = 0; _filteredPixels = 0;
        _filterTicks = 0; _effectRasterTicks = 0; _compositeTicks = 0; _tileCopyTicks = 0;
        try
        {
            foreach (var key in keys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tileBounds = new SKRectI(key.X * TileSize, key.Y * TileSize, (key.X + 1) * TileSize, (key.Y + 1) * TileSize);
                if (_tiles.ContainsKey(key) && !dirty.Any(r => Intersects(r, tileBounds))) continue;
                using var tile = Compose(tileBounds, layers.Count, layers, canvas, draft.BackgroundColor, cancellationToken);
                var copyStarted = Stopwatch.GetTimestamp();
                var bytes = new byte[TileSize * TileSize * 4];
                Marshal.Copy(tile.GetPixels(), bytes, 0, bytes.Length);
                _tileCopyTicks += Stopwatch.GetTimestamp() - copyStarted;
                if (_tiles.TryGetValue(key, out var old) && bytes.AsSpan().SequenceEqual(old)) continue;
                pending.Add(key, bytes);
                output.Add(new(key.X, key.Y, TileSize, TileSize, bytes));
            }
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var key in removed) _tiles.Remove(key);
            foreach (var item in pending) _tiles[item.Key] = item.Value;
            _previous = layers; _previousBounds = bounds; _background = draft.BackgroundColor;
            return new(bounds, output, removed, (long)output.Count * TileSize * TileSize, _renderedPixels, _filteredPixels)
            {
                FilterMilliseconds = _filterTicks * 1000.0 / Stopwatch.Frequency,
                EffectRasterMilliseconds = _effectRasterTicks * 1000.0 / Stopwatch.Frequency,
                CompositeMilliseconds = _compositeTicks * 1000.0 / Stopwatch.Frequency,
                TileCopyMilliseconds = _tileCopyTicks * 1000.0 / Stopwatch.Frequency
            };
        }
        catch { _previousBounds = null; ClearEffects(); throw; }
    }

    // 공통 시간축과 레이어 순서로 영상 및 효과의 실제 픽셀 경계를 계산합니다.
    private List<Layer> GetLayers(VideoTimelineProject project, SKRectI canvas)
    {
        var clips = VideoTimelineLayout.GetActiveClips(project, _time);
        var effects = VideoTimelineLayout.GetActiveEffects(project, _time);
        var result = new List<Layer>();
        foreach (var id in project.LayerOrder)
        {
            foreach (var clip in clips.Where(c => c.TrackId == id))
            {
                var placement = project.Placements.Single(p => p.Id == clip.PlacementId);
                if (!_sources.TryGetValue(placement.Id, out var source)) throw new ArgumentException("현재 영상의 원본 프레임이 없습니다.");
                var size = _sourceDisplaySizes is not null && _sourceDisplaySizes.TryGetValue(placement.Id, out var original)
                    ? original : (Width: source.Width, Height: source.Height);
                var content = VideoTimelineLayout.GetContentBounds(placement, size.Width, size.Height);
                var r = PixelBounds(content.X, content.Y, content.Width, content.Height, _sx, _sy);
                result.Add(new(clip.Id, content, null, r, r));
            }
            foreach (var effect in effects.Where(e => e.TrackId == id && e.Style.Opacity > 0))
            {
                var region = effect.Kind is VideoEffectKind.Blur or VideoEffectKind.Mosaic;
                var margin = region ? 0 : effect.Style.StrokeWidth * 5 + 2;
                var r = Intersect(canvas, PixelBounds(effect.X - margin, effect.Y - margin,
                    effect.Width + 2 * margin, effect.Height + 2 * margin, _sx, _sy));
                var px = effect.Kind == VideoEffectKind.Blur ? (int)Math.Min(canvas.Width, Math.Ceiling(Math.Max(.01, effect.Style.Strength * _sx) * 3)) : 0;
                var py = effect.Kind == VideoEffectKind.Blur ? (int)Math.Min(canvas.Height, Math.Ceiling(Math.Max(.01, effect.Style.Strength * _sy) * 3)) : 0;
                var input = new SKRectI((int)Math.Max(canvas.Left, (long)r.Left - px), (int)Math.Max(canvas.Top, (long)r.Top - py),
                    (int)Math.Min(canvas.Right, (long)r.Right + px), (int)Math.Min(canvas.Bottom, (long)r.Bottom + py));
                if (r.Width == 0 || r.Height == 0) input = r;
                result.Add(new(effect.Id, null, effect, r, input));
            }
        }
        return result;
    }

    // 지정 영역 아래의 정지 원본과 효과 캐시를 메모리에서 순서대로 합성합니다.
    private SKBitmap Compose(SKRectI region, int count, List<Layer> layers, SKRectI canvasBounds, string background, CancellationToken token)
    {
        var started = Stopwatch.GetTimestamp();
        var nestedTicks = 0L;
        var bitmap = new SKBitmap(region.Width, region.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            _renderedPixels += (long)region.Width * region.Height;
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(-region.Left, -region.Top);
            canvas.ClipRect(canvasBounds);
            canvas.DrawColor(SKColor.Parse(background));
            using var paint = new SKPaint { IsAntialias = false };
            for (var i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var layer = layers[i];
                if (!Intersects(region, layer.Bounds)) continue;
                if (layer.Placement is { } p)
                {
                    var source = _sources[p.Id]; var crop = p.Crop ?? new();
                    var src = new SKRect((float)(crop.Left * source.Width), (float)(crop.Top * source.Height),
                        (float)(crop.Right * source.Width), (float)(crop.Bottom * source.Height));
                    var dst = new SKRect((float)(p.X * _sx), (float)(p.Y * _sy), (float)((p.X + p.Width) * _sx), (float)((p.Y + p.Height) * _sy));
                    using var image = SKImage.FromBitmap(source);
                    canvas.DrawImage(image, src, dst, new SKSamplingOptions(SKFilterMode.Linear), paint);
                }
                else
                {
                    var effectStarted = Stopwatch.GetTimestamp();
                    var cache = GetEffect(i, layers, canvasBounds, background, token);
                    nestedTicks += Stopwatch.GetTimestamp() - effectStarted;
                    canvas.DrawImage(cache.Image, cache.Bounds.Left, cache.Bounds.Top);
                }
            }
            canvas.Flush();
            _compositeTicks += Stopwatch.GetTimestamp() - started - nestedTicks;
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    // 도형 또는 하위 합성 픽셀을 사용하는 필터 결과를 영향 범위별로 캐시합니다.
    private EffectCache GetEffect(int index, List<Layer> layers, SKRectI canvas, string background, CancellationToken token)
    {
        var layer = layers[index];
        if (_effects.TryGetValue(layer.Id, out var existing))
        {
            if (_mosaicChanges.Remove(layer.Id, out var changed))
            {
                using var patch = RasterEffect(layer.Effect!, changed);
                using var below = Compose(changed, index, layers, canvas, background, token);
                var filterStarted = Stopwatch.GetTimestamp();
                ApplyFilter(below, patch, 0, 0, layer.Effect!, token);
                _filterTicks += Stopwatch.GetTimestamp() - filterStarted;
                _filteredPixels += (long)changed.Width * changed.Height;
                using (var drawing = new SKCanvas(existing.Bitmap))
                {
                    using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
                    drawing.DrawBitmap(patch, changed.Left - existing.Bounds.Left, changed.Top - existing.Bounds.Top, paint);
                    drawing.Flush();
                }
                existing.RefreshImage();
            }
            return existing;
        }
        var effect = layer.Effect!; var r = layer.Bounds;
        var bitmap = RasterEffect(effect, r);
        try
        {
            if (effect.Kind is VideoEffectKind.Blur or VideoEffectKind.Mosaic)
            {
                using var below = Compose(layer.Input, index, layers, canvas, background, token);
                var filterStarted = Stopwatch.GetTimestamp();
                ApplyFilter(below, bitmap, r.Left - layer.Input.Left, r.Top - layer.Input.Top, effect, token);
                _filterTicks += Stopwatch.GetTimestamp() - filterStarted;
                _filteredPixels += (long)below.Width * below.Height;
            }
            token.ThrowIfCancellationRequested();
            var value = new EffectCache(r, bitmap); _effects.Add(layer.Id, value); return value;
        }
        catch { bitmap.Dispose(); throw; }
    }

    // 공용 래스터를 필요한 효과 부분에만 그려 기존 마스크 경계를 유지합니다.
    private SKBitmap RasterEffect(VideoEffect effect, SKRectI region)
    {
        var started = Stopwatch.GetTimestamp();
        var bitmap = new SKBitmap(region.Width, region.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            using var drawing = new SKCanvas(bitmap);
            drawing.Clear(SKColors.Transparent);
            drawing.Translate((float)(effect.X * _sx - region.Left), (float)(effect.Y * _sy - region.Top));
            drawing.Scale((float)_sx, (float)_sy);
            ShareXSceneRenderer.DrawVideoEffect(drawing, bitmap, effect);
            drawing.Flush();
            _effectRasterTicks += Stopwatch.GetTimestamp() - started;
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    // 모자이크의 원래 잘린 영역 원점에 맞춰 변경 블록을 확장합니다.
    private SKRectI AlignMosaicBlocks(SKRectI changed, Layer layer)
    {
        var width = Math.Clamp((int)Math.Round(layer.Effect!.Style.Strength * _sx), 1, 1024);
        var height = Math.Clamp((int)Math.Round(layer.Effect.Style.Strength * _sy), 1, 1024);
        var r = layer.Bounds;
        return new(r.Left + (changed.Left - r.Left) / width * width, r.Top + (changed.Top - r.Top) / height * height,
            (int)Math.Min(r.Right, r.Left + ((long)changed.Right - r.Left + width - 1) / width * width),
            (int)Math.Min(r.Bottom, r.Top + ((long)changed.Bottom - r.Top + height - 1) / height * height));
    }

    // 외부 좌표가 픽셀 정수 범위를 벗어나기 전에 명시적으로 거부합니다.
    private static SKRectI PixelBounds(double x, double y, double width, double height, double sx, double sy)
    {
        var l = Math.Floor(x * sx); var t = Math.Floor(y * sy);
        var r = Math.Ceiling((x + width) * sx); var b = Math.Ceiling((y + height) * sy);
        if (!double.IsFinite(l + t + r + b) || l < int.MinValue + TileSize || t < int.MinValue + TileSize ||
            r > int.MaxValue - TileSize || b > int.MaxValue - TileSize || r - l > int.MaxValue || b - t > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(width));
        return new((int)l, (int)t, (int)r, (int)b);
    }

    // 겹치지 않는 경계는 크기 0으로 정규화합니다.
    private static SKRectI Intersect(SKRectI a, SKRectI b) => new(Math.Max(a.Left, b.Left), Math.Max(a.Top, b.Top),
        Math.Max(Math.Max(a.Left, b.Left), Math.Min(a.Right, b.Right)), Math.Max(Math.Max(a.Top, b.Top), Math.Min(a.Bottom, b.Bottom)));

    // 음수 세계 좌표에도 같은 반열린 영역 겹침 판정을 사용합니다.
    private static bool Intersects(SKRectI a, SKRectI b) => a.Width > 0 && a.Height > 0 && b.Width > 0 && b.Height > 0 &&
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    // 캔버스 확장과 축소 시 공통 내부 영역을 제외한 가장자리만 무효화합니다.
    private static void AddOutside(List<SKRectI> result, SKRectI source, SKRectI other)
    {
        if (!Intersects(source, other)) { result.Add(source); return; }
        var common = Intersect(source, other);
        result.Add(new(source.Left, source.Top, source.Right, common.Top));
        result.Add(new(source.Left, common.Bottom, source.Right, source.Bottom));
        result.Add(new(source.Left, common.Top, common.Left, common.Bottom));
        result.Add(new(common.Right, common.Top, source.Right, common.Bottom));
    }

    // 음수 좌표를 내림하여 고정 세계 격자에 속한 타일을 열거합니다.
    private static IEnumerable<VideoInteractionTileKey> TileKeys(SKRectI r)
    {
        if (r.Width <= 0 || r.Height <= 0) yield break;
        for (var y = (int)Math.Floor((double)r.Top / TileSize); y <= (int)Math.Floor((double)(r.Bottom - 1) / TileSize); y++)
            for (var x = (int)Math.Floor((double)r.Left / TileSize); x <= (int)Math.Floor((double)(r.Right - 1) / TileSize); x++) yield return new(x, y);
    }

    // 렌더러가 소유한 효과 캐시만 해제합니다.
    private void ClearEffects() { foreach (var value in _effects.Values) value.Dispose(); _effects.Clear(); _mosaicChanges.Clear(); }

    // 호출자가 제공한 소스와 반환된 프레임은 보존하고 내부 캐시 참조를 해제합니다.
    public void Dispose() { if (_disposed) return; _disposed = true; ClearEffects(); _tiles.Clear(); _filterInput = []; _filterPlane = []; }
}
