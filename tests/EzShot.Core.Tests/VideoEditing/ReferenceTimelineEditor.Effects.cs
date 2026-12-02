using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed partial class ReferenceTimelineEditor
{
    // 효과 색상의 알파 포함 십육진수 표기를 확인한다.
    private static bool ValidEffectColor(string? color) => color is { Length: 9 } && color[0] == '#' && color.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    // 독립 효과의 시간, 스타일, 공간 및 트랙 참조를 검증한다.
    private static void ValidateEffects(VideoTimelineProject value)
    {
        if (!ValidEffectColor(value.BackgroundColor)) throw new ArgumentException("배경색이 유효하지 않습니다.");
        if (value.RetainedCanvasBounds is { } b && (!double.IsFinite(b.X) || !double.IsFinite(b.Y) || b.Width <= 0 || b.Height <= 0 || !double.IsFinite(b.X + b.Width) || !double.IsFinite(b.Y + b.Height)))
            throw new ArgumentException("보존된 캔버스 영역이 유효하지 않습니다.");
        if (value.EffectTracks.Any(t => t is null || t.Id == Guid.Empty || string.IsNullOrWhiteSpace(t.Name)) || value.Effects.Any(e => e is null))
            throw new ArgumentException("효과 항목 또는 트랙이 유효하지 않습니다.");
        var ids = value.EffectTracks.Select(t => t.Id).ToHashSet();
        if (ids.Count != value.EffectTracks.Count || value.Effects.Select(e => e.Id).Distinct().Count() != value.Effects.Count)
            throw new ArgumentException("효과 식별자가 중복되었습니다.");
        foreach (var e in value.Effects)
        {
            var s = e.Style;
            if (e.Id == Guid.Empty || !ids.Contains(e.TrackId) || !Enum.IsDefined(e.Kind) || e.Start < TimeSpan.Zero || e.End <= e.Start ||
                !HasFrame((e.End - e.Start).Ticks, value.Settings, 1) || !double.IsFinite(e.X) || !double.IsFinite(e.Y) ||
                !double.IsFinite(e.Width) || !double.IsFinite(e.Height) || e.Width <= 0 || e.Height <= 0 ||
                !double.IsFinite(e.X + e.Width) || !double.IsFinite(e.Y + e.Height) || s is null ||
                !ValidEffectColor(s.StrokeColor) || !ValidEffectColor(s.FillColor) || !double.IsFinite(s.StrokeWidth) || s.StrokeWidth < 0 ||
                !double.IsFinite(s.Opacity) || s.Opacity < 0 || s.Opacity > 1 || !double.IsFinite(s.FontSize) || s.FontSize <= 0 ||
                string.IsNullOrWhiteSpace(s.FontFamily) || s.Text is null || s.TextAlignment is not ("Left" or "Center" or "Right") ||
                !double.IsFinite(s.Strength) || s.Strength <= 0)
                throw new ArgumentException("효과 시간, 영역 또는 스타일이 유효하지 않습니다.");
        }
        foreach (var track in value.Effects.GroupBy(e => e.TrackId))
        {
            var end = TimeSpan.Zero;
            foreach (var effect in track.OrderBy(e => e.Start))
            {
                if (effect.Start < end) throw new ArgumentException("같은 트랙의 효과는 서로 겹칠 수 없습니다.");
                end = effect.End;
            }
        }
    }

    // 출력 프레임에 맞추되 정확한 스냅 시간은 유지한다.
    private TimeSpan EffectPosition(TimeSpan time, bool preserveTime = false)
    {
        if (time < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(time));
        if (preserveTime) return time;
        var s = project.Settings;
        try { return VideoEffectTiming.Quantize(time, s.FrameRateNumerator, s.FrameRateDenominator); }
        catch (OverflowException ex) { throw new ArgumentException("효과 시간이 표현 범위를 벗어납니다.", ex); }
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

    // 효과의 출력 시간을 이동하고 필요하면 새 트랙으로 분리한다.
    public bool MoveEffect(Guid id, TimeSpan time, Guid? targetTrackId = null, int? newTrackIndex = null, bool preserveTime = false)
    {
        var effect = project.Effects.FirstOrDefault(e => e.Id == id);
        if (effect is null) return false;
        var start = EffectPosition(time, preserveTime);
        var endTicks = (decimal)start.Ticks + (effect.End - effect.Start).Ticks;
        if (endTicks > long.MaxValue) throw new ArgumentException("효과 끝 시간이 표현 범위를 벗어납니다.");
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
        var effects = project.Effects.Select(e => e.Id == id ? e with { Start = start, End = TimeSpan.FromTicks((long)endTicks), TrackId = trackId } : e).ToArray();
        return Commit(Copy(effects: effects, effectTracks: tracks.Where(t => effects.Any(e => e.TrackId == t.Id)).ToArray()));
    }

    // 효과 시작과 끝을 독립 출력 시간으로 조절한다.
    public bool TrimEffect(Guid id, TimeSpan start, TimeSpan end, bool preserveTime = false)
    {
        var effect = project.Effects.FirstOrDefault(e => e.Id == id);
        return effect is not null && UpdateEffect(effect with { Start = EffectPosition(start, preserveTime), End = EffectPosition(end, preserveTime) });
    }

    // 동일 트랙의 효과를 지정 출력 시각에서 두 조각으로 나눈다.
    public bool SplitEffect(Guid id, TimeSpan time, bool preserveTime = false)
    {
        var effect = project.Effects.FirstOrDefault(e => e.Id == id);
        if (effect is null) return false;
        var split = EffectPosition(time, preserveTime);
        if (split <= effect.Start || split >= effect.End || !HasFrame((split - effect.Start).Ticks, project.Settings, 1) || !HasFrame((effect.End - split).Ticks, project.Settings, 1)) return false;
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

