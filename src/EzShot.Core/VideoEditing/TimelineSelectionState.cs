namespace EzShot.Core.VideoEditing;

public readonly record struct TimelineSelectionItem(Guid Id, bool IsEffect);
public sealed record TimelineSelectionSnapshot(IReadOnlyList<Guid> ClipIds, IReadOnlyList<Guid> EffectIds,
    TimelineSelectionItem? Primary, TimelineSelectionItem? Anchor);

public sealed class TimelineSelectionState
{
    private readonly HashSet<Guid> clips = [];
    private readonly HashSet<Guid> effects = [];
    public IReadOnlySet<Guid> SelectedClipIds => clips;
    public IReadOnlySet<Guid> SelectedEffectIds => effects;
    public TimelineSelectionItem? Primary { get; private set; }
    public TimelineSelectionItem? Anchor { get; private set; }

    // 프로젝트 참조 없이 선택 식별자와 주선택·범위 기준의 독립 스냅샷을 만든다.
    public TimelineSelectionSnapshot Capture() => new(Array.AsReadOnly(clips.ToArray()), Array.AsReadOnly(effects.ToArray()), Primary, Anchor);

    // 저장한 집합과 주선택·범위 기준을 복원하고 대상 유효성은 이후 정리에서 확인한다.
    public void Restore(TimelineSelectionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Replace(snapshot.ClipIds, snapshot.EffectIds);
        Primary = snapshot.Primary is { } primary && Contains(primary) ? primary : First();
        Anchor = snapshot.Anchor ?? Primary;
    }

    // 화면에서 정렬한 항목 순서에 따라 일반·토글·범위 선택을 적용한다.
    public void Select(TimelineSelectionItem item, IReadOnlyList<TimelineSelectionItem> orderedItems, bool toggle = false, bool extend = false)
    {
        var order = orderedItems.ToList();
        var end = order.IndexOf(item);
        if (end < 0) throw new ArgumentException("표시 항목에 선택 대상이 없습니다.", nameof(item));
        var start = Anchor is { } anchor ? order.IndexOf(anchor) : -1;
        if (extend && start >= 0)
        {
            if (!toggle) { clips.Clear(); effects.Clear(); }
            foreach (var entry in order.Skip(Math.Min(start, end)).Take(Math.Abs(end - start) + 1)) Add(entry);
            Primary = item;
            return;
        }
        if (!toggle) { clips.Clear(); effects.Clear(); }
        var set = item.IsEffect ? effects : clips;
        if (toggle && set.Contains(item.Id)) set.Remove(item.Id);
        else set.Add(item.Id);
        Anchor = item;
        Primary = Contains(item) ? item : First();
    }

    // 사각형 등 외부에서 계산한 식별자로 선택 전체를 교체한다.
    public void Replace(IEnumerable<Guid> clipIds, IEnumerable<Guid> effectIds)
    {
        var nextClips = clipIds.ToArray();
        var nextEffects = effectIds.ToArray();
        Clear();
        Union(nextClips, nextEffects);
    }

    // 외부에서 계산한 식별자들을 기존 선택에 더한다.
    public void Union(IEnumerable<Guid> clipIds, IEnumerable<Guid> effectIds)
    {
        clips.UnionWith(clipIds);
        effects.UnionWith(effectIds);
        Primary ??= First();
        Anchor ??= Primary;
    }

    // 화면이 제공한 모든 영상과 효과를 선택한다.
    public void SelectAll(IEnumerable<Guid> clipIds, IEnumerable<Guid> effectIds) => Replace(clipIds, effectIds);

    // 편집으로 사라진 식별자를 제거하고 주선택과 범위 기준을 보정한다.
    public void Prune(IEnumerable<Guid> clipIds, IEnumerable<Guid> effectIds)
    {
        var existingClips = clipIds.ToHashSet();
        var existingEffects = effectIds.ToHashSet();
        clips.IntersectWith(existingClips);
        effects.IntersectWith(existingEffects);
        if (Primary is { } primary && !Contains(primary)) Primary = First();
        if (Anchor is { } anchor && !(anchor.IsEffect ? existingEffects : existingClips).Contains(anchor.Id)) Anchor = Primary;
    }

    // 선택과 주선택 및 범위 기준을 모두 비운다.
    public void Clear()
    {
        clips.Clear();
        effects.Clear();
        Primary = null;
        Anchor = null;
    }

    // 영상과 효과를 구분하여 선택 여부를 반환한다.
    public bool Contains(TimelineSelectionItem item) => (item.IsEffect ? effects : clips).Contains(item.Id);

    // 식별자 집합에 단일 항목을 추가한다.
    private void Add(TimelineSelectionItem item) => (item.IsEffect ? effects : clips).Add(item.Id);

    // 남은 선택 중 안정적인 첫 식별자를 주선택 후보로 반환한다.
    private TimelineSelectionItem? First() => clips.Count > 0 ? new(clips.Min(), false) : effects.Count > 0 ? new(effects.Min(), true) : null;
}
