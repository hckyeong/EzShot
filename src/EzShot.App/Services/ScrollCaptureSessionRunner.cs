using System.Diagnostics;
using EzShot.Core.Capture;

namespace EzShot.App.Services;

// 실제 입력·촬영·최종 PNG 인코딩을 누적 수집 정책에 연결합니다.
internal interface IScrollCaptureSessionOperations
{
    // 지정한 칸 수의 아래 휠을 전송하고 성공 시각을 알립니다.
    Task ScrollAsync(int detents, Action sent, CancellationToken token);
    // 선택 영역을 원시 픽셀로 촬영합니다.
    Task<ScrollCaptureFrame> CaptureAsync(CancellationToken token);
    // 누적 이미지를 PNG 한 장으로 인코딩합니다.
    Task<byte[]> EncodeResultAsync(ScrollCaptureFrame frame, CancellationToken token);
}

// 벽시계 변경과 관계없는 경과 시간과 취소 가능한 대기를 제공합니다.
internal class ScrollCaptureSessionClock
{
    private readonly Stopwatch stopwatch = Stopwatch.StartNew();
    public virtual TimeSpan Elapsed => stopwatch.Elapsed;
    // 검사에서는 대기만 가상 시간으로 실행할 수 있습니다.
    public virtual Task DelayAsync(TimeSpan delay, CancellationToken token) => Task.Delay(delay, token);
}

// ShareX 이식 엔진에 화면을 누적하고 수집 중단 뒤에도 PNG 한 장을 완성합니다.
internal sealed class ScrollCaptureSessionRunner
{
    private readonly IScrollCaptureSessionOperations operations;
    private readonly ScrollCaptureSessionOptions options;
    private readonly ScrollCaptureSessionClock clock;
    private TimeSpan sessionStart;
    private TimeSpan? inputStart;
    private int samples, comparisons, retries;
    private ScrollCaptureDiagnosticSession? Diagnostics => options.Diagnostics;

    // 운영체제 작업과 시계만 주입하고 제품과 검사에서 같은 합성 엔진을 사용합니다.
    public ScrollCaptureSessionRunner(IScrollCaptureSessionOperations operations, ScrollCaptureSessionOptions options,
        ScrollCaptureSessionClock? clock = null)
    {
        this.operations = operations;
        this.options = options;
        this.clock = clock ?? new ScrollCaptureSessionClock();
    }

    // 검증된 본문 이동을 누적하고 무입력 확인으로 마지막 이동·정지·판정 불가를 구분합니다.
    public async Task<BrowserScrollCaptureResult> RunAsync(CancellationToken token)
    {
        sessionStart = clock.Elapsed;
        Diagnostics?.RecordMeasurement("합성 엔진", "원시 본문 이동·정지 검증 · ShareX 하단 누적 · 누적 BGRA32");
        await DelayUntilAsync(clock.Elapsed + ScrollCaptureLimits.RenderDelay, "첫 촬영 대기", token);
        ScrollCaptureFrame? previous = await CaptureAsync(token);
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(previous, token);
        RecordAccepted(composer);
        string? stopReason = null;
        try
        {
            while (true)
            {
                CheckBudget(token);
                if (composer.AcceptedFrameCount >= ScrollCaptureLimits.MaximumFrameCount)
                    throw new ScrollCaptureOperationException("SC-LIMIT", "최대 프레임 수에 도달해 확보한 구간까지만 촬영합니다.");
                inputStart = clock.Elapsed;
                Diagnostics?.EnterStage(ScrollCaptureStage.Capturing, "휠 입력 전 검증");
                var sentAt = clock.Elapsed;
                Diagnostics?.RecordMeasurement("입력", "방식=SendInput, 칸수=2, 전송=대기");
                await operations.ScrollAsync(2, () =>
                {
                    sentAt = clock.Elapsed;
                    Diagnostics?.RecordWheelSent();
                    Diagnostics?.RecordMeasurement("입력", "방식=SendInput, 칸수=2, 전송=성공");
                }, token);
                CheckBudget(token);
                await DelayUntilAsync(sentAt + ScrollCaptureLimits.RenderDelay, "입력 후 렌더 대기", token);
                ScrollCaptureFrame? current = await CaptureAsync(token);
                if (current.Width != previous.Width || current.Height != previous.Height)
                    throw new ScrollCaptureOperationException("SC-TARGET", "촬영 프레임의 크기가 선택 영역과 달라졌습니다.");
                var result = await CompareAndAppendAsync(composer, previous, current, token);
                if (result.Status is ShareXScrollCaptureAppendStatus.Stationary or ShareXScrollCaptureAppendStatus.NoMatch)
                {
                    var stationaryCandidate = result.Status == ShareXScrollCaptureAppendStatus.Stationary;
                    // 미반영 후보를 해제하고 마지막 확정 화면을 유지해 짧은 이동이 확인 중 사라지지 않게 합니다.
                    current = null;
                    await DelayUntilAsync(clock.Elapsed + ScrollCaptureLimits.RetryDelay, "무입력 확인 대기", token);
                    retries++;
                    current = await CaptureAsync(token);
                    if (current.Width != previous.Width || current.Height != previous.Height)
                        throw new ScrollCaptureOperationException("SC-TARGET", "확인 프레임의 크기가 선택 영역과 달라졌습니다.");
                    result = await CompareAndAppendAsync(composer, previous, current, token);
                    if (result.Status == ShareXScrollCaptureAppendStatus.Stationary && stationaryCandidate)
                    {
                        Diagnostics?.RecordNoMovement(1);
                        if (composer.AcceptedFrameCount == 1)
                            throw new ScrollCaptureOperationException("SC-NOMOVE", "스크롤 이동 미확인 · 첫 화면만 촬영되었습니다.");
                        Diagnostics?.RecordMeasurement("종료 사유", "이전에 이동한 본문 구간의 정지를 무입력 촬영으로 확인하여 종료");
                        break;
                    }
                    if (result.Status is ShareXScrollCaptureAppendStatus.NoMatch or ShareXScrollCaptureAppendStatus.Stationary)
                        throw new ScrollCaptureOperationException("SC-OVERLAP", "확인 촬영 후에도 본문 이동 또는 정지를 검증하지 못해 확보한 화면까지만 촬영합니다.");
                }
                previous = current;
                inputStart = null;
                Diagnostics?.RecordNoMovement(0);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            token.ThrowIfCancellationRequested();
            stopReason = exception switch
            {
                ScrollCaptureOperationException failure => failure.Code,
                ScrollCaptureForegroundException => "SC-FOCUS",
                _ => "SC-UNKNOWN"
            };
            Diagnostics?.RecordCollectionStop(stopReason, exception);
            Diagnostics?.RecordMeasurement("종료 사유", stopReason);
        }
        previous = null;
        inputStart = null;
        if (stopReason is null) Diagnostics?.MarkStageSucceeded(ScrollCaptureStage.Capturing);
        return await FinalizeAsync(composer, stopReason, token);
    }

    // 본문 이동과 누적 연결 검증을 실행하고 실패 후보를 포함한 현재 측정값을 기록합니다.
    private async Task<ShareXScrollCaptureAppendResult> CompareAndAppendAsync(ShareXScrollCaptureComposer composer,
        ScrollCaptureFrame previous, ScrollCaptureFrame current, CancellationToken token)
    {
        CheckBudget(token);
        Diagnostics?.EnterStage(ScrollCaptureStage.Capturing, "본문 이동 검증·누적 합성");
        Diagnostics?.RecordMeasurement("본문 이동 판정", "현재 비교 진행 중");
        Diagnostics?.RecordMeasurement("누적 연결 검증", "현재 비교 진행 중");
        Diagnostics?.RecordMeasurement("누적 합성 작업 예약", "현재 비교 진행 중");
        Diagnostics?.RecordMeasurement("누적 합성", "현재 비교 진행 중");
        Diagnostics?.RecordMeasurement("보완 매칭", "현재 비교 진행 중");
        using var comparison = CancellationTokenSource.CreateLinkedTokenSource(token);
        comparison.CancelAfter(ScrollCaptureLimits.ComparisonTimeout);
        var started = clock.Elapsed;
        var previousResultBytes = composer.Result!.Bgra32Pixels.Length;
        try
        {
            var result = await Task.Run(() => composer.AppendVerified(current, comparison.Token), comparison.Token);
            comparisons++;
            RecordComparison(result);
            var committed = result.Status is ShareXScrollCaptureAppendStatus.Matched or ShareXScrollCaptureAppendStatus.Estimated;
            var reserved = (long)previousResultBytes + (committed ? composer.Result!.Bgra32Pixels.Length : 0) +
                previous.Bgra32Pixels.Length + current.Bgra32Pixels.Length + result.RegionWorkingBytes;
            Diagnostics?.RecordMeasurement("누적 합성 작업 예약", $"{reserved}바이트 / {ScrollCaptureLimits.MaximumCompositionWorkingBytes}바이트 · 이전·새 결과와 원시 두 화면 · 비교 예약={result.RegionWorkingBytes}바이트");
            if (committed)
            {
                if (result.Status == ShareXScrollCaptureAppendStatus.Estimated) Diagnostics?.RecordEstimatedJoin();
                RecordAccepted(composer);
            }
            // 이미 원자적으로 확정한 결과는 보존하고 다음 입력부터 시간 상한을 적용합니다.
            token.ThrowIfCancellationRequested();
            if (comparison.IsCancellationRequested || clock.Elapsed - started >= ScrollCaptureLimits.ComparisonTimeout)
                throw new ScrollCaptureOperationException("SC-PROCESSING-TIMEOUT", "행 매칭·누적 합성 시간 제한에 도달했습니다.");
            CheckBudget(token);
            return result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new ScrollCaptureOperationException("SC-PROCESSING-TIMEOUT", "행 매칭·누적 합성 시간 제한에 도달했습니다."); }
        catch (Exception exception) when (exception is not ScrollCaptureOperationException &&
            exception is InvalidOperationException or OverflowException)
        { throw new ScrollCaptureOperationException("SC-LIMIT", exception.Message, exception); }
        finally
        {
            Diagnostics?.RecordMeasurement("행 매칭·누적 합성 시간", $"{(clock.Elapsed - started).TotalMilliseconds:F1}ms");
            Diagnostics?.RecordMeasurement("판정 횟수", $"표본={samples}, 비교={comparisons}, 재촬영={retries}");
        }
    }

    // 수집 예산과 독립적인 제한 안에서 누적 이미지를 한 번만 PNG로 인코딩합니다.
    private async Task<BrowserScrollCaptureResult> FinalizeAsync(ShareXScrollCaptureComposer composer,
        string? stopReason, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var frame = composer.Result ?? throw new InvalidOperationException("누적 결과가 없습니다.");
        Diagnostics?.EnterStage(ScrollCaptureStage.Stitching, "최종 PNG 인코딩");
        options.Report(ScrollCaptureStage.Stitching, composer.AcceptedFrameCount, frame.Height);
        var started = clock.Elapsed;
        using var finalization = CancellationTokenSource.CreateLinkedTokenSource(token);
        finalization.CancelAfter(ScrollCaptureLimits.FinalizationTimeout);
        try
        {
            var output = await operations.EncodeResultAsync(frame, finalization.Token);
            token.ThrowIfCancellationRequested();
            if (finalization.IsCancellationRequested || clock.Elapsed - started >= ScrollCaptureLimits.FinalizationTimeout)
                throw new ScrollCaptureOperationException("SC-STITCH-TIMEOUT", "PNG 생성 시간 제한을 초과했습니다.");
            if (output.Length == 0 || output.LongLength > ScrollCaptureLimits.MaximumEncodedOutputBytes)
                throw new ScrollCaptureOperationException("SC-STITCH", "생성된 PNG가 비어 있거나 출력 안전 상한을 초과했습니다.");
            Diagnostics?.RecordMeasurement("PNG 생성", "완료");
            Diagnostics?.RecordMeasurement("PNG 인코딩 횟수", "1회 · 최종 누적 결과");
            Diagnostics?.RecordMeasurement("PNG 크기", $"{frame.Width}×{frame.Height}, {output.Length}바이트");
            if (stopReason is not null || composer.EstimatedJoinCount > 0) Diagnostics?.MarkPartialResult();
            return new BrowserScrollCaptureResult(output, composer.AcceptedFrameCount, frame.Height, stopReason, composer.EstimatedJoinCount);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new ScrollCaptureOperationException("SC-STITCH-TIMEOUT", "PNG 생성 시간 제한을 초과했습니다."); }
        catch (ScrollCaptureOperationException exception) when (exception.Code is not "SC-STITCH" and not "SC-STITCH-TIMEOUT")
        { throw new ScrollCaptureOperationException("SC-STITCH", "최종 PNG 생성 중 자원 제한 또는 인코딩 오류가 발생했습니다.", exception); }
        catch (Exception exception) when (exception is not OperationCanceledException and not ScrollCaptureOperationException and not OutOfMemoryException)
        { throw new ScrollCaptureOperationException("SC-STITCH", "확보한 화면의 PNG 인코딩에 실패했습니다.", exception); }
        finally
        { Diagnostics?.RecordMeasurement("최종 PNG 합성 시간", $"{(clock.Elapsed - started).TotalMilliseconds:F1}ms"); }
    }

    // 촬영 완료 시각과 단일 프레임 상한을 확인합니다.
    private async Task<ScrollCaptureFrame> CaptureAsync(CancellationToken token)
    {
        CheckBudget(token);
        Diagnostics?.EnterStage(ScrollCaptureStage.Capturing, "원시 화면 촬영");
        var started = clock.Elapsed;
        ScrollCaptureFrame frame;
        try { frame = await operations.CaptureAsync(token); }
        finally { Diagnostics?.RecordMeasurement("원시 화면 촬영 시간", $"{(clock.Elapsed - started).TotalMilliseconds:F1}ms"); }
        samples++;
        Diagnostics?.RecordMeasurement("완료 표본", samples.ToString());
        CheckBudget(token);
        try { ScrollCaptureLimits.ValidateFrameSize(frame.Width, frame.Height); }
        catch (InvalidOperationException exception)
        { throw new ScrollCaptureOperationException("SC-LIMIT", exception.Message, exception); }
        return frame;
    }

    // 입력 완료 시각부터 남은 렌더 시간만 기다립니다.
    private async Task DelayUntilAsync(TimeSpan due, string name, CancellationToken token)
    {
        CheckBudget(token);
        var started = clock.Elapsed;
        var remaining = due - started;
        Diagnostics?.EnterStage(ScrollCaptureStage.Capturing, name);
        if (remaining > TimeSpan.Zero) await clock.DelayAsync(remaining, token);
        Diagnostics?.RecordMeasurement(name, $"남은목표={Math.Max(0, remaining.TotalMilliseconds):F1}ms, 실제대기={(clock.Elapsed - started).TotalMilliseconds:F1}ms");
        CheckBudget(token);
    }

    // 사용자 취소와 수집 상한 뒤의 추가 입력을 막습니다.
    private void CheckBudget(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var sessionElapsed = clock.Elapsed - sessionStart;
        var inputElapsed = inputStart is { } start ? clock.Elapsed - start : TimeSpan.Zero;
        if (sessionElapsed >= ScrollCaptureLimits.SessionTimeout || inputElapsed >= ScrollCaptureLimits.InputProcessingTimeout)
        {
            Diagnostics?.RecordMeasurement("처리 상한", $"세션={sessionElapsed.TotalMilliseconds:F1}ms/180000ms, 현재입력={inputElapsed.TotalMilliseconds:F1}ms/10000ms");
            throw new ScrollCaptureOperationException("SC-PROCESSING-TIMEOUT", "수집 처리 시간 제한에 도달해 확보한 구간까지만 촬영합니다.");
        }
    }

    // UI와 진단에 엔진이 확정한 프레임 수와 누적 높이를 전달합니다.
    private void RecordAccepted(ShareXScrollCaptureComposer composer)
    {
        Diagnostics?.RecordFrameAccepted(composer.AcceptedFrameCount, composer.Result!.Height);
        options.Report(ScrollCaptureStage.Capturing, composer.AcceptedFrameCount, composer.Result!.Height);
    }

    // 현재 원시 이동 근거와 누적 검증을 기록하고 이전 성공 값이 실패 값처럼 남지 않게 합니다.
    private void RecordComparison(ShareXScrollCaptureAppendResult result)
    {
        Diagnostics?.RecordMeasurement("본문 이동 판정", result.MotionEvidence is { } motion
            ? $"상태={motion.Kind}, 이동량={motion.Displacement}, 지지구간={motion.SupportingRegions}, 세로구간={motion.SupportingBands}, 본문추적={motion.TrackedRegions}, 정지구간={motion.StationaryRegions}, 모호한구간={motion.AmbiguousRegions}, 사유={motion.Reason}"
            : "현재 원시 이동 근거 없음");
        Diagnostics?.RecordMeasurement("누적 연결 검증", result.AccumulationVerification ?? "현재 검증 근거 없음");
        var copyStart = result.Status is ShareXScrollCaptureAppendStatus.Matched or ShareXScrollCaptureAppendStatus.Estimated
            ? (result.MatchIndex + 1).ToString() : "없음";
        Diagnostics?.RecordMeasurement("누적 합성", $"상태={result.Status}, 복사시작={copyStart}, 하단제외={result.IgnoreBottomOffset}, 추가행={result.AddedRows}, 누적높이={result.OutputHeight}");
        Diagnostics?.RecordMeasurement("보완 매칭", result.RegionEvidence is { } evidence
            ? $"방식={evidence.Method}, 이동량={evidence.Displacement}, 지지구간={evidence.SupportingRegions}, 세로구간={evidence.SupportingBands}, 검증구간={evidence.VerifiedRegions}, 비교블록={evidence.ComparedBlocks}, 비교픽셀={evidence.ComparedPixels}, 유효픽셀={evidence.UsefulPixels}, 평균오차={evidence.MeanError:F4}, 후보차이={evidence.RunnerUpMargin:F4}, 작업자료={evidence.WorkingBytes}바이트"
            : result.MotionEvidence is not null ? "원시 본문 구간 검증 사용" : result.RegionWorkingBytes > 0 ? "검증된 연결 근거 없음" : "기본 행 매칭 사용");
    }
}
