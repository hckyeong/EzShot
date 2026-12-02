namespace EzShot.Core.VideoEditing;

public sealed partial class VideoTimelineEditor
{
    // Rust의 효과 시간 검사·격자 계산을 기존 TimeSpan 모델로 받습니다.
    private TimeSpan EffectPosition(TimeSpan time, bool preserveTime = false)
    {
        return TimeSpan.FromTicks(EzShot.NativeBridge.NativeTimelineCommands.EffectPosition(time.Ticks, VideoNativeTimeline.Settings(project.Settings), preserveTime).Start);
    }

    // 효과와 필요한 독립 트랙을 실행 취소 가능한 상태로 추가한다.
    public bool AddEffect(VideoEffect effect, string? trackName = null)
    {
        ArgumentNullException.ThrowIfNull(effect);
        var tracks = project.EffectTracks.ToList();
        if (!tracks.Any(t => t.Id == effect.TrackId)) tracks.Add(new(effect.TrackId, trackName ?? $"효과 {tracks.Count + 1}"));
        return Commit(Copy(effects: project.Effects.Append(effect).ToArray(), effectTracks: tracks));
    }

    // 기존 효과의 속성과 시간을 검증하여 갱신한다.
    public bool UpdateEffect(VideoEffect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        if (!project.Effects.Any(e => e.Id == effect.Id)) return false;
        return Commit(Copy(effects: project.Effects.Select(e => e.Id == effect.Id ? effect : e).ToArray()));
    }

    // 효과를 삭제하고 비게 된 효과 트랙을 정리한다.
    public bool RemoveEffect(Guid id)
    {
        if (!project.Effects.Any(e => e.Id == id)) return false;
        var effects = project.Effects.Where(e => e.Id != id).ToArray();
        return Commit(Copy(effects: effects, effectTracks: project.EffectTracks.Where(t => effects.Any(e => e.TrackId == t.Id)).ToArray()));
    }

    // 같은 시각의 효과를 새 식별자와 새 트랙으로 복제한다.
    public bool DuplicateEffect(Guid id)
    {
        var effect = project.Effects.FirstOrDefault(e => e.Id == id);
        return effect is not null && AddEffect(effect with { Id = Guid.NewGuid(), TrackId = Guid.NewGuid() });
    }

    // Rust가 계산한 효과 이동 시간을 적용하고 필요하면 새 트랙 모델을 연결합니다.
    public bool MoveEffect(Guid id, TimeSpan time, Guid? targetTrackId = null, int? newTrackIndex = null, bool preserveTime = false)
    {
        var effect = project.Effects.FirstOrDefault(e => e.Id == id);
        if (effect is null) return false;
        var movedTime = EzShot.NativeBridge.NativeTimelineCommands.EffectPosition(time.Ticks, VideoNativeTimeline.Settings(project.Settings), preserveTime,
            effect.Start.Ticks, effect.End.Ticks, moving: true);
        var start = TimeSpan.FromTicks(movedTime.Start);
        var tracks = project.EffectTracks.ToList();
        var trackId = targetTrackId ?? effect.TrackId;
        if (newTrackIndex.HasValue)
        {
            if (newTrackIndex < 0 || newTrackIndex > tracks.Count) throw new ArgumentOutOfRangeException(nameof(newTrackIndex));
            var track = tracks.Single(t => t.Id == effect.TrackId);
            if (project.Effects.Count(e => e.TrackId == effect.TrackId) == 1) tracks.Remove(track);
            else track = new(Guid.NewGuid(), $"효과 {tracks.Count + 1}");
            tracks.Insert(Math.Min(newTrackIndex.Value, tracks.Count), track);
            trackId = track.Id;
        }
        if (!tracks.Any(t => t.Id == trackId)) throw new ArgumentException("대상 효과 트랙이 없습니다.");
        var effects = project.Effects.Select(e => e.Id == id ? e with { Start = start, End = TimeSpan.FromTicks(movedTime.End), TrackId = trackId } : e).ToArray();
        return Commit(Copy(effects: effects, effectTracks: tracks.Where(t => effects.Any(e => e.TrackId == t.Id)).ToArray()));
    }

    // 효과 시작과 끝을 독립 출력 시간으로 조절한다.
    public bool TrimEffect(Guid id, TimeSpan start, TimeSpan end, bool preserveTime = false)
    {
        var effect = project.Effects.FirstOrDefault(e => e.Id == id);
        return effect is not null && UpdateEffect(effect with { Start = EffectPosition(start, preserveTime), End = EffectPosition(end, preserveTime) });
    }

    // Rust의 컷 판정을 받아 동일 트랙의 효과를 두 조각으로 연결합니다.
    public bool SplitEffect(Guid id, TimeSpan time, bool preserveTime = false)
    {
        var effect = project.Effects.FirstOrDefault(e => e.Id == id);
        if (effect is null) return false;
        var split = EffectPosition(time, preserveTime);
        if (EzShot.NativeBridge.NativeTimelineSelection.SplitEffects(VideoNativeTimeline.EffectItems([effect]), [id],
            VideoNativeTimeline.Settings(project.Settings), split.Ticks)[0] == 0) return false;
        return Commit(Copy(effects: project.Effects.Select(e => e.Id == id ? e with { End = split } : e)
            .Append(effect with { Id = Guid.NewGuid(), Start = split }).ToArray()));
    }

    // 아래에서 위로 저장된 효과 트랙의 순서를 변경한다.
    public bool ReorderEffectTrack(Guid id, int index)
    {
        var tracks = project.EffectTracks.ToList();
        var track = tracks.FirstOrDefault(t => t.Id == id) ?? throw new ArgumentException("효과 트랙이 없습니다.");
        if (index < 0 || index >= tracks.Count) throw new ArgumentOutOfRangeException(nameof(index));
        tracks.Remove(track);
        tracks.Insert(index, track);
        return Commit(Copy(effectTracks: tracks));
    }

    // 효과 트랙 표시 상태를 바꾸되 전체 길이는 유지한다.
    public bool SetEffectTrackVisible(Guid id, bool visible)
    {
        if (!project.EffectTracks.Any(t => t.Id == id)) throw new ArgumentException("효과 트랙이 없습니다.");
        return Commit(Copy(effectTracks: project.EffectTracks.Select(t => t.Id == id ? t with { IsVisible = visible } : t).ToArray()));
    }

    // 프로젝트 배경색을 검증하여 이력에 기록한다.
    public bool SetBackgroundColor(string color) => Commit(Copy(backgroundColor: color));
}

