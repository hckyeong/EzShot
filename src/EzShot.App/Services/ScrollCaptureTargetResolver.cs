using System.Diagnostics;
using System.Runtime.InteropServices;
using EzShot.Core.Capture;

namespace EzShot.App.Services;

/// <summary>창 신원을 유지하며 표준 스크롤 패널과 UIA 웹 문서의 본문을 판별합니다.</summary>
public sealed class ScrollCaptureTargetResolver
{
    private const int MaximumAncestors = 24;
    private const int MaximumCalls = 160;
    private static readonly ScrollCaptureResolverWorker Worker = new();

    // 최신 좌표 요청만 대기시키고 실제 UIA 작업은 하나의 MTA에서 직렬 실행합니다.
    public Task<ScrollCaptureTargetResolution> ResolveAsync(UnitRegionSelectionResult selection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        return Worker.Enqueue(generation => Resolve(selection, generation, null, cancellationToken), cancellationToken);
    }

    // 같은 입력점에서 문서 신원과 경계를 다시 확인해 탭 전환과 레이아웃 변경을 거부합니다.
    public Task<ScrollCaptureTargetResolution> RevalidateAsync(ScrollCaptureTarget target,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Worker.Enqueue(generation => Resolve(target.WindowSelection, generation, target, cancellationToken), cancellationToken);
    }

    // 실제 세로 스크롤 패널과 최상위 웹 문서를 반환하며 미확인 내부 컨테이너는 거부합니다.
    private static ScrollCaptureTargetResolution Resolve(UnitRegionSelectionResult selection, long generation,
        ScrollCaptureTarget? expected, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var calls = 0;
        // 각 네이티브 호출 전에 취소와 전체 작업 예산을 확인합니다.
        void CheckBudget()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++calls > MaximumCalls || stopwatch.ElapsedMilliseconds > 1_500)
                throw new TimeoutException("스크롤 본문 확인 시간이 초과되었습니다.");
        }

        try
        {
            CheckBudget();
            if (!ScrollCaptureNativeTarget.HasSameWindowIdentityAndBounds(selection))
                return Failure("선택한 창의 신원 또는 경계가 변경되었습니다.");
            if (expected is null || expected.Source == ScrollCaptureTargetSource.NativeScrollBar)
            {
                if (ScrollCaptureNativeTarget.TryRead(selection, out var nativeBounds))
                {
                    if (!Contains(selection.Candidate.Bounds, nativeBounds)
                        || !Contains(nativeBounds, new ScreenRect(selection.InputPoint.X, selection.InputPoint.Y, 1, 1)))
                        return Failure("표준 스크롤 본문이 선택 창 또는 입력 위치와 일치하지 않습니다.");
                    ScrollCaptureLimits.ValidateFrameSize(nativeBounds.Width, nativeBounds.Height);
                    if (expected is not null && (expected.CaptureBounds != nativeBounds
                        || expected.NativeScrollWindowHandle != selection.WindowHandle))
                        return Failure("표준 스크롤 본문의 창 또는 경계가 변경되었습니다.");
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!ScrollCaptureNativeTarget.HasSameWindowIdentityAndBounds(selection))
                        return Failure("선택한 창의 신원 또는 경계가 변경되었습니다.");
                    return new(new ScrollCaptureTarget(selection, nativeBounds, generation, [],
                        source: ScrollCaptureTargetSource.NativeScrollBar), null);
                }
                if (expected is not null)
                    return Failure("선택한 표준 세로 스크롤바를 더 이상 확인할 수 없습니다.");
            }
            using var automation = new ScrollCaptureUiaClient(CheckBudget);
            var element = automation.FromPoint(selection.InputPoint.X, selection.InputPoint.Y);
            ScreenRect? documentBounds = null;
            int[]? runtimeId = null;
            var automationProcessId = 0;
            var reachedWindow = false;
            try
            {
                for (var depth = 0; element != nint.Zero && depth < MaximumAncestors; depth++)
                {
                    CheckBudget();
                    var controlType = automation.GetInt(element, 30003);
                    var scrollable = automation.GetBool(element, 30034) && automation.GetBool(element, 30058);
                    if (scrollable && documentBounds is null && controlType != 50030)
                        return Failure("내부 스크롤 영역의 보이는 경계를 확인할 수 없습니다.");

                    if (controlType == 50030)
                    {
                        if (documentBounds is not null)
                            return Failure("중첩 문서의 스크롤 영역은 아직 지원하지 않습니다.");
                        if (!scrollable || automation.GetString(element, 30011) != "RootWebArea")
                            return Failure("세로 스크롤을 지원하는 웹 문서 루트를 확인하지 못했습니다.");
                        if (automation.GetBool(element, 30022))
                            return Failure("웹 문서 본문이 화면에 표시되지 않습니다.");
                        documentBounds = automation.GetBounds(element);
                        runtimeId = automation.GetRuntimeId(element);
                        automationProcessId = automation.GetInt(element, 30002);
                    }

                    var hwnd = (nint)automation.GetInt(element, 30020);
                    if (hwnd == selection.RootWindowHandle || hwnd == selection.WindowHandle)
                    {
                        var ownerProcessId = automation.GetInt(element, 30002);
                        var expectedProcessId = hwnd == selection.RootWindowHandle
                            ? selection.RootProcessId : selection.WindowProcessId;
                        if (ownerProcessId != expectedProcessId)
                            return Failure("선택한 창과 접근성 창의 프로세스가 일치하지 않습니다.");
                        reachedWindow = true;
                        break;
                    }

                    var parent = automation.GetParent(element);
                    ScrollCaptureUiaClient.Release(element);
                    element = parent;
                }
            }
            finally
            {
                ScrollCaptureUiaClient.Release(element);
            }

            if (!reachedWindow || documentBounds is not { } bounds || runtimeId is not { Length: > 0 })
                return Failure("선택한 창에 속한 웹 본문을 확인하지 못했습니다.");
            if (!Contains(selection.Candidate.Bounds, bounds)
                || !Contains(bounds, new ScreenRect(selection.InputPoint.X, selection.InputPoint.Y, 1, 1)))
                return Failure("웹 본문이 선택 창 밖에서 잘리거나 입력 위치와 일치하지 않습니다.");
            ScrollCaptureLimits.ValidateFrameSize(bounds.Width, bounds.Height);
            if (expected is not null && (expected.CaptureBounds != bounds || !expected.RuntimeId.SequenceEqual(runtimeId)
                || expected.AutomationProcessId != automationProcessId))
                return Failure("선택한 웹 본문의 신원 또는 경계가 변경되었습니다.");
            cancellationToken.ThrowIfCancellationRequested();
            if (!ScrollCaptureNativeTarget.HasSameWindowIdentityAndBounds(selection))
                return Failure("선택한 창의 신원 또는 경계가 변경되었습니다.");
            return new(new ScrollCaptureTarget(selection, bounds, generation, runtimeId, automationProcessId), null);
        }
        catch (Exception exception) when (exception is COMException or TimeoutException or ArgumentException or OverflowException)
        {
            return Failure(exception is TimeoutException
                ? "스크롤 본문 확인 시간이 초과되었습니다."
                : "이 창에서 제한 시간이 적용되는 접근성 본문 정보를 확인하지 못했습니다.");
        }
    }

    // 음수 모니터 좌표를 허용하면서 양의 사각형이 경계 안에 완전히 들어가는지 확인합니다.
    private static bool Contains(ScreenRect outer, ScreenRect inner)
    {
        return inner.Width > 0 && inner.Height > 0 && inner.X >= outer.X && inner.Y >= outer.Y
            && (long)inner.X + inner.Width <= (long)outer.X + outer.Width
            && (long)inner.Y + inner.Height <= (long)outer.Y + outer.Height;
    }

    // 지원 확인 실패를 HWND 전체 영역으로 대체하지 않고 그대로 반환합니다.
    private static ScrollCaptureTargetResolution Failure(string reason) => new(null, reason);
}
