using System.Globalization;
using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.VideoEditing;

// 기존 프로젝트의 시간·레이어 계약을 고정 ABI로 전달하며 픽셀 계산은 Rust가 소유합니다.
internal sealed class NativeVideoCompositionPlan
{
    internal NativeCompositionSettings Settings { get; }
    internal string[] Paths { get; }
    internal NativeCompositionVideoLayer[] Videos { get; }
    internal Effect[] Effects { get; }
    internal long TotalFrames { get; }

    // 공통 레이어 순서를 유지하며 내보내기의 명시 배율과 미리보기의 실제 출력 배율을 보존합니다.
    internal NativeVideoCompositionPlan(VideoTimelineProject project, IReadOnlyDictionary<Guid, string> paths, int width, int height, double? exportScale = null)
    {
        if (exportScale is { } scale && (!double.IsFinite(scale) || scale <= 0)) throw new ArgumentOutOfRangeException(nameof(exportScale));
        var bounds = project.CanvasBounds;
        if (!project.HasContent) bounds = new(0, 0, width, height);
        Settings = new() { Width = checked((uint)width), Height = checked((uint)height), Stride = checked((uint)width * 4),
            FrameRateNumerator = checked((uint)project.Settings.FrameRateNumerator), FrameRateDenominator = checked((uint)project.Settings.FrameRateDenominator),
            BoundsX = bounds.X, BoundsY = bounds.Y, BoundsWidth = exportScale is { } sx ? width / sx : bounds.Width,
            BoundsHeight = exportScale is { } sy ? height / sy : bounds.Height,
            BackgroundArgb = uint.Parse(project.BackgroundColor.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture) };
        // 빈 미리보기는 한 장을 제공하지만 내보내기는 실제 0프레임 구간을 보존해 거절합니다.
        TotalFrames = Math.Max(Math.Max(exportScale is null ? 1 : 0, Frame(VideoTimelineLayout.GetDuration(project))),
            project.Effects.Count == 0 ? 0 : project.Effects.Max(e => Boundary(e.End)));
        var sources = new List<string>();
        var indices = new Dictionary<Guid, uint>();
        var videos = new List<NativeCompositionVideoLayer>();
        var effects = new List<Effect>();
        foreach (var id in project.LayerOrder)
        {
            if (project.EffectTracks.FirstOrDefault(t => t.Id == id) is { } track)
            {
                if (track.IsVisible)
                    foreach (var effect in project.Effects.Where(e => e.TrackId == id && e.IsVisible && e.Style.Opacity > 0))
                        if (DescribeEffect(effect, (uint)videos.Count) is { } descriptor) effects.Add(descriptor);
                continue;
            }
            foreach (var clip in project.Clips.Where(c => c.TrackId == id))
            {
                long start = Frame(VideoTimelineLayout.GetClipStart(project, clip)), end = Frame(VideoTimelineLayout.GetClipEnd(project, clip));
                if (end <= start) continue;
                if (!indices.TryGetValue(clip.AssetId, out uint index))
                {
                    index = (uint)sources.Count; indices.Add(clip.AssetId, index); sources.Add(paths[clip.AssetId]);
                }
                var placement = project.Placements.Single(p => p.Id == clip.PlacementId);
                var crop = placement.Crop ?? new();
                videos.Add(new() { Source = index, Stretch = placement.Stretch ? 1u : 0u, StartFrame = start, EndFrame = end,
                    OriginTicks = (double)VideoPreviewCanonicalizer.SourceOriginTicks(clip), Speed = VideoTimelineLayout.GetEffectiveSpeed(project, clip),
                    X = placement.X, Y = placement.Y, Width = placement.Width, Height = placement.Height,
                    Left = crop.Left, Top = crop.Top, Right = crop.Right, Bottom = crop.Bottom });
            }
        }
        Paths = sources.ToArray(); Videos = videos.ToArray(); Effects = effects.ToArray();
    }

    // 기존 미리보기와 같은 정수 프레임 반올림을 적용합니다.
    internal long Frame(TimeSpan time) => checked((long)decimal.Round((decimal)time.Ticks * Settings.FrameRateNumerator /
        Settings.FrameRateDenominator / TimeSpan.TicksPerSecond, 0, MidpointRounding.AwayFromZero));

    // 효과 시작·끝은 실제 시각보다 이른 프레임에 표시하지 않도록 올림합니다.
    private long Boundary(TimeSpan time) => VideoEffectTiming.GetBoundaryFrame(time, checked((int)Settings.FrameRateNumerator), checked((int)Settings.FrameRateDenominator));

    // PNG 필터 경로와 동일한 여백·클리핑·강도 수치를 메모리 마스크 설정으로 변환합니다.
    private Effect? DescribeEffect(VideoEffect effect, uint beforeVideo)
    {
        double sx = Settings.Width / Settings.BoundsWidth, sy = Settings.Height / Settings.BoundsHeight;
        bool region = effect.Kind is VideoEffectKind.Mosaic or VideoEffectKind.Blur;
        double margin = region ? 0 : effect.Style.StrokeWidth * 5 + 2;
        double ex = (effect.X - Settings.BoundsX) * sx, ey = (effect.Y - Settings.BoundsY) * sy;
        int x = (int)Math.Clamp(Math.Floor(ex - margin * sx), 0, Settings.Width);
        int y = (int)Math.Clamp(Math.Floor(ey - margin * sy), 0, Settings.Height);
        int right = (int)Math.Clamp(Math.Ceiling(ex + (effect.Width + margin) * sx), 0, Settings.Width);
        int bottom = (int)Math.Clamp(Math.Ceiling(ey + (effect.Height + margin) * sy), 0, Settings.Height);
        long start = Boundary(effect.Start), end = Boundary(effect.End);
        if (right <= x || bottom <= y || end <= start) return null;
        double strengthX = Math.Max(.01, effect.Style.Strength * sx), strengthY = Math.Max(.01, effect.Style.Strength * sy);
        var settings = new NativeCompositionEffectSettings { BeforeVideo = beforeVideo,
            Kind = effect.Kind switch { VideoEffectKind.Mosaic => NativeCompositionEffectKind.Mosaic, VideoEffectKind.Blur => NativeCompositionEffectKind.Blur, _ => NativeCompositionEffectKind.Bitmap },
            X = (uint)x, Y = (uint)y, Width = (uint)(right - x), Height = (uint)(bottom - y), Stride = checked((uint)(right - x) * 4),
            StartFrame = start, EndFrame = end, SigmaX = Math.Min(1024, strengthX), SigmaY = Math.Min(1024, strengthY),
            BlockWidth = (uint)Math.Clamp(Math.Round(strengthX), 1, 1024), BlockHeight = (uint)Math.Clamp(Math.Round(strengthY), 1, 1024) };
        return new(effect, settings, sx, sy, ex - x, ey - y);
    }

    internal sealed record Effect(VideoEffect Source, NativeCompositionEffectSettings Settings, double ScaleX, double ScaleY, double OffsetX, double OffsetY);
}
