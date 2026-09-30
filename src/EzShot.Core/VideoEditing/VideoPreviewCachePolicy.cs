namespace EzShot.Core.VideoEditing;

public readonly record struct VideoPreviewCacheWindow(long StartFrame, long EndFrameExclusive, long Capacity)
{
    // 캐시 후보 창에 포함되는 프레임인지 확인한다.
    public bool Contains(long frameIndex) => frameIndex >= StartFrame && frameIndex < EndFrameExclusive;
}

public sealed class VideoPreviewCachePolicy
{
    public const long DefaultBudgetBytes = 512L * 1024 * 1024;
    public const int DefaultMaximumPendingRequests = 128;
    public long BudgetBytes { get; }
    public int MaximumPendingRequests { get; }

    // 후보 관리 예산과 대기 요청의 고정 상한을 검증한다.
    public VideoPreviewCachePolicy(long budgetBytes = DefaultBudgetBytes, int maximumPendingRequests = DefaultMaximumPendingRequests)
    {
        if (budgetBytes < 0) throw new ArgumentOutOfRangeException(nameof(budgetBytes));
        if (maximumPendingRequests is <= 0 or > DefaultMaximumPendingRequests) throw new ArgumentOutOfRangeException(nameof(maximumPendingRequests));
        BudgetBytes = budgetBytes;
        MaximumPendingRequests = maximumPendingRequests;
    }

    // 필수 버퍼 예약을 뺀 실제 바이트 용량에서 앞쪽 우선 후보 창을 계산한다.
    public VideoPreviewCacheWindow GetWindow(long currentFrame, long totalFrames, long frameBytes,
        long requiredReservationBytes = 0, long availableMemoryBytes = long.MaxValue)
    {
        if (totalFrames < 0 || currentFrame < 0 || (totalFrames > 0 && currentFrame >= totalFrames))
            throw new ArgumentOutOfRangeException(nameof(currentFrame));
        if (frameBytes <= 0 || requiredReservationBytes < 0 || availableMemoryBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(frameBytes));
        var budget = Math.Min(BudgetBytes, availableMemoryBytes);
        var usable = budget - Math.Min(budget, requiredReservationBytes);
        var capacity = frameBytes > VideoPreviewQuality.MaximumFrameBytes ? 0 : Math.Min(totalFrames, usable / frameBytes);
        if (capacity == 0) return new(currentFrame, currentFrame, 0);
        var behind = (capacity - 1) / 4;
        var start = Math.Max(0, currentFrame - behind);
        var end = start + Math.Min(capacity, totalFrames - start);
        start = Math.Max(0, end - capacity);
        return new(start, end, capacity);
    }
}
