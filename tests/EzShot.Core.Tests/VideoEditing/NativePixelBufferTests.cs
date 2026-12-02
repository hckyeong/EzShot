using System.Runtime.InteropServices;
using EzShot.App.Services;
using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativePixelBufferTests
{
    // 프레임은 관리 배열 없이 같은 Memory 보기를 공유하고 마지막 고정까지 살아 있습니다.
    [Fact]
    public void NativeMemoryViewRetainsStorageThroughIndependentPins()
    {
        var returned = 0;
        using var buffer = new NativePixelBuffer(1024 * 1024, () => Interlocked.Increment(ref returned));
        ReadOnlyMemory<byte> memory = buffer;
        Assert.False(MemoryMarshal.TryGetArray(memory, out _));
        buffer[7] = 63;
        Assert.Equal(63, memory.Span[7]);
        var first = memory.Pin();
        var second = memory.Pin();
        ((IDisposable)buffer).Dispose();
        Assert.Equal(0, returned);
        first.Dispose(); first.Dispose();
        Assert.Equal(0, returned);
        second.Dispose(); second.Dispose();
        Assert.Equal(1, returned);
        Assert.True(buffer.Completion.IsCompletedSuccessfully);
        Assert.Throws<ObjectDisposedException>(() => buffer.GetSpan());
    }

    // 창 종료 후에도 고정 중인 프레임의 예산은 유지되고 마지막 반환 뒤 종료가 완료됩니다.
    [Fact]
    public async Task CacheCloseWaitsForPinnedPixelMemory()
    {
        using var budget = new VideoPreviewMemoryBudget(64);
        using var cache = new VideoPreviewFrameCache(budget);
        var plan = Plan(); cache.ApplyPlan(plan);
        var owned = (await cache.RentAsync(16, false, default))!;
        var lease = cache.Publish(plan.GetKey(0), owned);
        var pin = lease.Pixels.Pin();
        cache.Dispose(); lease.Dispose();
        Assert.Equal(16, budget.UsedBytes);
        Assert.Equal(16, cache.AllocatedBytes);
        Assert.False(cache.Completion.IsCompleted);
        pin.Dispose();
        await cache.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(0, budget.UsedBytes);
        Assert.Equal(0, cache.AllocatedBytes);
    }

    // 반환된 렌더 버퍼가 아직 고정되어 있으면 같은 메모리를 풀에서 재사용하지 않습니다.
    [Fact]
    public async Task ReturnedPinnedBufferIsNotReusedByNextRender()
    {
        using var budget = new VideoPreviewMemoryBudget(64);
        using var cache = new VideoPreviewFrameCache(budget);
        cache.ApplyPlan(Plan());
        var first = (await cache.RentAsync(16, false, default))!;
        var storage = first.Bytes;
        var pin = storage.Memory.Pin();
        cache.Return(first);
        Assert.Equal(16, budget.UsedBytes);
        using var second = (await cache.RentAsync(16, false, default))!;
        Assert.NotSame(storage, second.Bytes);
        Assert.Equal(32, budget.UsedBytes);
        pin.Dispose();
        Assert.Equal(16, budget.UsedBytes);
        cache.Dispose();
        Assert.False(cache.Completion.IsCompleted);
        second.Dispose();
        await cache.Completion.WaitAsync(TimeSpan.FromSeconds(2));
    }

    // 픽셀 내용과 무관한 작은 계획으로 저장소 수명만 검사합니다.
    private static VideoPreviewRenderPlan Plan()
    {
        var asset = Guid.NewGuid();
        var project = VideoTimelineTestProject.Sequential(new(2, 2),
            [new(Guid.NewGuid(), asset, TimeSpan.Zero, TimeSpan.FromSeconds(1))]);
        return new(project, 2, 2, 1, new Dictionary<Guid, string> { [asset] = "원본" });
    }
}
