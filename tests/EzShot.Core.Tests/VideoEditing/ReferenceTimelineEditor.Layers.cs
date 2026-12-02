using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed partial class ReferenceTimelineEditor
{
    // 공통 레이어는 모든 영상·효과 트랙 식별자를 정확히 한 번 포함해야 한다.
    private static void ValidateLayers(VideoTimelineProject value)
    {
        var ids = value.Tracks.Select(t => t.Id).Concat(value.EffectTracks.Where(t => t is not null).Select(t => t.Id)).ToArray();
        if (ids.Distinct().Count() != ids.Length || value.LayerOrder.Count != ids.Length ||
            value.LayerOrder.Distinct().Count() != ids.Length || !value.LayerOrder.ToHashSet().SetEquals(ids))
            throw new ArgumentException("공통 레이어 순서 또는 트랙 식별자가 유효하지 않습니다.");
    }

    // 같은 종류의 슬롯 순서를 동기화하고 삭제된 행을 제거하며 새 행을 삽입한다.
    private IReadOnlyList<Guid> SynchronizeLayers(IReadOnlyList<VideoTimelineTrack> tracks, IReadOnlyList<VideoEffectTrack> effects)
    {
        var videoIds = tracks.Select(t => t.Id).ToArray();
        var effectIds = effects.Select(t => t.Id).ToArray();
        var wanted = videoIds.Concat(effectIds).ToHashSet();
        var order = project.LayerOrder.Where(wanted.Contains).ToList();
        SynchronizeLayerKind(order, videoIds, project.Tracks.Select(t => t.Id));
        SynchronizeLayerKind(order, effectIds, project.EffectTracks.Select(t => t.Id));
        return order;
    }

    // 다른 종류의 행은 고정하고 기존 종류 슬롯을 교체한 뒤 새 식별자만 끼워 넣는다.
    private static void SynchronizeLayerKind(List<Guid> order, IReadOnlyList<Guid> ids, IEnumerable<Guid> previous)
    {
        var set = ids.ToHashSet();
        var existing = order.ToHashSet();
        var orderedExisting = new Queue<Guid>(ids.Where(existing.Contains));
        if (!previous.Where(set.Contains).SequenceEqual(ids.Where(existing.Contains)))
            for (var index = 0; index < order.Count; index++)
                if (set.Contains(order[index])) order[index] = orderedExisting.Dequeue();
        for (var index = 0; index < ids.Count; index++)
        {
            if (existing.Contains(ids[index])) continue;
            var next = ids.Skip(index + 1).FirstOrDefault(existing.Contains);
            var insertion = next == Guid.Empty ? order.Count : order.IndexOf(next);
            order.Insert(insertion, ids[index]);
        }
    }

    // 영상과 효과를 구분하지 않고 지정한 최종 레이어 위치로 옮긴다.
    public bool ReorderLayer(Guid trackId, int index)
    {
        var order = project.LayerOrder.ToList();
        if (!order.Remove(trackId)) throw new ArgumentException("레이어 트랙을 찾을 수 없습니다.", nameof(trackId));
        if (index < 0 || index > order.Count) throw new ArgumentOutOfRangeException(nameof(index));
        order.Insert(index, trackId);
        var videos = project.Tracks.ToDictionary(t => t.Id);
        var effects = project.EffectTracks.ToDictionary(t => t.Id);
        return Commit(Copy(tracks: order.Where(videos.ContainsKey).Select(id => videos[id]).ToArray(),
            effectTracks: order.Where(effects.ContainsKey).Select(id => effects[id]).ToArray(), layerOrder: order));
    }

    // 새 영상과 공통 레이어 위치를 단일 편집 이력으로 확정한다.
    public bool InsertAtLayer(Guid assetId, TimeSpan duration, TimeSpan at, double width, double height, int layerIndex,
        double? x = null, double? y = null, string? name = null)
    {
        if (layerIndex < 0 || layerIndex > project.LayerOrder.Count) throw new ArgumentOutOfRangeException(nameof(layerIndex));
        var bounds = project.CanvasBounds;
        var placement = new VideoPlacement(Guid.NewGuid(), x ?? (project.Placements.Count == 0 ? 0 : bounds.X + (bounds.Width - width) / 2),
            y ?? (project.Placements.Count == 0 ? 0 : bounds.Y + (bounds.Height - height) / 2), width, height);
        var track = new VideoTimelineTrack(Guid.NewGuid(), name ?? $"영상 {project.Tracks.Count + 1}");
        var clip = new VideoTimelineClip(Guid.NewGuid(), assetId, TimeSpan.Zero, duration, TrackId: track.Id, PlacementId: placement.Id, Start: Position(at));
        var order = project.LayerOrder.ToList();
        order.Insert(layerIndex, track.Id);
        var tracks = project.Tracks.Append(track).ToDictionary(t => t.Id);
        return Commit(Copy(clips: project.Clips.Append(clip).ToArray(), placements: project.Placements.Append(placement).ToArray(),
            tracks: order.Where(tracks.ContainsKey).Select(id => tracks[id]).ToArray(), layerOrder: order));
    }

    // 단독 영상은 기존 행을 옮기고 분할 조각은 새 영상 행으로 분리한다.
    public bool MoveToNewLayer(Guid clipId, TimeSpan targetTime, int layerIndex, bool preserveTime = false)
    {
        var clip = project.Clips.FirstOrDefault(c => c.Id == clipId);
        if (clip is null) return false;
        var source = project.Tracks.Single(t => t.Id == clip.TrackId);
        var solo = project.Clips.Count(c => c.TrackId == source.Id) == 1;
        var target = solo ? source : source with { Id = Guid.NewGuid() };
        var order = project.LayerOrder.Where(id => !solo || id != source.Id).ToList();
        if (layerIndex < 0 || layerIndex > order.Count) throw new ArgumentOutOfRangeException(nameof(layerIndex));
        order.Insert(layerIndex, target.Id);
        var tracks = (solo ? project.Tracks : project.Tracks.Append(target)).ToDictionary(t => t.Id);
        return MoveClip(clip, targetTime, target.Id, order.Where(tracks.ContainsKey).Select(id => tracks[id]).ToArray(), order, preserveTime);
    }

    // 새 효과 행을 원하는 공통 위치에 추가하고 기존 효과 행의 순서는 보존한다.
    public bool AddEffectAtLayer(VideoEffect effect, int layerIndex, string? trackName = null)
    {
        ArgumentNullException.ThrowIfNull(effect);
        if (project.EffectTracks.Any(t => t.Id == effect.TrackId)) throw new ArgumentException("새 레이어에는 새 효과 트랙이 필요합니다.", nameof(effect));
        var order = project.LayerOrder.ToList();
        if (layerIndex < 0 || layerIndex > order.Count) throw new ArgumentOutOfRangeException(nameof(layerIndex));
        order.Insert(layerIndex, effect.TrackId);
        var tracks = project.EffectTracks.Append(new(effect.TrackId, trackName ?? $"효과 {project.EffectTracks.Count + 1}")).ToDictionary(t => t.Id);
        return Commit(Copy(effects: project.Effects.Append(effect).ToArray(),
            effectTracks: order.Where(tracks.ContainsKey).Select(id => tracks[id]).ToArray(), layerOrder: order));
    }

    // 단독 효과 행 이동 또는 새 행 분리와 시간 변경을 한 번에 반영한다.
    public bool MoveEffectToNewLayer(Guid effectId, TimeSpan targetTime, int layerIndex, bool preserveTime = false)
    {
        var effect = project.Effects.FirstOrDefault(e => e.Id == effectId);
        if (effect is null) return false;
        var source = project.EffectTracks.Single(t => t.Id == effect.TrackId);
        var solo = project.Effects.Count(e => e.TrackId == source.Id) == 1;
        var target = solo ? source : source with { Id = Guid.NewGuid() };
        var order = project.LayerOrder.Where(id => !solo || id != source.Id).ToList();
        if (layerIndex < 0 || layerIndex > order.Count) throw new ArgumentOutOfRangeException(nameof(layerIndex));
        order.Insert(layerIndex, target.Id);
        var start = EffectPosition(targetTime, preserveTime);
        var end = (decimal)start.Ticks + (effect.End - effect.Start).Ticks;
        if (end > long.MaxValue) throw new ArgumentException("효과 끝 시간이 표현 범위를 벗어납니다.");
        var tracks = (solo ? project.EffectTracks : project.EffectTracks.Append(target)).ToDictionary(t => t.Id);
        return Commit(Copy(effects: project.Effects.Select(e => e.Id == effectId ? e with
            { TrackId = target.Id, Start = start, End = TimeSpan.FromTicks((long)end) } : e).ToArray(),
            effectTracks: order.Where(tracks.ContainsKey).Select(id => tracks[id]).ToArray(), layerOrder: order));
    }
}

