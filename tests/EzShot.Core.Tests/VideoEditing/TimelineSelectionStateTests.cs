using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class TimelineSelectionStateTests
{
    // 토글로 선택에서 빠진 기준점도 스냅샷에 유지하며 후속 범위 선택에 다시 사용한다.
    [Fact]
    public void SnapshotPreservesUnselectedAnchorAndOwnsIndependentIds()
    {
        var order = Enumerable.Range(0, 3).Select(_ => new TimelineSelectionItem(Guid.NewGuid(), false)).ToArray();
        var state = new TimelineSelectionState();
        state.Select(order[1], order);
        state.Select(order[0], order, toggle: true);
        state.Select(order[0], order, toggle: true);
        var snapshot = state.Capture();
        state.Clear();
        state.Restore(snapshot);
        Assert.Equal(order[0], state.Anchor);
        Assert.Equal(order[1], state.Primary);
        Assert.Single(state.SelectedClipIds);
        state.Select(order[2], order, extend: true);
        Assert.Equal(3, state.SelectedClipIds.Count);
        Assert.Single(snapshot.ClipIds);
    }

    // 표시 순서 범위 선택과 제어키 합집합은 영상·효과 식별자를 독립적으로 보관한다.
    [Fact]
    public void RangeAndUnionFollowDisplayOrder()
    {
        var order = new[] { new TimelineSelectionItem(Guid.NewGuid(), false), new TimelineSelectionItem(Guid.NewGuid(), true),
            new TimelineSelectionItem(Guid.NewGuid(), false), new TimelineSelectionItem(Guid.NewGuid(), true) };
        var state = new TimelineSelectionState();
        state.Select(order[0], order);
        state.Select(order[2], order, extend: true);
        Assert.Equal(2, state.SelectedClipIds.Count);
        Assert.Single(state.SelectedEffectIds);
        Assert.Equal(order[0], state.Anchor);
        Assert.Equal(order[2], state.Primary);
        state.Select(order[3], order, toggle: true);
        state.Select(order[2], order, toggle: true, extend: true);
        Assert.Equal(2, state.SelectedClipIds.Count);
        Assert.Equal(2, state.SelectedEffectIds.Count);
        state.Select(order[1], order, toggle: true);
        Assert.False(state.Contains(order[1]));
    }

    // 같은 식별자라도 종류가 다르면 별개이며 삭제 후 주선택과 기준을 보정한다.
    [Fact]
    public void PruneAndReplaceKeepIndependentKinds()
    {
        var id = Guid.NewGuid();
        var state = new TimelineSelectionState();
        state.SelectAll([id], [id]);
        Assert.Single(state.SelectedClipIds);
        Assert.Single(state.SelectedEffectIds);
        state.Prune([], [id]);
        Assert.Empty(state.SelectedClipIds);
        Assert.Equal(new TimelineSelectionItem(id, true), state.Primary);
        Assert.Equal(state.Primary, state.Anchor);
        state.Replace(state.SelectedClipIds, state.SelectedEffectIds);
        Assert.Single(state.SelectedEffectIds);
        state.Prune([], []);
        Assert.Null(state.Primary);
        Assert.Null(state.Anchor);
    }
}
