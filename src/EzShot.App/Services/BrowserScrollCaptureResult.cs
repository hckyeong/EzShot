namespace EzShot.App.Services;

public sealed class BrowserScrollCaptureResult
{
    // 기존 호출은 정상 완료 결과를 만들며 PNG와 크기 검증을 공통 생성자에 위임합니다.
    public BrowserScrollCaptureResult(byte[] pngBytes, int frameCount, int outputHeight)
        : this(pngBytes, frameCount, outputHeight, null)
    {
    }

    // 확보한 PNG와 수집 중단 사유를 함께 전달하여 부분 결과를 전체 성공과 구분합니다.
    public BrowserScrollCaptureResult(byte[] pngBytes, int frameCount, int outputHeight, string? stopReason)
        : this(pngBytes, frameCount, outputHeight, stopReason, 0)
    {
    }

    // 수집 중단과 추정 연결 수를 독립적으로 검증하여 결과 품질을 전달합니다.
    public BrowserScrollCaptureResult(byte[] pngBytes, int frameCount, int outputHeight, string? stopReason, int estimatedJoinCount)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);

        if (pngBytes.Length == 0)
        {
            throw new ArgumentException("스크롤 캡처 결과 이미지는 비어 있을 수 없습니다.", nameof(pngBytes));
        }

        if (frameCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameCount));
        }

        if (outputHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(outputHeight));
        }

        if (estimatedJoinCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(estimatedJoinCount));
        }

        PngBytes = pngBytes;
        FrameCount = frameCount;
        OutputHeight = outputHeight;
        StopReason = stopReason;
        EstimatedJoinCount = estimatedJoinCount;
    }

    public byte[] PngBytes { get; }

    public int FrameCount { get; }

    public int OutputHeight { get; }

    public string? StopReason { get; }

    public int EstimatedJoinCount { get; }

    public bool HasEstimatedJoins => EstimatedJoinCount > 0;

    public bool IsTruncated => StopReason is not null;

    public bool IsPartial => IsTruncated || HasEstimatedJoins;
}
