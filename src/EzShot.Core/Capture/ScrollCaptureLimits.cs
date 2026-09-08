namespace EzShot.Core.Capture;

/// <summary>
/// 스크롤 캡처의 메모리 사용량과 반복 횟수를 제한하는 공통 상한입니다.
/// </summary>
public static class ScrollCaptureLimits
{
    public const long MaximumRegionMatchingWorkingBytes = 8L * 1024 * 1024;
    public const int MaximumFrameCount = 120;
    public const long MaximumFramePixelCount = 8_500_000;
    public const long MaximumOutputPixelCount = 30_000_000;
    public const int MaximumOutputHeight = 60_000;
    public const long MaximumRetainedFrameBytes = 64L * 1024 * 1024;
    public const long MaximumCompositionWorkingBytes = 384L * 1024 * 1024;
    public const long MaximumSingleFrameEncodedBytes = 40L * 1024 * 1024;
    public const long MaximumEncodedOutputBytes = 128L * 1024 * 1024;
    public const int MinimumNewRows = 1;
    public const long MaximumRawWorkingBytes = MaximumFramePixelCount * ScrollCaptureFrame.BytesPerPixel * 4;
    public const int MaximumCandidateRetries = 1;
    public static readonly TimeSpan RenderDelay = TimeSpan.FromMilliseconds(300);
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan ComparisonTimeout = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan FinalizationTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan InputProcessingTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan SessionTimeout = TimeSpan.FromMinutes(3);
    // 기존 호출의 호환성을 위해 남기며 순차 수집의 필수 관문으로 사용하지 않습니다.
    public static readonly TimeSpan FrameStabilizationTimeout = TimeSpan.FromMilliseconds(1_500);

    // 원시 프레임과 임시 GDI 비트맵의 동시 보유량을 할당 전에 검증합니다.
    public static long ValidateRawWorkingSet(int width, int height, int bufferCount)
    {
        ValidateFrameSize(width, height);
        if (bufferCount <= 0) throw new ArgumentOutOfRangeException(nameof(bufferCount));
        var bytes = checked((long)width * height * ScrollCaptureFrame.BytesPerPixel * bufferCount);
        if (bytes > MaximumRawWorkingBytes)
            throw new InvalidOperationException("스크롤 캡처 원시 작업 버퍼가 메모리 안전 상한을 초과했습니다.");
        return bytes;
    }

    public static void ValidateFrameSize(int frameWidth, int frameHeight)
    {
        if (frameWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameWidth), frameWidth, "프레임 너비는 0보다 커야 합니다.");
        }

        if (frameHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameHeight), frameHeight, "프레임 높이는 0보다 커야 합니다.");
        }

        var pixelCount = checked((long)frameWidth * frameHeight);
        if (pixelCount > MaximumFramePixelCount)
        {
            throw new InvalidOperationException($"스크롤 캡처 단일 프레임은 최대 {MaximumFramePixelCount}픽셀까지 허용됩니다.");
        }
    }

    /// <summary>
    /// 동일한 크기의 프레임과 각 프레임의 겹침 높이로 최종 출력 높이를 계산하고 상한을 검증합니다.
    /// </summary>
    public static int CalculateOutputHeight(
        int frameWidth,
        int frameHeight,
        IReadOnlyList<int> overlapHeights)
    {
        ArgumentNullException.ThrowIfNull(overlapHeights);

        if (frameWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameWidth), frameWidth, "프레임 너비는 0보다 커야 합니다.");
        }

        if (frameHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameHeight), frameHeight, "프레임 높이는 0보다 커야 합니다.");
        }

        if (overlapHeights.Count >= MaximumFrameCount)
        {
            throw new InvalidOperationException($"스크롤 캡처는 최대 {MaximumFrameCount}개 프레임까지 처리할 수 있습니다.");
        }

        long outputHeight = frameHeight;

        for (var index = 0; index < overlapHeights.Count; index++)
        {
            var overlapHeight = overlapHeights[index];
            if (overlapHeight < 0 || overlapHeight > frameHeight)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(overlapHeights),
                    overlapHeight,
                    "겹침 높이는 0 이상이며 프레임 높이 이하여야 합니다.");
            }

            var newRows = frameHeight - overlapHeight;
            if (newRows < MinimumNewRows)
            {
                throw new InvalidOperationException($"새로 추가되는 행은 최소 {MinimumNewRows}개여야 합니다.");
            }

            outputHeight += newRows;
        }

        ValidateOutputSize(frameWidth, outputHeight, overlapHeights.Count + 1);
        return checked((int)outputHeight);
    }

    /// <summary>
    /// 계산된 출력 크기와 프레임 수가 공통 상한 안에 있는지 검증합니다.
    /// </summary>
    public static void ValidateOutputSize(int outputWidth, long outputHeight, int frameCount)
    {
        if (outputWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(outputWidth), outputWidth, "출력 너비는 0보다 커야 합니다.");
        }

        if (outputHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(outputHeight), outputHeight, "출력 높이는 0보다 커야 합니다.");
        }

        if (frameCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameCount), frameCount, "프레임 수는 0보다 커야 합니다.");
        }

        if (frameCount > MaximumFrameCount)
        {
            throw new InvalidOperationException($"스크롤 캡처는 최대 {MaximumFrameCount}개 프레임까지 처리할 수 있습니다.");
        }

        if (outputHeight > MaximumOutputHeight)
        {
            throw new InvalidOperationException($"스크롤 캡처 출력 높이는 최대 {MaximumOutputHeight}픽셀까지 허용됩니다.");
        }

        long outputPixelCount;
        try
        {
            outputPixelCount = checked((long)outputWidth * outputHeight);
        }
        catch (OverflowException)
        {
            throw new InvalidOperationException("스크롤 캡처 출력 픽셀 수가 계산 가능한 범위를 벗어났습니다.");
        }

        if (outputPixelCount > MaximumOutputPixelCount)
        {
            throw new InvalidOperationException($"스크롤 캡처 출력은 최대 {MaximumOutputPixelCount}픽셀까지 허용됩니다.");
        }
    }
}
