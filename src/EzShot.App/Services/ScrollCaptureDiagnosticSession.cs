using System.Collections.Immutable;
using System.Diagnostics;
using EzShot.Core.Capture;

namespace EzShot.App.Services;

public sealed class ScrollCaptureDiagnosticSession
{
    private readonly object gate = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private ScrollCaptureDiagnosticSnapshot snapshot;
    public Guid SessionId { get; }

    // 실행 빌드와 독립 식별자를 가진 메모리 진단 세션을 시작합니다.
    public ScrollCaptureDiagnosticSession(string buildIdentifier)
    {
        SessionId = Guid.NewGuid();
        snapshot = new() { SessionId = SessionId, BuildIdentifier = buildIdentifier, StartedAt = DateTimeOffset.Now };
    }

    // 잠금 안에서 현재 경과 시간을 포함한 불변 상태를 반환합니다.
    public ScrollCaptureDiagnosticSnapshot GetSnapshot()
    {
        lock (gate) return snapshot with { Elapsed = clock.Elapsed };
    }

    // 종료되지 않은 세션에만 관측값 변경을 적용합니다.
    private void Update(Func<ScrollCaptureDiagnosticSnapshot, ScrollCaptureDiagnosticSnapshot> change)
    {
        lock (gate)
        {
            if (snapshot.EndedAt is null) snapshot = change(snapshot);
        }
    }

    // 실행 단계와 실제 호출 위치를 기록합니다.
    public void EnterStage(ScrollCaptureStage stage, string location) => Update(s => s with { Stage = stage, Location = location });
    // 마지막으로 성공한 단계를 기록합니다.
    public void MarkStageSucceeded(ScrollCaptureStage stage) => Update(s => s with { LastSucceededStage = stage });
    // 개인정보 없이 선택 영역과 대상 식별자 및 입력 좌표를 기록합니다.
    public void SetTarget(ScreenRect bounds, nint window, nint root, uint pid, uint rootPid, int x, int y) =>
        Update(s => s with { Bounds = bounds, Window = window, RootWindow = root, ProcessId = pid, RootProcessId = rootPid, InputX = x, InputY = y });
    // 직전 선택 불가 사유를 정상 취소 상태와 별도로 기록합니다.
    public void RecordSelectionUnavailable(string? reason) => Update(s => s with { SelectionUnavailableReason = reason });
    // 실제 성공한 휠 전송만 누적합니다.
    public void RecordWheelSent() => Update(s => s with { WheelCount = s.WheelCount + 1 });
    // 확정된 프레임 수와 출력 높이를 기록합니다.
    public void RecordFrameAccepted(int count, int outputHeight) => Update(s => s with { FrameCount = count, OutputHeight = outputHeight });
    // 추정으로 연결한 이음새 수를 누적하고 수집 중단과 별개인 품질 상태를 기록합니다.
    public void RecordEstimatedJoin() => Update(s => s with { EstimatedJoinCount = s.EstimatedJoinCount + 1, IsPartial = true });
    // 확인된 이동 미검출 횟수를 기록합니다.
    public void RecordNoMovement(int count) => Update(s => s with { NoMovementCount = count });
    // 안정화와 겹침 등 최신 실측값을 이름별로 보관합니다.
    public void RecordMeasurement(string name, string value) => Update(s => s with { Measurements = s.Measurements.SetItem(name, value) });

    // 수집 중단 당시의 첫 관측을 보존하되 PNG 생성과 결과창 표시의 후속 기록을 허용합니다.
    public void RecordCollectionStop(string code, Exception exception)
    {
        lock (gate)
        {
            if (snapshot.EndedAt is not null || snapshot.CollectionStop is not null) return;
            var stop = snapshot with { FailureCode = code, FailureLocation = snapshot.Location,
                Exception = Describe(exception), Observation = exception.Message, Elapsed = clock.Elapsed };
            snapshot = snapshot with { CollectionStop = stop };
        }
    }

    // PNG 생성 후 수집 중단 또는 추정 연결을 포함한 결과임을 기록합니다.
    public void MarkPartialResult() => Update(s => s with { IsPartial = true });

    // 첫 실패와 그 시점의 상태를 고정하고 집계된 후속 예외를 정리 오류로 분리합니다.
    public void Fail(string code, Exception exception, string? observation = null, string? nextAction = null)
    {
        lock (gate)
        {
            if (snapshot.EndedAt is not null) return;
            var errors = ExpandInOrder(exception).ToArray();
            var first = errors.Length > 0 ? errors[0] : exception;
            clock.Stop();
            snapshot = snapshot with
            {
                IsFailure = true, FailureCode = code, FailureLocation = snapshot.Location,
                Exception = Describe(first), Observation = observation, NextAction = nextAction,
                EndedAt = DateTimeOffset.Now, Elapsed = clock.Elapsed,
                CleanupFailures = snapshot.CleanupFailures.AddRange(errors.Skip(1).Select(Describe))
            };
            snapshot = snapshot with { FailureSnapshot = snapshot };
        }
    }

    // 정리 오류는 종료 뒤에도 별도로 추가하며 첫 실패를 변경하지 않습니다.
    public void AddCleanupFailure(Exception exception)
    {
        lock (gate) snapshot = snapshot with { CleanupFailures = snapshot.CleanupFailures.Add(Describe(exception)) };
    }

    // 기존 실패 또는 완료 상태를 유지하면서 정상 취소를 확정합니다.
    public void Cancel() => Finish(true);
    // 기존 실패 또는 취소 상태를 유지하면서 성공 종료를 확정합니다.
    public void Complete() => Finish(false);

    // 최초 종료 시각과 단조 경과 시간을 고정합니다.
    private void Finish(bool canceled)
    {
        lock (gate)
        {
            if (snapshot.EndedAt is not null) return;
            clock.Stop();
            snapshot = snapshot with { IsCanceled = canceled, IsCompleted = !canceled && !snapshot.IsPartial, EndedAt = DateTimeOffset.Now, Elapsed = clock.Elapsed };
        }
    }

    // 예외 객체를 보관하지 않고 종류와 메시지 및 구조화된 전경 관측값을 복사합니다.
    private static ScrollCaptureDiagnosticException Describe(Exception exception)
    {
        var inners = exception is AggregateException aggregate
            ? aggregate.InnerExceptions.Select(Describe).ToImmutableArray()
            : exception.InnerException is { } inner ? ImmutableArray.Create(Describe(inner)) : [];
        var result = new ScrollCaptureDiagnosticException(exception.GetType().FullName ?? exception.GetType().Name, exception.Message, inners);
        return exception is ScrollCaptureForegroundException foreground
            ? result with { ForegroundState = foreground.ForegroundState, ForegroundStage = foreground.Stage,
                ExpectedWindow = foreground.ExpectedWindow, ActualWindow = foreground.ActualWindow,
                ExpectedProcessId = foreground.ExpectedProcessId, ActualProcessId = foreground.ActualProcessId }
            : result;
    }

    // 집계 순서를 유지하여 최초 작업 예외가 뒤따른 정리 예외와 바뀌지 않도록 합니다.
    private static IEnumerable<Exception> ExpandInOrder(Exception exception)
    {
        if (exception is AggregateException aggregate && aggregate.InnerExceptions.Count > 0)
        {
            foreach (var inner in aggregate.InnerExceptions)
                foreach (var item in ExpandInOrder(inner)) yield return item;
        }
        else yield return exception;
    }
}
