using EzShot.NativeBridge;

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

    // 기존 인자 검증을 유지하고 필수 버퍼를 제외한 보호 구간은 Rust에서 계산합니다.
    public VideoPreviewCacheWindow GetWindow(long currentFrame, long totalFrames, long frameBytes,
        long requiredReservationBytes = 0, long availableMemoryBytes = long.MaxValue)
    {
        if (totalFrames < 0 || currentFrame < 0 || (totalFrames > 0 && currentFrame >= totalFrames))
            throw new ArgumentOutOfRangeException(nameof(currentFrame));
        if (frameBytes <= 0 || requiredReservationBytes < 0 || availableMemoryBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(frameBytes));
        var window = NativeMemoryBudget.CalculateCacheWindow(BudgetBytes, currentFrame, totalFrames, frameBytes,
            requiredReservationBytes, availableMemoryBytes, VideoPreviewQuality.MaximumFrameBytes);
        return new(window.Start, window.End, window.Capacity);
    }
}
