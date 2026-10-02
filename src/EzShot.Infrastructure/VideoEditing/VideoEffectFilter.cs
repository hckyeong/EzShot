using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EzShot.Core.VideoEditing;

namespace EzShot.Infrastructure.VideoEditing;

public delegate void VideoEffectRasterizer(VideoEffect effect, int width, int height, double scaleX, double scaleY,
    double offsetX, double offsetY, string path);

// 프로세스가 사용하는 작은 도형 PNG만 보관하고 종료 뒤 일괄 해제합니다.
public sealed class VideoEffectResources : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "EzShot-effects-" + Guid.NewGuid().ToString("N"));
    private readonly VideoEffectRasterizer _rasterizer;
    private readonly Dictionary<string, (string Path, long Size)> _files = new();
    private readonly List<string> _transientFiles = [];
    private long _bytes;
    private bool _disposed;

    // 이미지 엔진을 직접 참조하지 않고 호스트가 제공하는 도형 렌더러를 사용합니다.
    public VideoEffectResources(VideoEffectRasterizer rasterizer) => _rasterizer = rasterizer;

    // 이전 디코더가 종료된 시점에만 오래된 자원을 정리하여 열린 입력을 보존합니다.
    public void BeginBatch()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (var path in _transientFiles) File.Delete(path);
        _transientFiles.Clear();
        if (_files.Count < 128 && _bytes < 256L * 1024 * 1024) return;
        foreach (var file in _files.Values) File.Delete(file.Path);
        _files.Clear();
        _bytes = 0;
    }

    // 시간과 식별자가 같은 모양의 자원 재사용을 막지 않도록 실제 픽셀 속성으로 키를 만듭니다.
    internal string Get(VideoEffect effect, int width, int height, double sx, double sy, double ox, double oy)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var value = JsonSerializer.Serialize(new { effect.Kind, effect.Width, effect.Height, effect.Style, effect.FlipX, effect.FlipY, width, height, sx, sy, ox, oy });
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        if (_files.TryGetValue(key, out var existing)) return existing.Path;
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, key + ".png");
        _rasterizer(effect, width, height, sx, sy, ox, oy, path);
        var size = new FileInfo(path).Length;
        if (_files.Count < 128 && size <= 256L * 1024 * 1024 - _bytes)
        {
            _files.Add(key, (path, size));
            _bytes += size;
        }
        else _transientFiles.Add(path);
        return path;
    }

    // 임대한 모든 FFmpeg 작업이 끝난 뒤 이 인스턴스가 만든 전용 경로만 삭제합니다.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        _files.Clear();
        _transientFiles.Clear();
    }
}

public static class VideoEffectFilter
{
    // 검증된 ARGB 색상을 FFmpeg의 RGBA 색상으로 변환합니다.
    public static string Background(string argb) => argb.Equals("#FF000000", StringComparison.OrdinalIgnoreCase)
        ? "black" : "0x" + argb.Substring(3, 6) + argb.Substring(1, 2);

    // 같은 출력 프레임의 아래 합성 화면에 효과 트랙 순서를 적용하는 공통 그래프를 만듭니다.
    public static string Append(StringBuilder graph, List<string> args, string source,
        VideoTimelineProject project, long startFrame, long frames, int width, int height, int numerator, int denominator,
        int inputIndex, VideoEffectResources resources, double? scaleX = null, double? scaleY = null, Guid? effectTrackId = null)
    {
        var sx = scaleX ?? (double)width / project.CanvasBounds.Width;
        var sy = scaleY ?? (double)height / project.CanvasBounds.Height;
        var tracks = project.EffectTracks.ToDictionary(t => t.Id);
        var active = project.LayerOrder.Where(id => tracks.TryGetValue(id, out var track) && track.IsVisible &&
            (effectTrackId is null || effectTrackId == id)).SelectMany(id => project.Effects.Where(e => e.TrackId == id && e.IsVisible &&
            Frame(e.Start, numerator, denominator) <= startFrame && Frame(e.End, numerator, denominator) > startFrame));
        var index = 0;
        foreach (var effect in active)
        {
            if (effect.Style.Opacity <= 0) continue;
            var region = effect.Kind is VideoEffectKind.Blur or VideoEffectKind.Mosaic;
            var margin = region ? 0 : effect.Style.StrokeWidth * 5 + 2;
            var ex = (effect.X - project.CanvasBounds.X) * sx;
            var ey = (effect.Y - project.CanvasBounds.Y) * sy;
            var x = (int)Math.Clamp(Math.Floor(ex - margin * sx), 0, width);
            var y = (int)Math.Clamp(Math.Floor(ey - margin * sy), 0, height);
            var right = (int)Math.Clamp(Math.Ceiling(ex + (effect.Width + margin) * sx), 0, width);
            var bottom = (int)Math.Clamp(Math.Ceiling(ey + (effect.Height + margin) * sy), 0, height);
            var w = right - x;
            var h = bottom - y;
            if (w <= 0 || h <= 0) continue;
            var prefix = "fx" + inputIndex + "_" + index++;
            var png = resources.Get(effect, w, h, sx, sy, ex - x, ey - y);
            args.AddRange(["-loop", "1", "-framerate", $"{numerator}/{denominator}", "-i", png]);
            graph.Append('[').Append(inputIndex++).Append(":v]trim=end_frame=").Append(frames)
                .Append(",setpts=PTS-STARTPTS,format=rgba[").Append(prefix).Append("png];");
            if (region)
            {
                var strengthX = Math.Max(.01, effect.Style.Strength * sx);
                var strengthY = Math.Max(.01, effect.Style.Strength * sy);
                var padX = effect.Kind == VideoEffectKind.Blur ? (int)Math.Min(width, Math.Ceiling(strengthX * 3)) : 0;
                var padY = effect.Kind == VideoEffectKind.Blur ? (int)Math.Min(height, Math.Ceiling(strengthY * 3)) : 0;
                var cx = Math.Max(0, x - padX); var cy = Math.Max(0, y - padY);
                var cw = Math.Min(width, right + padX) - cx; var ch = Math.Min(height, bottom + padY) - cy;
                graph.Append('[').Append(source).Append("]format=rgba,split=2[").Append(prefix).Append("base][").Append(prefix).Append("work];[")
                    .Append(prefix).Append("work]crop=").Append(cw).Append(':').Append(ch).Append(':').Append(cx).Append(':').Append(cy).Append(',');
                if (effect.Kind == VideoEffectKind.Blur)
                    graph.Append("gblur=sigma=").Append(N(Math.Min(1024, strengthX))).Append(":sigmaV=").Append(N(Math.Min(1024, strengthY)));
                else graph.Append("pixelize=width=").Append(Math.Clamp((int)Math.Round(strengthX), 1, 1024))
                    .Append(":height=").Append(Math.Clamp((int)Math.Round(strengthY), 1, 1024));
                graph.Append(",crop=").Append(w).Append(':').Append(h).Append(':').Append(x - cx).Append(':').Append(y - cy)
                    .Append(",format=rgb24[").Append(prefix).Append("filtered];[").Append(prefix).Append("png]alphaextract[").Append(prefix).Append("mask];[")
                    .Append(prefix).Append("filtered][").Append(prefix).Append("mask]alphamerge=shortest=1[").Append(prefix).Append("overlay];[")
                    .Append(prefix).Append("base][").Append(prefix).Append("overlay]");
            }
            else graph.Append('[').Append(source).Append("][").Append(prefix).Append("png]");
            graph.Append("overlay=x=").Append(x).Append(":y=").Append(y)
                .Append(":format=rgb:alpha=straight:eof_action=pass:repeatlast=0[").Append(prefix).Append("out];");
            source = prefix + "out";
        }
        return source;
    }

    // 출력 시간 경계를 미리보기와 같은 프레임 격자로 맞춥니다.
    private static long Frame(TimeSpan time, int numerator, int denominator) => VideoEffectTiming.GetBoundaryFrame(time, numerator, denominator);

    // 필터 수치에 운영체제의 소수점 문화권이 섞이지 않도록 합니다.
    private static string N(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);
}
