using EzShot.App.Services;
using EzShot.Core.Capture;

namespace EzShot.Core.Tests;

public sealed class ScrollCaptureDiagnosticTests
{
    // 보완 근거는 상세 측정에 남고 정상 완료를 추정이나 수집 중단으로 바꾸지 않습니다.
    [Fact]
    public void Region_Evidence_Measurement_Preserves_Completion_Summary()
    {
        var session = new ScrollCaptureDiagnosticSession("보완 검사");
        session.RecordFrameAccepted(2, 1403);
        session.RecordMeasurement("보완 매칭", "방법=복수구간, 이동량=133, 구간=3, 블록=12");
        session.Complete();
        var snapshot = session.GetSnapshot();
        Assert.True(snapshot.IsCompleted);
        Assert.Equal(0, snapshot.EstimatedJoinCount);
        Assert.Null(snapshot.CollectionStop);
        var summary = ScrollCaptureDiagnosticFormatter.FormatSummary(snapshot);
        Assert.Contains("PNG 생성 및 결과창 표시를 완료했습니다.", summary);
        Assert.DoesNotContain("추정 연결 포함", summary);
        Assert.DoesNotContain("수집 중단", summary);
        Assert.Contains("실측 보완 매칭: 방법=복수구간, 이동량=133, 구간=3, 블록=12",
            ScrollCaptureDiagnosticFormatter.FormatDetails(snapshot));
    }

    // 추정만 포함한 결과는 중단이나 전체 페이지 미완료로 표시하지 않습니다.
    [Fact]
    public void Estimated_Joins_Without_Stop_Are_Reported_As_Quality_Information()
    {
        var session = new ScrollCaptureDiagnosticSession("추정 검사");
        session.RecordFrameAccepted(3, 1800);
        session.RecordEstimatedJoin();
        session.RecordEstimatedJoin();
        session.MarkPartialResult();
        session.Complete();
        var snapshot = session.GetSnapshot();
        var summary = ScrollCaptureDiagnosticFormatter.FormatSummary(snapshot);
        Assert.True(snapshot.IsPartial);
        Assert.False(snapshot.IsCompleted);
        Assert.Equal(2, snapshot.EstimatedJoinCount);
        Assert.Null(snapshot.CollectionStop);
        Assert.Contains("추정 연결 포함 · 2개 이음새", summary);
        Assert.DoesNotContain("수집 중단", summary);
        Assert.DoesNotContain("전체 페이지 촬영은 완료되지 않았습니다", summary);
        session.RecordEstimatedJoin();
        Assert.Equal(2, session.GetSnapshot().EstimatedJoinCount);
    }

    // 수집 중단과 추정이 함께 있으면 두 사실과 이음새 수를 모두 보존합니다.
    [Fact]
    public void Estimated_Joins_And_Collection_Stop_Are_Both_Reported()
    {
        var session = new ScrollCaptureDiagnosticSession("추정 중단 검사");
        session.RecordFrameAccepted(3, 1800);
        session.RecordEstimatedJoin();
        session.RecordCollectionStop("SC-INPUT", new Exception("입력 중단"));
        session.MarkPartialResult();
        session.Complete();
        var summary = ScrollCaptureDiagnosticFormatter.FormatSummary(session.GetSnapshot());
        Assert.Contains("부분 캡처", summary);
        Assert.Contains("수집 중단: [SC-INPUT] 입력 중단", summary);
        Assert.Contains("추정 연결 포함 · 1개 이음새", summary);
        Assert.Contains("전체 페이지 촬영은 완료되지 않았습니다", summary);
    }

    // 추정 품질 상태가 존재해도 최종 실패와 취소의 우선 표시를 유지합니다.
    [Theory]
    [InlineData(true, "실패")]
    [InlineData(false, "취소")]
    public void Failure_And_Cancellation_Take_Precedence_Over_Estimates(bool fail, string status)
    {
        var session = new ScrollCaptureDiagnosticSession("우선순위 검사");
        session.RecordEstimatedJoin();
        if (fail) session.Fail("SC-STITCH", new Exception("합성 실패"));
        else session.Cancel();
        var snapshot = session.GetSnapshot();
        Assert.Contains($"· {status}", ScrollCaptureDiagnosticFormatter.FormatSummary(snapshot));
        Assert.Contains("추정 연결 수: 1개 이음새", ScrollCaptureDiagnosticFormatter.FormatDetails(snapshot));
        Assert.False(snapshot.IsCompleted);
    }

    // 추정 없이 완료한 결과의 기존 완료 안내를 보존합니다.
    [Fact]
    public void Completion_Without_Estimates_Preserves_Existing_Summary()
    {
        var session = new ScrollCaptureDiagnosticSession("완료 검사");
        session.Complete();
        var summary = ScrollCaptureDiagnosticFormatter.FormatSummary(session.GetSnapshot());
        Assert.Contains("PNG 생성 및 결과창 표시를 완료했습니다.", summary);
        Assert.DoesNotContain("추정 연결 포함", summary);
        Assert.DoesNotContain("수집 중단", summary);
    }

    // 수집 오류는 첫 관측을 보존하면서 부분 PNG 생성·표시의 후속 관측을 허용합니다.
    [Fact]
    public void Collection_Stop_Does_Not_Freeze_Partial_Png_Finalization()
    {
        var session = new ScrollCaptureDiagnosticSession("부분 PNG 검사");
        session.EnterStage(ScrollCaptureStage.Capturing, "겹침 판정");
        session.RecordFrameAccepted(2, 1500);
        session.RecordCollectionStop("SC-OVERLAP", new Exception("첫 중단"));
        var first = session.GetSnapshot().CollectionStop;
        Assert.Null(session.GetSnapshot().EndedAt);
        session.RecordCollectionStop("SC-LATE", new Exception("후속 중단"));
        session.EnterStage(ScrollCaptureStage.Stitching, "PNG 결과창 표시");
        session.RecordMeasurement("PNG 생성", "완료");
        session.MarkPartialResult();
        session.Complete();
        var result = session.GetSnapshot();
        Assert.Same(first, result.CollectionStop);
        Assert.False(result.IsCompleted);
        Assert.False(result.IsFailure);
        Assert.True(result.IsPartial);
        Assert.NotNull(result.EndedAt);
        Assert.Contains("PNG 한 장", ScrollCaptureDiagnosticFormatter.FormatSummary(result));
        Assert.Contains("첫 중단", ScrollCaptureDiagnosticFormatter.FormatDetails(result));
        Assert.Contains("실측 PNG 생성: 완료", ScrollCaptureDiagnosticFormatter.FormatDetails(result));
    }

    // 합성 실패는 수집 중단 원인을 지우지 않고 별도의 최종 실패로 남습니다.
    [Fact]
    public void Stitch_Failure_Preserves_Collection_Stop_Separately()
    {
        var session = new ScrollCaptureDiagnosticSession("합성 실패 검사");
        session.RecordCollectionStop("SC-INPUT", new Exception("입력 중단"));
        session.EnterStage(ScrollCaptureStage.Stitching, "최종 PNG 합성");
        session.Fail("SC-STITCH", new Exception("인코딩 실패"));
        Assert.Equal("SC-STITCH", session.GetSnapshot().FailureCode);
        Assert.Equal("SC-INPUT", session.GetSnapshot().CollectionStop!.FailureCode);
        var details = ScrollCaptureDiagnosticFormatter.FormatDetails(session.GetSnapshot());
        Assert.Contains("입력 중단", details);
        Assert.Contains("인코딩 실패", details);
    }

    // 코드별 다음 확인이 실제 실패 종류에 맞는 행동을 제시하는지 확인합니다.
    [Theory]
    [InlineData("SC-NOMOVE", "선택한 클릭 위치에서 직접 휠")]
    [InlineData("SC-STABILITY", "동일 위치 판정 값")]
    [InlineData("SC-PROCESSING-TIMEOUT", "촬영·인코딩·비교 시간")]
    [InlineData("SC-OVERLAP", "중복·고정·반복 영역")]
    [InlineData("SC-LIMIT", "더 작은 단위영역")]
    [InlineData("SC-CAPTURE", "상세 진단을 복사해")]
    [InlineData("SC-STITCH", "상세 진단을 복사해")]
    [InlineData("SC-INPUT", "직접 휠이 동작하는지")]
    [InlineData("SC-TARGET", "이동했거나 종료되었는지")]
    [InlineData("SC-UNKNOWN", "대상 창의 활성 상태와 선택 영역")]
    public void NextActionFollowsExplicitFailureCode(string code, string expected)
    {
        var session = new ScrollCaptureDiagnosticSession("빌드");
        session.Fail(code, new Exception("오류"));
        Assert.Contains("다음 확인: ", ScrollCaptureDiagnosticFormatter.FormatSummary(session.GetSnapshot()));
        Assert.Contains(expected, ScrollCaptureDiagnosticFormatter.FormatSummary(session.GetSnapshot()));
    }

    // 전경 미관측은 다른 창 전환으로 단정하지 않고 구조화된 상태에 따라 안내합니다.
    [Theory]
    [InlineData(0, 0, "원인은 미확정")]
    [InlineData(55, 0, "원인은 미확정")]
    [InlineData(55, 99, "어떤 EzShot 창이 나타났는지")]
    [InlineData(55, 123, "캡처 대상 창을 활성화")]
    public void FocusNextActionUsesObservedForeground(int actualWindow, uint actualProcess, string expected)
    {
        var session = new ScrollCaptureDiagnosticSession("빌드");
        session.Fail("SC-FOCUS", new ScrollCaptureForegroundException(42, actualWindow, 100, actualProcess, 99, "입력 직전"));
        var next = ScrollCaptureDiagnosticFormatter.FormatSummary(session.GetSnapshot()).Split("다음 확인: ")[1];
        Assert.Contains(expected, next);
        if (actualWindow == 0) Assert.DoesNotContain("캡처 대상 창을 활성화", next);
    }

    // 호출자가 전달한 다음 확인은 코드에 따른 기본 안내보다 우선합니다.
    [Fact]
    public void ExplicitNextActionOverridesCodeDefault()
    {
        var session = new ScrollCaptureDiagnosticSession("빌드");
        session.Fail("SC-LIMIT", new Exception("오류"), nextAction: "먼저 상세 진단의 출력 높이를 확인하세요.");
        var summary = ScrollCaptureDiagnosticFormatter.FormatSummary(session.GetSnapshot());
        Assert.Contains("다음 확인: 먼저 상세 진단의 출력 높이를 확인하세요.", summary);
        Assert.DoesNotContain("더 작은 단위영역", summary);
    }

    // 실패 뒤의 수치 및 취소가 최초 실패 시점과 원인을 덮어쓰지 않는지 검증합니다.
    [Fact]
    public void FirstFailureFreezesObservedState()
    {
        var session = new ScrollCaptureDiagnosticSession("검증 빌드");
        session.EnterStage(ScrollCaptureStage.Capturing, "휠 전송");
        session.RecordWheelSent();
        session.RecordFrameAccepted(2, 900);
        session.Fail("SC-INPUT", new InvalidOperationException("첫 오류"));
        var frozen = session.GetSnapshot().FailureSnapshot;
        session.RecordWheelSent();
        session.RecordFrameAccepted(5, 2000);
        session.RecordNoMovement(9);
        session.EnterStage(ScrollCaptureStage.Stitching, "늦은 진행");
        session.Fail("SC-LATE", new Exception("늦은 오류"));
        session.Cancel();
        session.Complete();
        session.AddCleanupFailure(new Exception("정리 실패"));
        var actual = session.GetSnapshot();
        Assert.True(actual.IsFailure);
        Assert.False(actual.IsCanceled);
        Assert.False(actual.IsCompleted);
        Assert.Equal("SC-INPUT", actual.FailureCode);
        Assert.Equal("첫 오류", actual.Exception!.Message);
        Assert.Equal(1, actual.WheelCount);
        Assert.Equal(2, actual.FrameCount);
        Assert.Equal(900, actual.OutputHeight);
        Assert.Equal(0, actual.NoMovementCount);
        Assert.Equal(ScrollCaptureStage.Capturing, actual.Stage);
        Assert.Same(frozen, actual.FailureSnapshot);
        Assert.Empty(frozen!.CleanupFailures);
        Assert.Single(actual.CleanupFailures);
    }

    // 선택 불가 관측과 사용자의 정상 취소 및 후속 정리 오류를 분리합니다.
    [Fact]
    public void CancellationKeepsSelectionReasonSeparate()
    {
        var session = new ScrollCaptureDiagnosticSession("빌드");
        session.RecordSelectionUnavailable("선택 영역이 너무 작습니다.");
        session.Cancel();
        session.AddCleanupFailure(new Exception("정리 실패"));
        var actual = session.GetSnapshot();
        Assert.True(actual.IsCanceled);
        Assert.False(actual.IsFailure);
        Assert.Equal("선택 영역이 너무 작습니다.", actual.SelectionUnavailableReason);
        Assert.Contains("취소", ScrollCaptureDiagnosticFormatter.FormatSummary(actual));
        Assert.Contains("정리 오류: 1건", ScrollCaptureDiagnosticFormatter.FormatSummary(actual));
    }

    // 결과 전환 취소는 생성된 PNG 기록을 안내하고 촬영 취소는 기존 문구를 유지합니다.
    [Fact]
    public void CancellationDistinguishesCreatedPngFromCaptureCancellation()
    {
        var capture = new ScrollCaptureDiagnosticSession("빌드");
        capture.Cancel();
        var result = new ScrollCaptureDiagnosticSession("빌드");
        result.RecordMeasurement("PNG 생성", "완료");
        result.Cancel();

        var captureSummary = ScrollCaptureDiagnosticFormatter.FormatSummary(capture.GetSnapshot());
        var resultSummary = ScrollCaptureDiagnosticFormatter.FormatSummary(result.GetSnapshot());
        Assert.Contains("사용자가 캡처를 취소했습니다.", captureSummary);
        Assert.DoesNotContain("캡처 기록에 남아 있습니다", captureSummary);
        Assert.Contains("PNG는 생성되어 캡처 기록에 남아 있습니다.", resultSummary);
        Assert.Contains("결과 이미지 전환은 완료되지 않았습니다.", resultSummary);
        Assert.DoesNotContain("사용자가 캡처를 취소했습니다.", resultSummary);
    }

    // 모든 제품 단계를 한국어로 표시하면서 기존 열거형 수치를 유지합니다.
    [Theory]
    [InlineData(ScrollCaptureStage.Selecting, "영역 선택")]
    [InlineData(ScrollCaptureStage.Confirming, "선택 확정")]
    [InlineData(ScrollCaptureStage.Preparing, "촬영 준비")]
    [InlineData(ScrollCaptureStage.Capturing, "스크롤 촬영")]
    [InlineData(ScrollCaptureStage.Stitching, "이미지 합성")]
    public void SummaryNamesEveryStage(ScrollCaptureStage stage, string expected)
    {
        var session = new ScrollCaptureDiagnosticSession("빌드");
        session.EnterStage(stage, "호출 위치");
        session.Fail("SC-TEST", new Exception("오류"));
        Assert.StartsWith(expected, ScrollCaptureDiagnosticFormatter.FormatSummary(session.GetSnapshot()));
        Assert.Equal(0, (int)ScrollCaptureStage.Preparing);
        Assert.Equal(1, (int)ScrollCaptureStage.Capturing);
        Assert.Equal(2, (int)ScrollCaptureStage.Stitching);
    }

    // 전경 창 미관측을 다른 창 전환으로 단정하지 않고 실제 식별자를 보존합니다.
    [Fact]
    public void ForegroundUnavailableRemainsUnconfirmed()
    {
        var session = new ScrollCaptureDiagnosticSession("빌드");
        session.SetTarget(new ScreenRect(-100, 20, 600, 400), 42, 42, 123, 123, 50, 70);
        session.Fail("SC-FOREGROUND", new ScrollCaptureForegroundException(42, 0, 123, 0, 99, "입력 직전"));
        var detail = ScrollCaptureDiagnosticFormatter.FormatDetails(session.GetSnapshot());
        Assert.Contains("원인은 미확정", detail);
        Assert.Contains("실제 창 핸들: 미확인", detail);
        Assert.Contains("실제 프로세스: 미확인", detail);
        Assert.Contains("0x2A", detail);
        Assert.Contains("X=-100", detail);
        Assert.DoesNotContain("다른 창이 활성화", detail);
    }

    // 성공 종료 뒤 늦은 오류나 수치가 완료 결과를 바꾸지 않는지 확인합니다.
    [Fact]
    public void SuccessfulCompletionIsTerminal()
    {
        var session = new ScrollCaptureDiagnosticSession("빌드");
        session.Complete();
        var before = session.GetSnapshot();
        session.Fail("SC-LATE", new Exception("늦은 오류"));
        session.RecordWheelSent();
        session.RecordMeasurement("겹침", "0");
        Assert.Equal(before, session.GetSnapshot());
    }

    // 중첩 집계 예외에서도 첫 작업 원인과 후속 정리 오류 순서를 유지합니다.
    [Fact]
    public void NestedAggregatePreservesPrimaryFailure()
    {
        var session = new ScrollCaptureDiagnosticSession("빌드");
        session.Fail("SC-TEST", new AggregateException(new AggregateException(new Exception("원인"), new Exception("첫 정리")), new Exception("둘째 정리")));
        var actual = session.GetSnapshot();
        Assert.Equal("원인", actual.Exception!.Message);
        Assert.Equal(new[] { "첫 정리", "둘째 정리" }, actual.CleanupFailures.Select(error => error.Message));
    }

    // 독립 세션과 불변 관측값을 유지하고 동일 측정항목의 무제한 이력을 쌓지 않습니다.
    [Fact]
    public void SessionsAndMeasurementSnapshotsAreIndependent()
    {
        var first = new ScrollCaptureDiagnosticSession("첫 빌드");
        var second = new ScrollCaptureDiagnosticSession("둘째 빌드");
        first.RecordMeasurement("안정화", "1");
        var old = first.GetSnapshot();
        for (var i = 0; i < 100; i++) first.RecordMeasurement("안정화", i.ToString());
        Assert.NotEqual(first.SessionId, second.SessionId);
        Assert.Equal("1", old.Measurements["안정화"]);
        Assert.Single(first.GetSnapshot().Measurements);
        Assert.Empty(second.GetSnapshot().Measurements);
        Assert.Equal(ScrollCaptureStage.Selecting, second.GetSnapshot().Stage);
    }

    // 동시 휠 성공 관측을 유실하지 않고 기록하는지 확인합니다.
    [Fact]
    public void ConcurrentWheelObservationsAreAtomic()
    {
        var session = new ScrollCaptureDiagnosticSession("빌드");
        Parallel.For(0, 1000, _ => session.RecordWheelSent());
        Assert.Equal(1000, session.GetSnapshot().WheelCount);
    }
}
