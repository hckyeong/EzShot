using System.Text.Json;

using EzShot.Core.VideoEditing;
namespace EzShot.Core.Tests.VideoEditing;

// 편집용 식별자와 픽셀·오디오를 만드는 연속 원본 구간을 분리합니다.
public static class ReferencePreviewCanonicalizer
{
    // 출력 시각 0에 대응하는 원본 시각을 반올림 없이 계산하여 트림 전후 같은 표본 위상을 유지합니다.
    public static decimal SourceOriginTicks(VideoTimelineClip clip) => (decimal)clip.SourceIn.Ticks -
        (decimal)clip.Start.Ticks * (decimal)clip.PlaybackSpeed;

    // 같은 트랙의 연속 원본만 합치고 겹침·반올림 오차가 있는 구간은 그대로 보존합니다.
    public static VideoTimelineProject Normalize(VideoTimelineProject project, bool audio = false)
    {
        var clips = new List<VideoTimelineClip>();
        foreach (var track in project.Tracks)
        {
            var ordered = project.Clips.Where(c => c.TrackId == track.Id).OrderBy(c => c.Start).ToArray();
            var overlaps = ordered.Zip(ordered.Skip(1)).Any(pair =>
                pair.First.Start + ReferenceTimelineLayout.GetClipBaseDuration(pair.First) > pair.Second.Start);
            if (overlaps) { clips.AddRange(project.Clips.Where(c => c.TrackId == track.Id)); continue; }
            foreach (var clip in ordered)
            {
                var previous = clips.LastOrDefault();
                if (previous is not null && CanMerge(project, previous, clip, audio))
                    clips[^1] = previous with { SourceOut = clip.SourceOut };
                else clips.Add(clip);
            }
        }
        return new(project.ProjectId, project.SchemaVersion, project.Settings, clips, project.Playhead,
            project.PixelsPerSecond, project.Tracks, project.Placements, project.CompositionView,
            project.Effects, project.EffectTracks, project.BackgroundColor, project.RetainedCanvasBounds, project.LayerOrder);
    }

    // 원본 시각의 일차식과 끝 시각이 정확히 같을 때만 컷 경계를 지웁니다.
    private static bool CanMerge(VideoTimelineProject project, VideoTimelineClip left, VideoTimelineClip right, bool audio)
    {
        if (left.TrackId != right.TrackId || left.AssetId != right.AssetId || left.SourceOut != right.SourceIn ||
            left.PlaybackSpeed != right.PlaybackSpeed || left.Start + ReferenceTimelineLayout.GetClipBaseDuration(left) != right.Start ||
            (decimal)left.SourceIn.Ticks - (decimal)left.Start.Ticks * (decimal)left.PlaybackSpeed !=
            (decimal)right.SourceIn.Ticks - (decimal)right.Start.Ticks * (decimal)right.PlaybackSpeed)
            return false;
        if (!audio && PixelPlacement(project.Placements.Single(p => p.Id == left.PlacementId)) !=
            PixelPlacement(project.Placements.Single(p => p.Id == right.PlacementId))) return false;
        return ReferenceTimelineLayout.GetClipEnd(project, left with { SourceOut = right.SourceOut }) ==
            ReferenceTimelineLayout.GetClipEnd(project, right);
    }

    // 비율 유지 편집 옵션과 배치 식별자를 실제 렌더 속성에서 제외합니다.
    public static VideoPlacement PixelPlacement(VideoPlacement placement) => placement with { Id = Guid.Empty, PreserveAspect = false };

    // 필터와 래스터가 읽지 않는 종류별 스타일만 기본값으로 정규화합니다.
    public static VideoEffect PixelEffect(VideoEffect effect)
    {
        var style = effect.Style;
        var defaults = new VideoEffectStyle();
        if (effect.Kind is VideoEffectKind.Blur or VideoEffectKind.Mosaic)
            style = defaults with { Opacity = style.Opacity, Strength = style.Strength, EllipseMask = style.EllipseMask };
        else
        {
            style = style with { Strength = defaults.Strength, EllipseMask = defaults.EllipseMask };
            if (effect.Kind != VideoEffectKind.Text)
                style = style with { FontSize = defaults.FontSize, FontFamily = defaults.FontFamily, Text = defaults.Text, TextAlignment = defaults.TextAlignment };
            if (effect.Kind != VideoEffectKind.Arrow)
                style = style with { ArrowAtStart = defaults.ArrowAtStart, ArrowAtEnd = defaults.ArrowAtEnd };
        }
        return effect with { Id = Guid.Empty, TrackId = Guid.Empty, Start = TimeSpan.Zero, End = TimeSpan.Zero, Style = style };
    }

    // 음소거와 원본 시간축을 충돌 없는 전체 문자열로 비교하되 원본 파일 버전은 호출자가 따로 확인합니다.
    public static string GetAudioDescriptor(VideoTimelineProject project)
    {
        var normalized = Normalize(project, audio: true);
        var muted = project.Tracks.Where(t => t.IsMuted).Select(t => t.Id).ToHashSet();
        return JsonSerializer.Serialize(new
        {
            Duration = ReferenceTimelineLayout.GetDuration(project).Ticks,
            project.Settings.PlaybackSpeed,
            Clips = normalized.Clips.Where(c => !muted.Contains(c.TrackId)).Select(c => new
            { c.AssetId, c.Start, c.SourceIn, c.SourceOut, c.PlaybackSpeed }).ToArray()
        });
    }
}
