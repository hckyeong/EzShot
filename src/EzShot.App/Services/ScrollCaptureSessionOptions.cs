namespace EzShot.App.Services;

/// <summary>스크롤 세션의 진행 보고와 촬영 전후 안내창 처리를 연결합니다.</summary>
public sealed class ScrollCaptureSessionOptions
{
    public Guid SessionId { get; init; } = Guid.NewGuid();
    public IProgress<ScrollCaptureProgress>? Progress { get; init; }
    public ScrollCaptureDiagnosticSession? Diagnostics { get; init; }
    public Action? BeforeFrameCapture { get; init; }
    public Action? AfterFrameCapture { get; init; }

    // 같은 세션 식별자로 현재 단계와 검증된 이미지 크기를 보고합니다.
    internal void Report(ScrollCaptureStage stage, int frameCount = 0, int outputHeight = 0)
    {
        var snapshot = Diagnostics?.GetSnapshot();
        Progress?.Report(new ScrollCaptureProgress(SessionId, stage, frameCount, outputHeight)
        {
            WheelCount = snapshot?.WheelCount ?? 0,
            NoMovementCount = snapshot?.NoMovementCount ?? 0,
            Location = snapshot?.Location
        });
    }
}
