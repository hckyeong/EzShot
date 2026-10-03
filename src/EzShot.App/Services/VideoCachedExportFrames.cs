using EzShot.Core.VideoEditing;

namespace EzShot.App.Services;

// 출력 계획과 일치하는 RAM 프레임만 사용하고 누락된 프레임은 공통 예산에서 생성합니다.
internal sealed class VideoCachedExportFrames(VideoPreviewRenderPlan plan, VideoPreviewFrameCache cache,
    Func<TimeSpan, Memory<byte>, CancellationToken, Task> render)
{
    public long ReusedFrames { get; private set; }
    public long RenderedFrames { get; private set; }

    // 인코더가 소비하는 동안만 한 프레임을 고정하고 쓰기가 끝나면 즉시 임대를 반환합니다.
    public async Task WriteFrameAsync(long index, Stream destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var key = plan.GetKey(index);
        using var cached = cache.TryAcquire(key, recordAccess: false);
        if (cached is not null)
        {
            await destination.WriteAsync(cached.Pixels, token).ConfigureAwait(false);
            ReusedFrames++;
            return;
        }
        var buffer = await cache.RentAsync(checked((int)plan.Profile.FrameBytes), false, token).ConfigureAwait(false)
            ?? throw new InvalidOperationException("프록시 프레임 메모리를 확보하지 못했습니다.");
        try
        {
            await render(plan.PositionAt(index), buffer.Bytes, token).ConfigureAwait(false);
            RenderedFrames++;
            // 현재 창의 계획과 다른 출력 스냅샷은 저장소에서 자동으로 보관하지 않습니다.
            using var frame = cache.Publish(key, buffer);
            buffer = null;
            await destination.WriteAsync(frame.Pixels, token).ConfigureAwait(false);
        }
        finally { if (buffer is not null) cache.Return(buffer); }
    }
}
