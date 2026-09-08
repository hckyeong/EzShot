namespace EzShot.Core.Capture;

/// <summary>
/// 연속된 스크롤 캡처 프레임의 비교 상태입니다.
/// </summary>
public enum ScrollCaptureOverlapStatus
{
    Uncertain,
    Duplicate,
    Matched,
}

/// <summary>
/// 겹침을 확정하지 못한 구체적인 사유입니다.
/// </summary>
public enum ScrollCaptureOverlapFailureReason
{
    None,
    DifferenceTooHigh,
    AmbiguousCandidates,
    InsufficientStaticEvidence,
    FixedFooterAmbiguous,
}

/// <summary>
/// 연속된 프레임의 수직 겹침 검출 결과입니다.
/// </summary>
public readonly record struct ScrollCaptureOverlapResult
{
    internal ScrollCaptureOverlapResult(
        ScrollCaptureOverlapStatus status,
        int overlapHeight,
        double differenceScore,
        double runnerUpDifferenceScore,
        int fixedFooterHeight = 0,
        ScrollCaptureOverlapFailureReason failureReason = ScrollCaptureOverlapFailureReason.None,
        int bestCandidateOverlapHeight = 0,
        int comparableFeatureCount = 0)
    {
        Status = status;
        OverlapHeight = overlapHeight;
        DifferenceScore = differenceScore;
        RunnerUpDifferenceScore = runnerUpDifferenceScore;
        FixedFooterHeight = fixedFooterHeight;
        FailureReason = failureReason;
        BestCandidateOverlapHeight = bestCandidateOverlapHeight;
        ComparableFeatureCount = comparableFeatureCount;
    }

    public ScrollCaptureOverlapStatus Status { get; }

    /// <summary>
    /// 확정된 겹침 높이입니다. 불확실한 결과에서는 0입니다.
    /// </summary>
    public int OverlapHeight { get; }

    /// <summary>
    /// 최선 후보의 정규화된 픽셀 차이 점수입니다. 0에 가까울수록 유사합니다.
    /// </summary>
    public double DifferenceScore { get; }

    /// <summary>
    /// 차선 후보의 정규화된 픽셀 차이 점수입니다.
    /// </summary>
    public double RunnerUpDifferenceScore { get; }

    /// <summary>
    /// 연속 프레임의 같은 좌표에서 일치한 하단 높이입니다. 본문 여백도 포함될 수 있어 고정 UI로 확정하지 않습니다.
    /// </summary>
    public int FixedFooterHeight { get; }

    public ScrollCaptureOverlapFailureReason FailureReason { get; }

    /// <summary>
    /// 불확실한 결과에서도 점수가 가장 낮았던 겹침 후보 높이입니다.
    /// </summary>
    public int BestCandidateOverlapHeight { get; }

    /// <summary>
    /// 최선 후보 점수에 사용된 정적 특징 블록 수입니다.
    /// </summary>
    public int ComparableFeatureCount { get; }

    public double AmbiguityMargin => RunnerUpDifferenceScore - DifferenceScore;

    public bool IsConfident => Status is not ScrollCaptureOverlapStatus.Uncertain;
}
