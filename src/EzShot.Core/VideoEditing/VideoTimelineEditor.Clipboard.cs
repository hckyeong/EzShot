using EzShot.NativeBridge;

namespace EzShot.Core.VideoEditing;

public sealed partial class VideoTimelineEditor
{
    // Rust가 고른 선택 조각과 연결 모델을 독립된 복사 스냅샷에 연결합니다.
    public VideoTimelineSelection? CopySelection(IReadOnlyCollection<Guid> clipIds, IReadOnlyCollection<Guid> effectIds)
    {
        var selected = FilterSelection(clipIds, effectIds, remove: false);
        var clips = PickSelection(project.Clips, selected.Clips);
        var effects = PickSelection(project.Effects, selected.Effects);
        if (clips.Length == 0 && effects.Length == 0) return null;
        var tracks = PickSelection(project.Tracks, selected.Tracks);
        var effectTracks = PickSelection(project.EffectTracks, selected.EffectTracks);
        return new(new(project.ProjectId, project.SchemaVersion, project.Settings, clips, TimeSpan.Zero,
            project.PixelsPerSecond, tracks, PickSelection(project.Placements, selected.Placements),
            project.CompositionView, effects, effectTracks, project.BackgroundColor, project.RetainedCanvasBounds,
            PickSelection(project.LayerOrder, selected.Layers)));
    }

    // Rust가 남긴 조각·트랙·공유 배치를 한 번의 편집 이력으로 확정합니다.
    public bool RemoveSelection(IReadOnlyCollection<Guid> clipIds, IReadOnlyCollection<Guid> effectIds)
    {
        var selected = FilterSelection(clipIds, effectIds, remove: true);
        var clips = PickSelection(project.Clips, selected.Clips);
        var effects = PickSelection(project.Effects, selected.Effects);
        return Commit(Copy(clips: clips, effects: effects,
            tracks: PickSelection(project.Tracks, selected.Tracks), effectTracks: PickSelection(project.EffectTracks, selected.EffectTracks),
            placements: PickSelection(project.Placements, selected.Placements)));
    }

    // 기존 빈 목록의 지연 널 판정을 유지하고 선택·연결 참조를 Rust로 전달합니다.
    private NativeTimelineSelectionFilter FilterSelection(IReadOnlyCollection<Guid> clipIds, IReadOnlyCollection<Guid> effectIds, bool remove)
    {
        if (project.Clips.Count > 0 && clipIds is null) throw new ArgumentNullException("source");
        if (project.Effects.Count > 0 && effectIds is null) throw new ArgumentNullException("source");
        return NativeTimelineSelection.Filter(VideoNativeTimeline.SelectionItems(project.Clips), VideoNativeTimeline.EffectItems(project.Effects),
            project.Tracks.Select(t => t.Id).ToArray(), project.EffectTracks.Select(t => t.Id).ToArray(), project.Placements.Select(p => p.Id).ToArray(),
            project.LayerOrder.ToArray(), clipIds?.ToArray() ?? [], effectIds?.ToArray() ?? [], remove);
    }
    // 네이티브 인덱스 표시에 해당하는 기존 공개 모델만 전달합니다.
    private static T[] PickSelection<T>(IReadOnlyList<T> values, byte[] selected) => values.Where((_, index) => selected[index] != 0).ToArray();

    // Rust의 붙여넣기 시간·배속 결과에 새 식별자·레이어·배치 모델을 연결합니다.
    public bool PasteSelection(VideoTimelineSelection selection, TimeSpan at)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (at < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(at));
        var source = selection.Snapshot;
        var result = NativeTimelineSelection.Paste(VideoNativeTimeline.Clips(source.Clips), VideoNativeTimeline.EffectItems(source.Effects),
            VideoNativeTimeline.Clips(project.Clips), VideoNativeTimeline.Settings(project.Settings), source.Settings.PlaybackSpeed, at.Ticks);
        var trackIds = source.LayerOrder.ToDictionary(id => id, _ => Guid.NewGuid());
        var placementIds = source.Placements.ToDictionary(p => p.Id, _ => Guid.NewGuid());
        var clips = source.Clips.Select((clip, index) => clip with
        {
            Id = Guid.NewGuid(), TrackId = trackIds[clip.TrackId], PlacementId = placementIds[clip.PlacementId],
            Start = TimeSpan.FromTicks(result.Clips[index].Start), PlaybackSpeed = result.Clips[index].Speed
        }).ToArray();
        var effects = source.Effects.Select((effect, index) => effect with
        {
            Id = Guid.NewGuid(), TrackId = trackIds[effect.TrackId],
            Start = TimeSpan.FromTicks(result.Effects[index].Start), End = TimeSpan.FromTicks(result.Effects[index].End)
        }).ToArray();
        return Commit(Copy(clips: project.Clips.Concat(clips).ToArray(), effects: project.Effects.Concat(effects).ToArray(),
            tracks: project.Tracks.Concat(source.Tracks.Select(track => track with { Id = trackIds[track.Id] })).ToArray(),
            effectTracks: project.EffectTracks.Concat(source.EffectTracks.Select(track => track with { Id = trackIds[track.Id] })).ToArray(),
            placements: project.Placements.Concat(source.Placements.Select(p => p with { Id = placementIds[p.Id] })).ToArray(),
            layerOrder: project.LayerOrder.Concat(source.LayerOrder.Select(id => trackIds[id])).ToArray()));
    }
}
