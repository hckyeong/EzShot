using EzShot.NativeBridge;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativeMemoryBudgetTests
{
    // 부모 핸들을 먼저 닫아도 자식과 예약이 원래 부모 상한·수명을 보존합니다.
    [Fact]
    public void ChildAndReservationSurviveParentHandleDisposal()
    {
        var root = new NativeMemoryBudget(32);
        using var child = new NativeMemoryBudget(64, root);
        using var sibling = new NativeMemoryBudget(64, root);
        var held = child.TryReserve(24)!;
        root.Dispose();
        Assert.Null(sibling.TryReserve(16));
        Assert.Equal(0, sibling.Snapshot().UsedBytes);
        held.Dispose(); held.Dispose();
        Assert.Equal(0, child.Snapshot().UsedBytes);
        using var accepted = sibling.TryReserve(32);
        Assert.NotNull(accepted);
        sibling.Dispose();
        accepted!.Dispose();
        using var remaining = child.TryReserve(32);
        Assert.NotNull(remaining);
    }

    // 회수는 보호되지 않은 프레임과 오래된 사용을 우선하며 같은 순번은 창별로 순환합니다.
    [Fact]
    public void ReclaimSelectionPreservesProtectionAgeAndRotation()
    {
        using var budget = new NativeMemoryBudget(64);
        NativeMemoryReclaimCandidate[] candidates = [new(10, 0, true), new(20, 7, false), new(30, 7, false)];
        Assert.Equal(1, budget.ChooseReclaimer(candidates, true));
        budget.MarkReclaimed(20);
        Assert.Equal(2, budget.ChooseReclaimer(candidates, true));
        budget.MarkReclaimed(30);
        Assert.Equal(1, budget.ChooseReclaimer(candidates, false));
        Assert.Equal(-1, budget.ChooseReclaimer(candidates.AsSpan(0, 1), false));
        Assert.Equal(0, budget.ChooseReclaimer(candidates.AsSpan(0, 1), true));
        Assert.Equal(-1, budget.ChooseReclaimer([], true));
    }

    // 상한 축소는 기존 예약을 보존하고 선택적 중지는 필수 프레임을 차단하지 않습니다.
    [Fact]
    public void LowerLimitAndOptionalPauseKeepRequiredReservationContract()
    {
        using var budget = new NativeMemoryBudget(64);
        using var held = budget.TryReserve(48);
        budget.SetLimit(32);
        Assert.Equal(48, budget.Snapshot().UsedBytes);
        Assert.Null(budget.TryReserve(1));
        held!.Dispose();
        budget.SetOptionalPaused(true);
        Assert.Null(budget.TryReserve(8, 1));
        using var required = budget.TryReserve(32);
        Assert.NotNull(required);
        Assert.Equal(48, budget.Snapshot().PeakBytes);
    }
}
