using System.Diagnostics;
using EzShot.Core.Capture;

namespace EzShot.App.Services;

internal readonly record struct ScrollFrameComparison(ScrollCaptureOverlapResult Overlap, bool IsStationary);

// 확정 화면과 후보의 이동량을 한 번의 경량 비교로 판정합니다.
internal interface IScrollCaptureFrameAnalyzer
{
    // 예상 이동 주변을 먼저 검사하며 정지 판정도 같은 결과에 포함합니다.
    Task<ScrollFrameComparison> CompareAsync(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        int? expectedShift, CancellationToken token);
}

internal sealed class ScrollCaptureFrameAnalyzer(ScrollCaptureDiagnosticSession? diagnostics) : IScrollCaptureFrameAnalyzer
{
    private readonly ScrollCaptureOverlapDetector detector = new();

    // 별도의 안정화·동적 마스크·정지 탐색 없이 작은 띠 비교를 한 번 수행합니다.
    public Task<ScrollFrameComparison> CompareAsync(ScrollCaptureFrame previous, ScrollCaptureFrame current,
        int? expectedShift, CancellationToken token) => Task.Run(() =>
        {
            var started = Stopwatch.GetTimestamp();
            var overlap = detector.DetectExpected(previous, current, expectedShift, token);
            diagnostics?.RecordMeasurement("겹침 검사 시간", $"{Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}ms");
            return new ScrollFrameComparison(overlap, overlap.Status == ScrollCaptureOverlapStatus.Duplicate);
        }, token);
}
