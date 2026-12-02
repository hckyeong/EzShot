using EzShot.NativeBridge;

namespace EzShot.Core.VideoEditing;

// 공개 편집 모델의 시간 값을 연산 없이 네이티브 경계로 전달합니다.
internal static class VideoNativeTimeline
{
    // 영상의 선택·이동에 필요한 현재 참조와 시작 시각을 전달합니다.
    internal static NativeTimelineSelectionItem[] SelectionItems(IReadOnlyList<VideoTimelineClip> clips) =>
        clips.Select(c => new NativeTimelineSelectionItem(c.Id, c.TrackId, c.PlacementId, c.Start.Ticks, 0)).ToArray();
    // 효과의 선택·이동·컷에 필요한 출력 구간을 전달합니다.
    internal static NativeTimelineSelectionItem[] EffectItems(IReadOnlyList<VideoEffect> effects) =>
        effects.Select(e => new NativeTimelineSelectionItem(e.Id, e.TrackId, Guid.Empty, e.Start.Ticks, e.End.Ticks)).ToArray();
    // 네이티브가 판정한 효과만 나누고 새 조각의 식별자와 기존 속성을 연결합니다.
    internal static VideoEffect[] ApplyEffectSplit(IReadOnlyList<VideoEffect> effects, byte[] split, TimeSpan time)
    {
        var result = new List<VideoEffect>();
        for (var index = 0; index < effects.Count; index++)
        {
            var effect = effects[index];
            if (split[index] == 0) { result.Add(effect); continue; }
            result.Add(effect with { End = time }); result.Add(effect with { Id = Guid.NewGuid(), Start = time });
        }
        return result.ToArray();
    }
    // 편집 시각 변환에 필요한 설정을 전달합니다.
    internal static NativeTimelineSettings Settings(VideoProjectSettings settings) => new(settings.PlaybackSpeed, settings.FrameRateNumerator, settings.FrameRateDenominator);
    // 배속 편집에 필요한 식별자와 원본 순서를 전달합니다.
    internal static NativeTimelineEditItem[] EditItems(IReadOnlyList<VideoTimelineClip> clips) =>
        clips.Select(c => new NativeTimelineEditItem(c.Id, c.TrackId, Clip(c))).ToArray();
    // 네이티브 시간 결과만 교체하고 원본·트랙·화면 객체 참조는 보존합니다.
    internal static VideoTimelineClip[] Apply(IReadOnlyList<VideoTimelineClip> clips, NativeTimelineClip[] times) =>
        clips.Select((clip, index) => Apply(clip, times[index])).ToArray();
    // 개별 시간 결과를 기존 식별자와 원본 참조에 연결합니다.
    internal static VideoTimelineClip Apply(VideoTimelineClip clip, NativeTimelineClip time) => clip with
    { Start = TimeSpan.FromTicks(time.Start), SourceIn = TimeSpan.FromTicks(time.SourceIn), SourceOut = TimeSpan.FromTicks(time.SourceOut), PlaybackSpeed = time.Speed };
    // 실제 분할된 오른쪽 조각에만 새 식별자를 발급합니다.
    internal static VideoTimelineClip[] ApplySplit(IReadOnlyList<VideoTimelineClip> clips, NativeTimelineSplit[] values)
    {
        var result = new List<VideoTimelineClip>();
        for (var index = 0; index < clips.Count; index++)
        {
            result.Add(Apply(clips[index], values[index].Left));
            if (values[index].IsSplit != 0) result.Add(Apply(clips[index], values[index].Right) with { Id = Guid.NewGuid() });
        }
        return result.ToArray();
    }
    // 한 클립의 원본·출력 시각과 배속을 전달합니다.
    internal static NativeTimelineClip Clip(VideoTimelineClip clip) => new(clip.Start.Ticks, clip.SourceIn.Ticks, clip.SourceOut.Ticks, clip.PlaybackSpeed);
    // 전체 길이 계산에 사용할 클립 배열을 전달합니다.
    internal static NativeTimelineClip[] Clips(IReadOnlyList<VideoTimelineClip> clips) => clips.Select(Clip).ToArray();
    // 정규화에 필요한 연결 정보와 원본 시각을 같은 순서로 전달합니다.
    internal static NativeTimelineEntry[] Entries(IReadOnlyList<VideoTimelineClip> clips) =>
        clips.Select(c => new NativeTimelineEntry(c.TrackId, c.AssetId, c.PlacementId, Clip(c))).ToArray();
    // 배치 조회 시점의 기존 널 검증을 유지하며 비교용 픽셀 속성을 전달합니다.
    internal static NativeNormalizationPlacement[] Placements(IReadOnlyList<VideoPlacement> placements) => placements.Select(p => p is null
        ? new NativeNormalizationPlacement(Guid.Empty, default, default, false, false, true)
        : new NativeNormalizationPlacement(p.Id, VideoNativeGeometry.Rect(p), VideoNativeGeometry.Crop(p.Crop), p.Stretch, p.Crop is not null)).ToArray();
}
