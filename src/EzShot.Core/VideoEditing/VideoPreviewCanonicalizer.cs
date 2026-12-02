using System.Text.Json;

namespace EzShot.Core.VideoEditing;

// 편집용 식별자와 픽셀·오디오를 만드는 연속 원본 구간을 분리합니다.
public static class VideoPreviewCanonicalizer
{
    // Rust에서 원본 위상을 소수로 계산하여 트림 전후 같은 표본 키를 유지합니다.
    public static decimal SourceOriginTicks(VideoTimelineClip clip) =>
        EzShot.NativeBridge.NativeTimelineTime.SourceOrigin(VideoNativeTimeline.Clip(clip));

    // Rust가 정규화한 원본 인덱스·끝 시각을 기존 불변 편집 모델에 반영합니다.
    public static VideoTimelineProject Normalize(VideoTimelineProject project, bool audio = false)
    {
        var normalized = EzShot.NativeBridge.NativeTimelineNormalizer.Normalize(VideoNativeTimeline.Entries(project.Clips),
            project.Tracks.Select(t => t.Id).ToArray(), VideoNativeTimeline.Placements(project.Placements), project.Settings.PlaybackSpeed, audio);
        var clips = normalized.Select(item => project.Clips[checked((int)item.Index)] with { SourceOut = TimeSpan.FromTicks(item.SourceOut) }).ToArray();
        return new(project.ProjectId, project.SchemaVersion, project.Settings, clips, project.Playhead,
            project.PixelsPerSecond, project.Tracks, project.Placements, project.CompositionView,
            project.Effects, project.EffectTracks, project.BackgroundColor, project.RetainedCanvasBounds, project.LayerOrder);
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
            Duration = VideoTimelineLayout.GetDuration(project).Ticks,
            project.Settings.PlaybackSpeed,
            Clips = normalized.Clips.Where(c => !muted.Contains(c.TrackId)).Select(c => new
            { c.AssetId, c.Start, c.SourceIn, c.SourceOut, c.PlaybackSpeed }).ToArray()
        });
    }
}
