using EzShot.NativeBridge;

namespace EzShot.Core.VideoEditing;

public sealed partial class VideoTimelineEditor
{
    // 선택 영상의 절대 배속을 함께 변경하고 트랙 안의 기존 간격을 유지한다.
    public bool SetClipsPlaybackSpeed(IEnumerable<Guid> clipIds, double speed)
    {
        if (!double.IsFinite(speed) || speed <= 0) throw new ArgumentException("배속은 유한한 양수여야 합니다.", nameof(speed));
        return SetSelectionSpeeds(clipIds, speed, EzShot.NativeBridge.NativeTimelineSpeedKind.SelectionSpeed);
    }

    // 선택 영상 각각의 출력 길이에 전체 배속을 반영하여 배속을 역산한다.
    public bool SetClipsDuration(IEnumerable<Guid> clipIds, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds > TimeSpan.MaxValue.TotalSeconds)
            throw new ArgumentException("목표 길이는 표현 가능한 양수여야 합니다.", nameof(seconds));
        return SetSelectionSpeeds(clipIds, seconds, EzShot.NativeBridge.NativeTimelineSpeedKind.SelectionDuration);
    }

    // 선택·시간 정보를 전달하고 Rust가 계산한 배속과 후속 이동을 한 번에 저장합니다.
    private bool SetSelectionSpeeds(IEnumerable<Guid> clipIds, double value, EzShot.NativeBridge.NativeTimelineSpeedKind kind)
    {
        var ids = ValidateSelectionIds(clipIds, project.Clips.Select(c => c.Id));
        var result = EzShot.NativeBridge.NativeTimelineEdit.Speeds(VideoNativeTimeline.EditItems(project.Clips), ids.ToArray(),
            VideoNativeTimeline.Settings(project.Settings), value, kind);
        return Commit(Copy(clips: VideoNativeTimeline.Apply(project.Clips, result)));
    }

    // 영상·효과의 컷 판정과 후속 보정을 Rust에서 계산하고 한 번에 저장합니다.
    public bool SplitSelection(IEnumerable<Guid> clipIds, IEnumerable<Guid> effectIds, TimeSpan time)
    {
        var ids = ValidateSelectionIds(clipIds, project.Clips.Select(c => c.Id));
        var effectIdsSet = ValidateSelectionIds(effectIds, project.Effects.Select(e => e.Id));
        if (time < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(time));
        var target = ids.Length == 0 ? TimeSpan.Zero : Position(time, quantize: false);
        var values = EzShot.NativeBridge.NativeTimelineEdit.Split(VideoNativeTimeline.EditItems(project.Clips), ids.ToArray(),
            VideoNativeTimeline.Settings(project.Settings), target.Ticks, single: false);
        var split = NativeTimelineSelection.SplitEffects(VideoNativeTimeline.EffectItems(project.Effects), effectIdsSet,
            VideoNativeTimeline.Settings(project.Settings), time.Ticks);
        return Commit(Copy(clips: VideoNativeTimeline.ApplySplit(project.Clips, values), effects: VideoNativeTimeline.ApplyEffectSplit(project.Effects, split, time)));
    }

    // Rust가 계산한 복수 이동과 배치 분리·빈 트랙 정리를 기존 모델에 연결합니다.
    public bool MoveSelection(IEnumerable<Guid> clipIds, IEnumerable<Guid> effectIds, TimeSpan outputDelta, int compatibleTrackOffset = 0)
    {
        var ids = ValidateSelectionIds(clipIds, project.Clips.Select(c => c.Id));
        var effectSet = ValidateSelectionIds(effectIds, project.Effects.Select(e => e.Id));
        var result = NativeTimelineSelection.Move(VideoNativeTimeline.SelectionItems(project.Clips), VideoNativeTimeline.EffectItems(project.Effects),
            project.Tracks.Select(t => t.Id).ToArray(), project.EffectTracks.Select(t => t.Id).ToArray(), ids, effectSet,
            project.Settings.PlaybackSpeed, outputDelta.Ticks, compatibleTrackOffset);
        if (result is null) return false;
        var placements = project.Placements.ToList();
        var placementModels = project.Placements.ToDictionary(p => p.Id);
        var clips = project.Clips.Select((c, index) =>
        {
            var moved = result.Clips[index];
            var placementId = c.PlacementId;
            if (moved.DuplicatePlacement != 0)
            {
                var placement = placementModels[c.PlacementId] with { Id = Guid.NewGuid() };
                placements.Add(placement);
                placementId = placement.Id;
            }
            return c with { Start = TimeSpan.FromTicks(moved.Start), TrackId = moved.Track, PlacementId = placementId };
        }).ToArray();
        var effects = project.Effects.Select((e, index) => e with
        {
            Start = TimeSpan.FromTicks(result.Effects[index].Start), End = TimeSpan.FromTicks(result.Effects[index].End), TrackId = result.Effects[index].Track
        }).ToArray();
        return Commit(Copy(clips: clips, effects: effects, placements: placements,
            tracks: project.Tracks.Where((t, index) => result.Tracks[index] != 0).ToArray(),
            effectTracks: project.EffectTracks.Where((t, index) => result.EffectTracks[index] != 0).ToArray()));
    }

    // 공개 널 계약을 유지하고 선택 참조의 검사·중복 제거는 Rust에 맡깁니다.
    private static Guid[] ValidateSelectionIds(IEnumerable<Guid> ids, IEnumerable<Guid> available)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return NativeTimelineSelection.Validate(ids.ToArray(), available.ToArray());
    }
}
