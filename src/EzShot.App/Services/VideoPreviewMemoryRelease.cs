namespace EzShot.App.Services;

// 대량 캐시 종료와 압력 회수를 병합하고 실제 관리 힙 반환을 요청합니다.
internal static class VideoPreviewMemoryRelease
{
    private static readonly object Sync = new();
    private static Task _collection = Task.CompletedTask;
    private static long _pendingBytes;

    // 작은 반환은 건드리지 않고 256MiB 이상 반환 요청만 백그라운드에서 모읍니다.
    public static Task RequestAsync(long releasedBytes)
    {
        if (releasedBytes < 256L * 1024 * 1024) return Task.CompletedTask;
        lock (Sync)
        {
            _pendingBytes += releasedBytes;
            if (_collection.IsCompleted) _collection = Task.Run(CollectAsync);
            return _collection;
        }
    }

    // 종료 직후 참조 정리를 기다린 뒤 대량 캐시가 점유했던 커밋을 운영체제에 반환합니다.
    private static async Task CollectAsync()
    {
        while (true)
        {
            await Task.Delay(250).ConfigureAwait(false);
            lock (Sync) _pendingBytes = 0;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            lock (Sync)
            {
                if (_pendingBytes != 0) continue;
                _collection = Task.CompletedTask;
                return;
            }
        }
    }
}
