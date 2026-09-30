using System.Collections.Concurrent;
using EzShot.App.Services;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPreviewMemoryBudgetTests
{
    // 부모 공간 부족으로 실패한 자식 예약은 어느 쪽 사용량도 남기지 않습니다.
    [Fact]
    public void ParentRejectionLeavesChildAndRootAccountingUnchanged()
    {
        using var root = new VideoPreviewMemoryBudget(64);
        using var child = new VideoPreviewMemoryBudget(128, root);
        Assert.True(root.TryReserve(48, out var held));
        using (held)
        {
            Assert.False(child.TryReserve(32, out var rejected));
            Assert.Null(rejected);
            Assert.Equal(48, root.UsedBytes);
            Assert.Equal(0, child.UsedBytes);
            Assert.Equal(0, child.PeakBytes);
            Assert.True(child.TryReserve(16, out var accepted));
            Assert.Equal(64, root.UsedBytes);
            Assert.Equal(16, child.UsedBytes);
            accepted!.Dispose(); accepted.Dispose();
            Assert.Equal(48, root.UsedBytes);
            Assert.Equal(0, child.UsedBytes);
        }
        Assert.Equal(0, root.UsedBytes);
    }

    // 자식 자체 상한과 부모의 필수 보호 공간 때문에 실패해도 부모 청구가 남지 않습니다.
    [Fact]
    public void ChildLimitAndOptionalReserveFailuresDoNotChargeParent()
    {
        using var root = new VideoPreviewMemoryBudget(64);
        using var child = new VideoPreviewMemoryBudget(16, root);
        Assert.False(child.TryReserve(32, out _));
        Assert.Equal(0, root.UsedBytes);
        root.SetOptionalReserve(60);
        Assert.False(child.TryReserve(8, out _, 1));
        Assert.Equal(0, child.UsedBytes);
        Assert.Equal(0, root.UsedBytes);
        Assert.True(child.TryReserve(8, out var required));
        Assert.Equal(8, root.UsedBytes);
        required!.Dispose();
        Assert.Equal(0, root.UsedBytes);
    }

    // 여러 자식이 동시에 예약해도 공통 상한을 초과하지 않고 전부 반환할 수 있습니다.
    [Fact]
    public async Task ConcurrentChildrenShareOneAtomicRootLimit()
    {
        using var root = new VideoPreviewMemoryBudget(256);
        using var first = new VideoPreviewMemoryBudget(256, root);
        using var second = new VideoPreviewMemoryBudget(256, root);
        var reservations = new ConcurrentBag<IDisposable>();
        await Task.WhenAll(Enumerable.Range(0, 64).Select(index => Task.Run(() =>
        {
            var child = index % 2 == 0 ? first : second;
            if (child.TryReserve(8, out var reservation)) reservations.Add(reservation!);
        })));
        Assert.Equal(32, reservations.Count);
        Assert.Equal(256, root.UsedBytes);
        Assert.Equal(root.UsedBytes, first.UsedBytes + second.UsedBytes);
        Assert.Equal(256, root.PeakBytes);
        await Task.WhenAll(reservations.Select(reservation => Task.Run(reservation.Dispose)));
        Assert.Equal(0, root.UsedBytes);
        Assert.Equal(0, first.UsedBytes);
        Assert.Equal(0, second.UsedBytes);
    }
}
