namespace EzShot.App.Services;

public enum ScrollCaptureStage
{
    Preparing = 0,
    Capturing = 1,
    Stitching = 2,
    Selecting = 3,
    Confirming = 4
}

// 세션별 스크롤 캡처 단계와 확정된 수집 결과를 전달합니다.
public sealed record ScrollCaptureProgress(
    Guid SessionId,
    ScrollCaptureStage Stage,
    int FrameCount = 0,
    int OutputHeight = 0)
{
    public int WheelCount { get; init; }
    public int NoMovementCount { get; init; }
    public string? Location { get; init; }
}
