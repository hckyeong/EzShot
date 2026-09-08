using System.Text;

namespace EzShot.App.Services;

public static class ScrollCaptureDiagnosticFormatter
{
    // 단계 이름을 사용자에게 익숙한 한국어로 표시합니다.
    public static string StageName(ScrollCaptureStage stage) => stage switch
    {
        ScrollCaptureStage.Selecting => "영역 선택",
        ScrollCaptureStage.Confirming => "선택 확정",
        ScrollCaptureStage.Preparing => "촬영 준비",
        ScrollCaptureStage.Capturing => "스크롤 촬영",
        ScrollCaptureStage.Stitching => "이미지 합성",
        _ => "단계 미확인"
    };

    // 수집 중단과 추정 연결을 구분하고 실패·취소를 우선하여 결과를 요약합니다.
    public static string FormatSummary(ScrollCaptureDiagnosticSnapshot snapshot)
    {
        var state = snapshot.FailureSnapshot ?? snapshot;
        var status = state.IsFailure ? "실패" : state.IsCanceled ? "취소"
            : state.IsPartial ? (state.CollectionStop is null && state.EstimatedJoinCount > 0 ? "추정 연결 포함" : "부분 캡처")
            : state.IsCompleted ? "완료" : "진행 중";
        var fact = state.IsFailure ? FailureFact(state)
            : state.IsCanceled ? (state.Measurements.TryGetValue("PNG 생성", out var pngState) && pngState == "완료"
                ? "PNG는 생성되어 캡처 기록에 남아 있습니다. 결과 이미지 전환은 완료되지 않았습니다."
                : "사용자가 캡처를 취소했습니다.")
                + (string.IsNullOrWhiteSpace(state.SelectionUnavailableReason) ? "" : $"\n취소 직전 선택 불가 사유: {state.SelectionUnavailableReason}")
            : state.IsPartial ? PartialResultFact(state)
            : state.IsCompleted ? "PNG 생성 및 결과창 표시를 완료했습니다. 파일 저장은 결과창에서 진행하세요."
            : "현재까지 확인된 수집 결과입니다.";
        var next = state.IsFailure ? state.NextAction ?? DefaultNextAction(state) : "";
        var failure = state.IsFailure ? $" [{state.FailureCode}]\n실패 위치: {state.FailureLocation}" : "";
        return $"{StageName(state.Stage)} · {status}{failure}\n{fact}\n휠 전송 {state.WheelCount}회 · 확정 프레임 {state.FrameCount}개 · 출력 높이 {state.OutputHeight}px · 이동 미확인 {state.NoMovementCount}회"
            + (string.IsNullOrWhiteSpace(next) ? "" : $"\n다음 확인: {next}")
            + (snapshot.CleanupFailures.Length == 0 ? "" : $"\n정리 오류: {snapshot.CleanupFailures.Length}건 · 세부 정보에서 확인하세요.");
    }

    // 실제 중단 관측이 있을 때만 미완료를 안내하고 추정 이음새 수를 별도로 표시합니다.
    private static string PartialResultFact(ScrollCaptureDiagnosticSnapshot snapshot)
    {
        var fact = snapshot.CollectionStop is { } stop
            ? (snapshot.FrameCount == 1 ? "스크롤 이동 미확인 · 첫 화면만 PNG로 생성했습니다." : "확보한 구간을 PNG 한 장으로 생성했습니다. 전체 페이지 촬영은 완료되지 않았습니다.")
                + $"\n수집 중단: [{stop.FailureCode}] {stop.Observation}"
            : "수집한 화면을 PNG 한 장으로 생성했습니다.";
        if (snapshot.EstimatedJoinCount > 0)
            fact += $"\n추정 연결 포함 · {snapshot.EstimatedJoinCount}개 이음새 · 연결 위치를 확인하세요.";
        return fact + "\n생성한 PNG는 결과창에서 저장할 수 있습니다.";
    }

    // 명시적 오류 코드와 구조화된 전경 관측만으로 다음 확인을 안내합니다.
    private static string DefaultNextAction(ScrollCaptureDiagnosticSnapshot snapshot) => snapshot.FailureCode switch
    {
        "SC-NOMOVE" => "선택한 클릭 위치에서 직접 휠을 움직여 화면이 스크롤되는지 확인하세요.",
        "SC-STABILITY" => "추가 입력 없이도 화면 내용이 계속 바뀌는지 확인하고 동일 위치 판정 값을 복사하세요.",
        "SC-PROCESSING-TIMEOUT" => "상세 진단의 촬영·인코딩·비교 시간과 완료 표본 수를 복사하세요.",
        "SC-OVERLAP" => "상세 진단을 복사하고 중복·고정·반복 영역이 있는지 확인하세요. 원인은 아직 확정되지 않았습니다.",
        "SC-LIMIT" => "더 작은 단위영역을 선택한 뒤 다시 시도하세요.",
        "SC-CAPTURE" or "SC-STITCH" => "상세 진단을 복사해 캡처 또는 합성 실패 정보를 확인하세요.",
        "SC-INPUT" => "선택한 위치에서 직접 휠이 동작하는지 확인하고 상세 진단을 복사하세요.",
        "SC-TARGET" => "대상 창이 이동했거나 종료되었는지 확인하세요.",
        "SC-FOCUS" => FindForeground(snapshot.Exception)?.ForegroundState switch
        {
            ScrollCaptureForegroundState.EzShotWindow => "어떤 EzShot 창이 나타났는지 확인하고 상세 진단을 복사하세요.",
            ScrollCaptureForegroundState.OtherWindow => "캡처 대상 창을 활성화한 뒤 다시 시도하세요.",
            _ => "활성 상태를 확인하지 못한 원인은 미확정입니다. 상세 진단을 복사하고 대상 창의 현재 상태를 확인하세요."
        },
        _ => "대상 창의 활성 상태와 선택 영역을 확인한 뒤 다시 시도하세요."
    };

    // 예외 문구 대신 구조화된 전경 상태로 확인된 사실만 설명합니다.
    private static string FailureFact(ScrollCaptureDiagnosticSnapshot snapshot)
    {
        if (!string.IsNullOrWhiteSpace(snapshot.Observation)) return snapshot.Observation;
        return FindForeground(snapshot.Exception)?.ForegroundState switch
        {
            ScrollCaptureForegroundState.EzShotWindow => "EzShot 창이 활성화된 상태가 확인되었습니다.",
            ScrollCaptureForegroundState.OtherWindow => "대상과 다른 창이 활성화된 상태가 확인되었습니다.",
            ScrollCaptureForegroundState.Unavailable => "활성 창을 확인하지 못했습니다. 원인은 미확정입니다.",
            ScrollCaptureForegroundState.UnknownProcess => "활성 창의 프로세스를 확인하지 못했습니다. 원인은 미확정입니다.",
            _ => "작업 중 오류가 발생했습니다. 원인은 미확정입니다."
        };
    }

    // 내부 예외에서 구조화된 전경 관측 정보를 찾습니다.
    private static ScrollCaptureDiagnosticException? FindForeground(ScrollCaptureDiagnosticException? exception)
    {
        if (exception is null || exception.ForegroundState is not null) return exception;
        foreach (var inner in exception.InnerExceptions)
        {
            var found = FindForeground(inner);
            if (found?.ForegroundState is not null) return found;
        }
        return null;
    }

    // 복사 가능한 세부 정보에 실행 식별자와 실제 수치 및 분리된 정리 오류를 표시합니다.
    public static string FormatDetails(ScrollCaptureDiagnosticSnapshot snapshot)
    {
        var s = snapshot.FailureSnapshot ?? snapshot;
        var text = new StringBuilder(FormatSummary(snapshot));
        text.AppendLine().AppendLine($"빌드: {s.BuildIdentifier}")
            .AppendLine($"세션: {s.SessionId}")
            .AppendLine($"시작: {s.StartedAt:O}")
            .AppendLine($"종료: {(s.EndedAt is { } end ? end.ToString("O") : "진행 중")}")
            .AppendLine($"경과: {s.Elapsed.TotalMilliseconds:F0}ms")
            .AppendLine($"현재 위치: {s.Location}")
            .AppendLine($"마지막 성공: {(s.LastSucceededStage is { } stage ? StageName(stage) : "없음")}")
            .AppendLine($"실패 위치: {s.FailureLocation ?? "없음"}")
            .AppendLine($"오류 코드: {s.FailureCode ?? "없음"}")
            .AppendLine($"추정 연결 수: {s.EstimatedJoinCount}개 이음새")
            .AppendLine($"직전 선택 불가 사유: {s.SelectionUnavailableReason ?? "없음"}")
            .AppendLine($"선택 영역: {(s.Bounds is { } bounds ? $"X={bounds.X}, Y={bounds.Y}, 너비={bounds.Width}, 높이={bounds.Height}" : "미확인")}")
            .AppendLine($"대상 창 핸들: {Handle(s.Window)} / 루트 창 핸들: {Handle(s.RootWindow)}")
            .AppendLine($"대상 프로세스: {Number(s.ProcessId)} / 루트 프로세스: {Number(s.RootProcessId)}")
            .AppendLine($"입력 좌표: {s.InputX?.ToString() ?? "미확인"}, {s.InputY?.ToString() ?? "미확인"}");
        foreach (var measurement in s.Measurements.OrderBy(pair => pair.Key))
            text.AppendLine($"실측 {measurement.Key}: {measurement.Value}");
        if (snapshot.CollectionStop is { } stop)
        {
            text.AppendLine($"수집 중단 위치: {stop.FailureLocation} · {stop.FailureCode} · {stop.Elapsed.TotalMilliseconds:F0}ms");
            if (stop.Exception is { } cause) AppendException(text, cause, "수집 중단 예외");
        }
        if (s.Exception is { } exception) AppendException(text, exception, "첫 예외");
        foreach (var cleanup in snapshot.CleanupFailures) AppendException(text, cleanup, "정리 오류");
        return text.ToString().TrimEnd();
    }

    // 미관측 또는 영 값의 창 핸들을 확인된 창으로 표시하지 않습니다.
    private static string Handle(nint? value) => value is null || value == 0 ? "미확인" : $"0x{value.Value.ToInt64():X}";
    // 미관측 또는 영 값의 프로세스를 확인된 프로세스로 표시하지 않습니다.
    private static string Number(uint? value) => value is null || value == 0 ? "미확인" : value.Value.ToString();

    // 예외와 내부 예외의 종류 및 원래 메시지를 계층별로 표시합니다.
    private static void AppendException(StringBuilder text, ScrollCaptureDiagnosticException exception, string label)
    {
        text.AppendLine($"{label} 종류: {exception.Type}").AppendLine($"{label} 메시지: {exception.Message}");
        if (exception.ForegroundState is not null)
        {
            text.AppendLine($"전경 확인 위치: {exception.ForegroundStage}")
                .AppendLine($"기대 창 핸들: {Handle(exception.ExpectedWindow)} / 실제 창 핸들: {Handle(exception.ActualWindow)}")
                .AppendLine($"기대 프로세스: {Number(exception.ExpectedProcessId)} / 실제 프로세스: {Number(exception.ActualProcessId)}");
        }
        foreach (var inner in exception.InnerExceptions) AppendException(text, inner, "내부 예외");
    }
}
