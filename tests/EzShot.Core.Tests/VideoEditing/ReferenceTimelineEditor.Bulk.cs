using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed partial class ReferenceTimelineEditor
{
    // 선택 영상의 절대 배속을 함께 변경하고 트랙 안의 기존 간격을 유지한다.
    public bool SetClipsPlaybackSpeed(IEnumerable<Guid> clipIds, double speed)
    {
        if (!double.IsFinite(speed) || speed <= 0) throw new ArgumentException("배속은 유한한 양수여야 합니다.", nameof(speed));
        return SetSelectionSpeeds(clipIds, _ => speed);
    }

    // 선택 영상 각각의 출력 길이에 전체 배속을 반영하여 배속을 역산한다.
    public bool SetClipsDuration(IEnumerable<Guid> clipIds, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || seconds > TimeSpan.MaxValue.TotalSeconds)
            throw new ArgumentException("목표 길이는 표현 가능한 양수여야 합니다.", nameof(seconds));
        return SetSelectionSpeeds(clipIds, clip => (clip.SourceOut - clip.SourceIn).TotalSeconds / seconds / project.Settings.PlaybackSpeed);
    }

    // 원래 시작 순서로 길이 차이를 누적한 뒤 전체 결과를 한 번만 저장한다.
    private bool SetSelectionSpeeds(IEnumerable<Guid> clipIds, Func<VideoTimelineClip, double> getSpeed)
    {
        var ids = ValidateSelectionIds(clipIds, project.Clips.Select(c => c.Id));
        var replacements = new Dictionary<Guid, VideoTimelineClip>();
        foreach (var track in project.Clips.GroupBy(c => c.TrackId))
        {
            decimal shift = 0;
            foreach (var clip in track.OrderBy(c => c.Start).ThenBy(c => c.Id))
            {
                var changed = ids.Contains(clip.Id) ? clip with { PlaybackSpeed = getSpeed(clip) } : clip;
                _ = ReferenceTimelineLayout.GetEffectiveSpeed(project, changed);
                replacements.Add(clip.Id, changed with { Start = SelectionTime(clip.Start.Ticks + shift) });
                shift += (decimal)ReferenceTimelineLayout.GetClipBaseDuration(changed).Ticks - ReferenceTimelineLayout.GetClipBaseDuration(clip).Ticks;
            }
        }
        return Commit(Copy(clips: project.Clips.Select(c => replacements[c.Id]).ToArray()));
    }

    // 선택한 영상과 효과의 내부 구간만 분할하고 새 오른쪽 식별자는 결과 프로젝트에 제공한다.
    public bool SplitSelection(IEnumerable<Guid> clipIds, IEnumerable<Guid> effectIds, TimeSpan time)
    {
        var ids = ValidateSelectionIds(clipIds, project.Clips.Select(c => c.Id));
        var effectIdsSet = ValidateSelectionIds(effectIds, project.Effects.Select(e => e.Id));
        if (time < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(time));
        var target = ids.Count == 0 ? TimeSpan.Zero : Position(time, quantize: false);
        var replacements = new Dictionary<Guid, VideoTimelineClip[]>();
        foreach (var track in project.Clips.GroupBy(c => c.TrackId))
        {
            decimal shift = 0;
            foreach (var clip in track.OrderBy(c => c.Start).ThenBy(c => c.Id))
            {
                var moved = clip with { Start = SelectionTime(clip.Start.Ticks + shift) };
                var baseOffset = (decimal)target.Ticks - clip.Start.Ticks;
                var length = (clip.SourceOut - clip.SourceIn).Ticks;
                if (!ids.Contains(clip.Id) || baseOffset <= 0 || baseOffset >= ReferenceTimelineLayout.GetClipBaseDuration(clip).Ticks)
                { replacements.Add(clip.Id, [moved]); continue; }
                long offset;
                try { offset = checked((long)decimal.Round(baseOffset * (decimal)clip.PlaybackSpeed)); }
                catch (OverflowException ex) { throw new ArgumentException("분할 시간이 표현 범위를 벗어납니다.", ex); }
                var speed = ReferenceTimelineLayout.GetEffectiveSpeed(project, clip);
                if (offset <= 0 || offset >= length || !HasFrame(offset, project.Settings, speed) || !HasFrame(length - offset, project.Settings, speed))
                { replacements.Add(clip.Id, [moved]); continue; }
                var left = moved with { SourceOut = clip.SourceIn + TimeSpan.FromTicks(offset) };
                var leftDuration = ReferenceTimelineLayout.GetClipBaseDuration(left);
                var right = moved with { Id = Guid.NewGuid(), SourceIn = left.SourceOut,
                    Start = SelectionTime((decimal)moved.Start.Ticks + leftDuration.Ticks) };
                replacements.Add(clip.Id, [left, right]);
                shift += (decimal)leftDuration.Ticks + ReferenceTimelineLayout.GetClipBaseDuration(right).Ticks - ReferenceTimelineLayout.GetClipBaseDuration(clip).Ticks;
            }
        }
        var effects = new List<VideoEffect>();
        foreach (var effect in project.Effects)
        {
            if (!effectIdsSet.Contains(effect.Id) || time <= effect.Start || time >= effect.End ||
                !HasFrame((time - effect.Start).Ticks, project.Settings, 1) || !HasFrame((effect.End - time).Ticks, project.Settings, 1))
            { effects.Add(effect); continue; }
            effects.Add(effect with { End = time });
            effects.Add(effect with { Id = Guid.NewGuid(), Start = time });
        }
        return Commit(Copy(clips: project.Clips.SelectMany(c => replacements[c.Id]).ToArray(), effects: effects));
    }

    // 선택 전체를 같은 출력 시간만큼 이동하고 같은 종류의 기존 트랙 사이에서 상대 이동한다.
    public bool MoveSelection(IEnumerable<Guid> clipIds, IEnumerable<Guid> effectIds, TimeSpan outputDelta, int compatibleTrackOffset = 0)
    {
        var ids = ValidateSelectionIds(clipIds, project.Clips.Select(c => c.Id));
        var effectSet = ValidateSelectionIds(effectIds, project.Effects.Select(e => e.Id));
        if (ids.Count == 0 && effectSet.Count == 0 || outputDelta == TimeSpan.Zero && compatibleTrackOffset == 0) return false;
        if (compatibleTrackOffset != 0 && ids.Count > 0 && effectSet.Count > 0)
            throw new ArgumentException("영상과 효과를 함께 선택한 경우 수평으로만 이동할 수 있습니다.");
        decimal delta;
        try { delta = decimal.Round((decimal)outputDelta.Ticks * (decimal)project.Settings.PlaybackSpeed); }
        catch (OverflowException ex) { throw new ArgumentException("이동 시간이 표현 범위를 벗어납니다.", ex); }
        var placements = project.Placements.ToList();
        var sourceTracks = project.Clips.Where(c => ids.Contains(c.Id)).Select(c => c.TrackId).ToHashSet();
        var sourceEffectTracks = project.Effects.Where(e => effectSet.Contains(e.Id)).Select(e => e.TrackId).ToHashSet();
        var clips = project.Clips.Select(c =>
        {
            if (!ids.Contains(c.Id)) return c;
            var track = SelectionTrack(project.Tracks.Select(t => t.Id).ToArray(), c.TrackId, compatibleTrackOffset);
            var placementId = c.PlacementId;
            if (track != c.TrackId && project.Clips.Any(other => other.Id != c.Id && other.PlacementId == c.PlacementId))
            {
                var placement = project.Placements.First(p => p.Id == c.PlacementId) with { Id = Guid.NewGuid() };
                placements.Add(placement);
                placementId = placement.Id;
            }
            return c with { Start = SelectionTime(c.Start.Ticks + delta), TrackId = track, PlacementId = placementId };
        }).ToArray();
        var effects = project.Effects.Select(e => !effectSet.Contains(e.Id) ? e : e with
        {
            Start = SelectionTime((decimal)e.Start.Ticks + outputDelta.Ticks),
            End = SelectionTime((decimal)e.End.Ticks + outputDelta.Ticks),
            TrackId = SelectionTrack(project.EffectTracks.Select(t => t.Id).ToArray(), e.TrackId, compatibleTrackOffset)
        }).ToArray();
        return Commit(Copy(clips: clips, effects: effects, placements: placements,
            tracks: project.Tracks.Where(t => !sourceTracks.Contains(t.Id) || clips.Any(c => c.TrackId == t.Id)).ToArray(),
            effectTracks: project.EffectTracks.Where(t => !sourceEffectTracks.Contains(t.Id) || effects.Any(e => e.TrackId == t.Id)).ToArray()));
    }

    // 선택 식별자를 중복 없이 정리하고 사라진 참조는 편집 전에 거부한다.
    private static HashSet<Guid> ValidateSelectionIds(IEnumerable<Guid> ids, IEnumerable<Guid> available)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var selected = ids.ToHashSet();
        if (!selected.IsSubsetOf(available.ToHashSet())) throw new ArgumentException("선택한 항목을 찾을 수 없습니다.", nameof(ids));
        return selected;
    }

    // 음수와 오버플로를 검사한 기본 시간을 생성한다.
    private static TimeSpan SelectionTime(decimal ticks)
    {
        if (ticks < 0 || ticks > long.MaxValue) throw new ArgumentException("편집 시간이 표현 범위를 벗어납니다.");
        return TimeSpan.FromTicks((long)ticks);
    }

    // 기존 호환 트랙의 상대 인덱스를 검사하여 대상 트랙을 반환한다.
    private static Guid SelectionTrack(Guid[] tracks, Guid current, int offset)
    {
        var index = (long)Array.IndexOf(tracks, current) + offset;
        if (index < 0 || index >= tracks.Length) throw new ArgumentException("이동할 호환 트랙이 없습니다.");
        return tracks[(int)index];
    }
}
