using EzShot.NativeBridge;

namespace EzShot.Core.VideoEditing;

public sealed partial class VideoTimelineEditor
{
    // Rust가 동기화한 영상·효과 공통 레이어 순서를 전달받습니다.
    private IReadOnlyList<Guid> SynchronizeLayers(IReadOnlyList<VideoTimelineTrack> tracks, IReadOnlyList<VideoEffectTrack> effects)
    {
        return NativeTimelineLayers.Synchronize(project.LayerOrder.ToArray(), project.Tracks.Select(t => t.Id).ToArray(),
            project.EffectTracks.Select(t => t.Id).ToArray(), tracks.Select(t => t.Id).ToArray(), effects.Select(t => t.Id).ToArray());
    }

    // Rust가 재정렬한 공통 순서에 기존 영상·효과 모델을 연결합니다.
    public bool ReorderLayer(Guid trackId, int index)
    {
        var order = NativeTimelineLayers.Reorder(project.LayerOrder.ToArray(), trackId, index);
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

    // 효과 행 모델과 Rust가 계산한 이동 시간을 한 번의 이력에 반영합니다.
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
        var movedTime = NativeTimelineCommands.EffectPosition(targetTime.Ticks, VideoNativeTimeline.Settings(project.Settings), preserveTime,
            effect.Start.Ticks, effect.End.Ticks, moving: true);
        var tracks = (solo ? project.EffectTracks : project.EffectTracks.Append(target)).ToDictionary(t => t.Id);
        return Commit(Copy(effects: project.Effects.Select(e => e.Id == effectId ? e with
            { TrackId = target.Id, Start = TimeSpan.FromTicks(movedTime.Start), End = TimeSpan.FromTicks(movedTime.End) } : e).ToArray(),
            effectTracks: order.Where(tracks.ContainsKey).Select(id => tracks[id]).ToArray(), layerOrder: order));
    }
}

