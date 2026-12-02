using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed partial class ReferenceTimelineEditor
{
    // 선택한 개별 조각과 참조하는 배치·트랙만 독립된 복사 스냅샷으로 보관합니다.
    public VideoTimelineSelection? CopySelection(IReadOnlyCollection<Guid> clipIds, IReadOnlyCollection<Guid> effectIds)
    {
        var clips = project.Clips.Where(clip => clipIds.Contains(clip.Id)).ToArray();
        var effects = project.Effects.Where(effect => effectIds.Contains(effect.Id)).ToArray();
        if (clips.Length == 0 && effects.Length == 0) return null;
        var tracks = project.Tracks.Where(track => clips.Any(clip => clip.TrackId == track.Id)).ToArray();
        var effectTracks = project.EffectTracks.Where(track => effects.Any(effect => effect.TrackId == track.Id)).ToArray();
        var trackIds = tracks.Select(track => track.Id).Concat(effectTracks.Select(track => track.Id)).ToHashSet();
        return new(new(project.ProjectId, project.SchemaVersion, project.Settings, clips, TimeSpan.Zero,
            project.PixelsPerSecond, tracks, project.Placements.Where(p => clips.Any(c => c.PlacementId == p.Id)).ToArray(),
            project.CompositionView, effects, effectTracks, project.BackgroundColor, project.RetainedCanvasBounds,
            project.LayerOrder.Where(trackIds.Contains).ToArray()));
    }

    // 잘라내기에서 선택 조각만 한 번에 제거하고 남은 조각의 공유 배치와 간격을 보존합니다.
    public bool RemoveSelection(IReadOnlyCollection<Guid> clipIds, IReadOnlyCollection<Guid> effectIds)
    {
        var clips = project.Clips.Where(clip => !clipIds.Contains(clip.Id)).ToArray();
        var effects = project.Effects.Where(effect => !effectIds.Contains(effect.Id)).ToArray();
        return Commit(Copy(clips: clips, effects: effects,
            tracks: project.Tracks.Where(track => clips.Any(clip => clip.TrackId == track.Id)).ToArray(),
            effectTracks: project.EffectTracks.Where(track => effects.Any(effect => effect.TrackId == track.Id)).ToArray(),
            placements: project.Placements.Where(p => clips.Any(clip => clip.PlacementId == p.Id)).ToArray()));
    }

    // 복사한 조각을 현재 출력 시각의 새 레이어에 넣고 식별자·배치·실행 취소를 독립시킵니다.
    public bool PasteSelection(VideoTimelineSelection selection, TimeSpan at)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (at < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(at));
        var source = selection.Snapshot;
        var origin = source.Clips.Select(clip => ReferenceTimelineLayout.GetClipStart(source, clip))
            .Concat(source.Effects.Select(effect => effect.Start)).Min();
        var trackIds = source.LayerOrder.ToDictionary(id => id, _ => Guid.NewGuid());
        var placementIds = source.Placements.ToDictionary(p => p.Id, _ => Guid.NewGuid());
        var clips = source.Clips.Select(clip => clip with
        {
            Id = Guid.NewGuid(), TrackId = trackIds[clip.TrackId], PlacementId = placementIds[clip.PlacementId],
            Start = Position(at + (ReferenceTimelineLayout.GetClipStart(source, clip) - origin), quantize: false),
            PlaybackSpeed = clip.PlaybackSpeed * source.Settings.PlaybackSpeed / project.Settings.PlaybackSpeed
        }).ToArray();
        var effects = source.Effects.Select(effect => effect with
        {
            Id = Guid.NewGuid(), TrackId = trackIds[effect.TrackId],
            Start = at + (effect.Start - origin), End = at + (effect.End - origin)
        }).ToArray();
        return Commit(Copy(clips: project.Clips.Concat(clips).ToArray(), effects: project.Effects.Concat(effects).ToArray(),
            tracks: project.Tracks.Concat(source.Tracks.Select(track => track with { Id = trackIds[track.Id] })).ToArray(),
            effectTracks: project.EffectTracks.Concat(source.EffectTracks.Select(track => track with { Id = trackIds[track.Id] })).ToArray(),
            placements: project.Placements.Concat(source.Placements.Select(p => p with { Id = placementIds[p.Id] })).ToArray(),
            layerOrder: project.LayerOrder.Concat(source.LayerOrder.Select(id => trackIds[id])).ToArray()));
    }
}
