using System.Globalization;
using System.Text;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;

namespace EzShot.Infrastructure.Tests.Reference;

// 이전 제품의 합성 명령은 회귀·성능 비교에만 남기고 제품에서 호출하지 않습니다.
internal static class LegacyCompositionVideo
{
    private const int CompositionBatchSize = 4;
    internal sealed record CompositionInterval(long StartFrame, long Frames, IReadOnlyList<VideoTimelineClip> Clips);
    internal sealed record CompositionLayerBatch(IReadOnlyList<VideoTimelineClip> Clips, Guid? EffectTrackId = null);

    // 공통 레이어 순서를 유지하며 효과 경계와 네 영상 제한에서 합성 작업을 나눕니다.
    internal static IReadOnlyList<CompositionLayerBatch> BuildCompositionLayerBatches(VideoTimelineProject project,
        CompositionInterval interval, int numerator, int denominator)
    {
        var result = new List<CompositionLayerBatch>();
        var pending = new List<VideoTimelineClip>();
        var effectTracks = project.EffectTracks.Where(t => t.IsVisible).Select(t => t.Id).ToHashSet();
        foreach (var layer in project.LayerOrder)
        {
            if (effectTracks.Contains(layer) && project.Effects.Any(e => e.TrackId == layer && e.IsVisible && e.Style.Opacity > 0 &&
                VideoEffectTiming.GetBoundaryFrame(e.Start, numerator, denominator) <= interval.StartFrame &&
                VideoEffectTiming.GetBoundaryFrame(e.End, numerator, denominator) > interval.StartFrame))
            {
                if (pending.Count > 0) { result.Add(new(pending.ToArray())); pending.Clear(); }
                if (result.Count == 0) result.Add(new([]));
                result.Add(new([], layer));
            }
            foreach (var clip in interval.Clips.Where(c => c.TrackId == layer))
            {
                pending.Add(clip);
                if (pending.Count == CompositionBatchSize) { result.Add(new(pending.ToArray())); pending.Clear(); }
            }
        }
        if (pending.Count > 0) result.Add(new(pending.ToArray()));
        if (result.Count == 0) result.Add(new([]));
        return result;
    }

    // 모든 클립 경계를 같은 출력 프레임 격자에 맞춘 뒤 동시에 활성인 구간으로 나눈다.
    internal static IReadOnlyList<CompositionInterval> CalculateCompositionIntervals(VideoTimelineProject project, int numerator, int denominator)
    {
        var ranges = project.Clips.Select(clip => (Clip: clip,
            Start: QuantizeCompositionTime(VideoTimelineLayout.GetClipStart(project, clip), numerator, denominator),
            End: QuantizeCompositionTime(VideoTimelineLayout.GetClipEnd(project, clip), numerator, denominator))).ToArray();
        var boundaries = ranges.SelectMany(range => new[] { range.Start, range.End })
            .Concat(project.Effects.SelectMany(effect => new[] { VideoEffectTiming.GetBoundaryFrame(effect.Start, numerator, denominator), VideoEffectTiming.GetBoundaryFrame(effect.End, numerator, denominator) }))
            .Append(QuantizeCompositionTime(VideoTimelineLayout.GetDuration(project), numerator, denominator)).Append(0L).Distinct().Order().ToArray();
        var order = project.LayerOrder.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        var result = new List<CompositionInterval>();
        for (var index = 1; index < boundaries.Length; index++)
        {
            var start = boundaries[index - 1];
            var end = boundaries[index];
            if (end <= start) continue;
            result.Add(new(start, end - start, ranges.Where(range => range.Start <= start && range.End > start)
                .OrderBy(range => order[range.Clip.TrackId]).Select(range => range.Clip).ToArray()));
        }
        return result;
    }

    // 시간 경계를 누적 오차 없이 정수 프레임 번호로 반올림한다.
    private static long QuantizeCompositionTime(TimeSpan time, int numerator, int denominator) =>
        checked((long)decimal.Round((decimal)time.Ticks * numerator / denominator / TimeSpan.TicksPerSecond,
            0, MidpointRounding.AwayFromZero));

    // 미리보기와 같은 절대 표본 격자로 원본을 선택한 뒤 기존 444 색 공간과 배율로 합성합니다.
    internal static IReadOnlyList<string> BuildCompositionVideoBatch(VideoTimelineProject project,
        IReadOnlyDictionary<Guid, VideoAsset> assets, CompositionInterval interval, IReadOnlyList<VideoTimelineClip> clips,
        string? previous, int width, int height, int numerator, int denominator, double scale, string output)
    {
        var args = CommonArguments();
        args.AddRange(["-copyts", "-start_at_zero"]);
        var graph = new StringBuilder();
        var input = 0;
        var seconds = (double)interval.Frames * denominator / numerator;
        if (previous is null)
            graph.Append($"color=c={VideoEffectFilter.Background(project.BackgroundColor)}:s={width}x{height}:r={numerator}/{denominator},format=yuv444p,trim=end_frame={interval.Frames},setpts=PTS-STARTPTS[b0];");
        else
        {
            args.AddRange(["-i", previous]);
            graph.Append("[0:v:0]setpts=PTS-STARTPTS,format=yuv444p[b0];");
            input++;
        }
        for (var index = 0; index < clips.Count; index++, input++)
        {
            var clip = clips[index];
            var asset = assets[clip.AssetId];
            var placement = project.Placements.Single(item => item.Id == clip.PlacementId);
            var speed = VideoTimelineLayout.GetEffectiveSpeed(project, clip);
            var outputTime = TimeSpan.FromTicks(checked((long)decimal.Round((decimal)interval.StartFrame * denominator * TimeSpan.TicksPerSecond / numerator)));
            var sourceStart = VideoTimelineLayout.GetSourceTime(project, clip, outputTime).TotalSeconds;
            // 이전 키프레임을 포함하고 컷을 입력 EOF로 만들지 않아 긴 VFR 간격에서도 표본을 보존합니다.
            var preroll = 2d * asset.FrameRateDenominator / asset.FrameRateNumerator;
            var seek = Math.Max(0, sourceStart - preroll);
            args.AddRange(["-ss", Number(seek), "-noaccurate_seek", "-i", asset.VideoPath]);
            var x = Math.Round((placement.X - project.CanvasBounds.X) * scale, MidpointRounding.AwayFromZero);
            var y = Math.Round((placement.Y - project.CanvasBounds.Y) * scale, MidpointRounding.AwayFromZero);
            var contentWidth = Math.Max(1, (int)Math.Round(placement.Width * scale, MidpointRounding.AwayFromZero));
            var contentHeight = Math.Max(1, (int)Math.Round(placement.Height * scale, MidpointRounding.AwayFromZero));
            // 회전 적용 뒤의 실제 표시 비율을 사용하여 비정방형 픽셀도 중앙에 정확히 배치한다.
            var sizing = placement.Stretch ? $"{contentWidth}:{contentHeight}" :
                $"w='max(1,round(if(gt(dar,{contentWidth}/{contentHeight}),{contentWidth},{contentHeight}*dar)))':h='max(1,round(if(gt(dar,{contentWidth}/{contentHeight}),{contentWidth}/dar,{contentHeight})))'";
            var overlayX = placement.Stretch ? Number(x) : $"{Number(x)}+({contentWidth}-overlay_w)/2";
            var overlayY = placement.Stretch ? Number(y) : $"{Number(y)}+({contentHeight}-overlay_h)/2";
            graph.Append('[').Append(input).Append(":v:0]settb=AVTB,setpts=(PTS-(")
                .Append(Number((double)(VideoPreviewCanonicalizer.SourceOriginTicks(clip) / TimeSpan.TicksPerSecond))).Append(")/TB)/").Append(Number(speed))
                .Append(",fps=").Append(numerator).Append('/').Append(denominator).Append(":start_time=")
                .Append(Number((double)interval.StartFrame * denominator / numerator)).Append(":eof_action=pass,trim=end_frame=").Append(interval.Frames)
                .Append(",setpts=PTS-STARTPTS")
                .Append(VideoCropFilter.Create(placement.Crop))
                .Append(",scale=").Append(sizing).Append(",setsar=1,format=yuv444p[v").Append(index).Append("];")
                .Append("[b").Append(index).Append("][v").Append(index).Append("]overlay=x=").Append(overlayX).Append(":y=").Append(overlayY)
                .Append(":format=yuv444:eof_action=pass:repeatlast=0[b").Append(index + 1).Append("];");
        }
        graph.Append("[b").Append(clips.Count).Append("]trim=end_frame=").Append(interval.Frames).Append(",setpts=PTS-STARTPTS,setsar=1[v]");
        args.AddRange(["-filter_complex", graph.ToString(), "-map", "[v]", "-an", "-c:v", "ffv1", "-threads:v", "1", "-pix_fmt", "yuv444p", "-t", Number(seconds), output]);
        return args;
    }
    // 이전 명령의 출력·진행률 설정을 그대로 보존합니다.
    private static List<string> CommonArguments() => ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-progress", "pipe:1", "-nostats"];
    // 문화권과 무관한 이전 필터 숫자 표기를 유지합니다.
    private static string Number(double value) => value.ToString("0.############", CultureInfo.InvariantCulture);
}
