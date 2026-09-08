using EzShot.Core.Capture;

namespace EzShot.App.Services;

public sealed class BrowserScrollCaptureService
{
    private readonly ScreenshotCaptureService _screenshotCapture;

    public BrowserScrollCaptureService(ScreenshotCaptureService screenshotCapture)
    {
        _screenshotCapture = screenshotCapture ?? throw new ArgumentNullException(nameof(screenshotCapture));
    }

    // 기존 사각형 선택 호출을 유지하며 공통 스크롤 캡처 세션을 실행합니다.
    public async Task<BrowserScrollCaptureResult> CaptureAsync(
        ScreenRect captureRect,
        CancellationToken cancellationToken = default)
    {
        var context = new ScrollSessionContext(null, null, new ScrollCaptureSessionOptions());
        return await CapturePreparedAsync(() => BrowserScrollInputService.Create(captureRect), captureRect,
            context, cancellationToken);
    }

    // 기존 단위영역 호출을 선택 결과와 진단 옵션을 받는 공통 경로에 연결합니다.
    public Task<BrowserScrollCaptureResult> CaptureAsync(
        UnitRegionSelectionResult selection,
        CancellationToken cancellationToken = default)
    {
        return CaptureAsync(selection, new ScrollCaptureSessionOptions(), cancellationToken);
    }

    // 확정된 단위영역 경계와 입력점을 유지하며 안내창과 진단을 연결합니다.
    public async Task<BrowserScrollCaptureResult> CaptureAsync(
        UnitRegionSelectionResult selection,
        ScrollCaptureSessionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(selection.Candidate);
        ArgumentNullException.ThrowIfNull(options);
        var captureRect = selection.Candidate.Bounds;
        var context = new ScrollSessionContext(null, null, options);
        options.Diagnostics?.SetTarget(captureRect, selection.WindowHandle, selection.RootWindowHandle,
            selection.WindowProcessId, selection.RootProcessId, selection.InputPoint.X, selection.InputPoint.Y);
        return await CapturePreparedAsync(() => BrowserScrollInputService.Create(selection), captureRect,
            context, cancellationToken);
    }

    // 기존 본문 해석기 호출의 재검증 계약을 유지합니다.
    public async Task<BrowserScrollCaptureResult> CaptureAsync(
        ScrollCaptureTarget target,
        ScrollCaptureTargetResolver resolver,
        ScrollCaptureSessionOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(options);
        var context = new ScrollSessionContext(target, resolver, options);
        return await CapturePreparedAsync(() => BrowserScrollInputService.Create(target.WindowSelection),
            target.CaptureBounds, context, cancellationToken);
    }

    // 준비부터 커서 복원까지 최초 실패를 보존하면서 공통 입력 세션을 실행합니다.
    private async Task<BrowserScrollCaptureResult> CapturePreparedAsync(
        Func<BrowserScrollInputService> createInput, ScreenRect captureRect,
        ScrollSessionContext context, CancellationToken cancellationToken)
    {
        BrowserScrollInputService? input = null;
        BrowserScrollCaptureResult? result = null;
        Exception? primaryFailure = null;
        try
        {
            context.Enter(ScrollCaptureStage.Preparing, "선택 경계 검증");
            ValidateCaptureRect(captureRect);
            cancellationToken.ThrowIfCancellationRequested();
            context.Options.Report(ScrollCaptureStage.Preparing);
            Exception? preparationFailure = null;
            try
            {
                context.Options.BeforeFrameCapture?.Invoke();
                context.Enter(ScrollCaptureStage.Preparing, "입력 세션 생성");
                input = createInput();
            }
            catch (Exception exception)
            {
                preparationFailure = exception;
                context.Fail(exception);
                throw;
            }
            finally
            {
                context.RestoreGuide(preparationFailure);
            }
            context.Options.Diagnostics?.MarkStageSucceeded(ScrollCaptureStage.Preparing);
            result = await CaptureWithInputAsync(input, captureRect, cancellationToken, context);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
            context.Fail(exception, final: true);
            throw;
        }
        finally
        {
            try
            {
                input?.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                context.Options.Diagnostics?.AddCleanupFailure(cleanupFailure);
                if (primaryFailure is null && result is null)
                {
                    context.Fail(cleanupFailure);
                    throw;
                }
            }
        }
        // 커서 복원 중 도착한 취소도 성공 결과를 반환하기 전에 반영합니다.
        if (cancellationToken.IsCancellationRequested)
        {
            var cancellation = new OperationCanceledException("스크롤 캡처가 취소되었습니다.", cancellationToken);
            context.Fail(cancellation);
            throw cancellation;
        }
        return result!;
    }

    // 입력 전 캡처 영역의 크기와 기존 메모리 상한을 검증합니다.
    private static void ValidateCaptureRect(ScreenRect captureRect)
    {
        if (captureRect.Width <= 0 || captureRect.Height <= 0)
        {
            throw new ScrollCaptureOperationException("SC-SELECT", "스크롤 캡처 영역의 너비와 높이는 0보다 커야 합니다.");
        }

        ValidateLimits(() =>
        {
            ScrollCaptureLimits.ValidateFrameSize(captureRect.Width, captureRect.Height);
            ScrollCaptureLimits.ValidateOutputSize(captureRect.Width, captureRect.Height, frameCount: 1);
        });
    }

    // 두 선택 경로에서 동일한 취소 감시와 프레임 수집·합성을 사용합니다.
    private async Task<BrowserScrollCaptureResult> CaptureWithInputAsync(
        BrowserScrollInputService input,
        ScreenRect captureRect,
        CancellationToken cancellationToken,
        ScrollSessionContext? context = null)
    {
        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var escapeMonitor = MonitorEscapeAsync(input, sessionCancellation);

        Exception? primaryFailure = null;
        BrowserScrollCaptureResult? result = null;
        try
        {
            if (context is not null)
            {
                await context.ValidateTargetAsync(sessionCancellation.Token);
            }
            result = await CaptureSessionAsync(input, captureRect, sessionCancellation.Token, context);
            ThrowIfCanceled(input, sessionCancellation.Token);
            return result;
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
            context?.Fail(exception);
            throw;
        }
        finally
        {
            try
            {
                sessionCancellation.Cancel();
                await escapeMonitor;
            }
            catch (Exception cleanupFailure)
            {
                context?.Options.Diagnostics?.AddCleanupFailure(cleanupFailure);
                if (primaryFailure is null && result is null)
                {
                    throw;
                }
            }
        }
    }

    // ShareX 누적 수집 정책에 기존 입력·안내창·최종 PNG 경로를 연결합니다.
    private Task<BrowserScrollCaptureResult> CaptureSessionAsync(
        BrowserScrollInputService input, ScreenRect captureRect, CancellationToken cancellationToken,
        ScrollSessionContext? context)
    {
        var operations = new SessionOperations(this, input, captureRect, context);
        var runner = new ScrollCaptureSessionRunner(operations, context?.Options ?? new ScrollCaptureSessionOptions());
        return runner.RunAsync(cancellationToken);
    }

    // 안내창을 숨긴 동안에만 원시 화면을 촬영하고 전후 대상 활성 상태를 확인합니다.
    private async Task<ScrollCaptureFrame> CaptureTargetFrameAsync(
        BrowserScrollInputService input, ScreenRect captureRect, CancellationToken cancellationToken,
        ScrollSessionContext? context)
    {
        ThrowIfCanceled(input, cancellationToken);
        Exception? primaryFailure = null;
        try
        {
            context?.Enter(ScrollCaptureStage.Capturing, "화면 촬영 전");
            context?.Options.BeforeFrameCapture?.Invoke();
            input.EnsureTargetIsForeground("화면 촬영 전");
            ScrollCaptureFrame frame;
            try
            {
                frame = await Task.Run(() => _screenshotCapture.CaptureScrollRegionFrame(
                    captureRect, cancellationToken, context?.Options.Diagnostics), cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException and not ScrollCaptureOperationException)
            {
                throw new ScrollCaptureOperationException("SC-CAPTURE", "선택 영역 화면 촬영에 실패했습니다.", exception);
            }
            context?.Enter(ScrollCaptureStage.Capturing, "화면 촬영 후");
            input.EnsureTargetIsForeground("화면 촬영 후");
            ThrowIfCanceled(input, cancellationToken);
            return frame;
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
            context?.Fail(exception);
            throw;
        }
        finally { context?.RestoreGuide(primaryFailure); }
    }

    // 운영체제에 의존하는 작업만 기존 서비스에서 수행합니다.
    private sealed class SessionOperations(BrowserScrollCaptureService owner, BrowserScrollInputService input,
        ScreenRect bounds, ScrollSessionContext? context) : IScrollCaptureSessionOperations
    {
        // 안내창을 숨기고 대상 검증 뒤 수집기가 정한 휠을 전송합니다.
        public async Task ScrollAsync(int detents, Action sent, CancellationToken token)
        {
            Exception? primaryFailure = null;
            try
            {
                context?.Options.BeforeFrameCapture?.Invoke();
                if (context is not null) await context.ValidateTargetAsync(token);
                ThrowIfCanceled(input, token);
                input.EnsureTargetIsForeground("스크롤 입력 전");
                input.ScrollDown(detents);
                sent();
            }
            catch (Exception exception)
            {
                primaryFailure = exception;
                context?.Fail(exception);
                throw;
            }
            finally { context?.RestoreGuide(primaryFailure); }
        }

        // 대상 안전 검사를 포함한 원시 촬영을 수집기에 제공합니다.
        public Task<ScrollCaptureFrame> CaptureAsync(CancellationToken token) =>
            owner.CaptureTargetFrameAsync(input, bounds, token, context);

        // 누적 출력을 한 번 인코딩하며 자원 제한과 취소 예외를 그대로 보존합니다.
        public async Task<byte[]> EncodeResultAsync(ScrollCaptureFrame frame, CancellationToken token)
        {
            try { return await Task.Run(() => owner._screenshotCapture.EncodeScrollCaptureOutput(frame, token), token); }
            catch (Exception exception) when (exception is not OperationCanceledException and not ScrollCaptureOperationException)
            { throw new ScrollCaptureOperationException("SC-STITCH", "스크롤 캡처 누적 PNG 인코딩에 실패했습니다.", exception); }
        }
    }

    // 취소 토큰과 Esc 상태를 입력 전후에 확인합니다.
    private static void ThrowIfCanceled(
        BrowserScrollInputService input,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (input.IsEscapePressed())
        {
            throw new OperationCanceledException("스크롤 캡처가 취소되었습니다.", cancellationToken);
        }
    }

    // 전체 수집·합성 동안 Esc를 취소 토큰으로 전달합니다.
    private static async Task MonitorEscapeAsync(
        BrowserScrollInputService input,
        CancellationTokenSource cancellation)
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                if (input.IsEscapePressed())
                {
                    cancellation.Cancel();
                    return;
                }

                await Task.Delay(25, cancellation.Token);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
    }


    // 공통 자원 상한 검증의 실패를 메시지 해석 없이 분류합니다.
    private static void ValidateLimits(Action validate)
    {
        try
        {
            validate();
        }
        catch (Exception exception) when (exception is InvalidOperationException or OverflowException)
        {
            throw new ScrollCaptureOperationException("SC-LIMIT", exception.Message, exception);
        }
    }

    // 선택 경로별 검증과 동기 진단을 한 세션 안에 보관합니다.
    private sealed record ScrollSessionContext(
        ScrollCaptureTarget? Target,
        ScrollCaptureTargetResolver? Resolver,
        ScrollCaptureSessionOptions Options)
    {
        private readonly HashSet<Exception> observedFailures = [];

        // 실제 실행 위치를 진행 알림과 독립적으로 즉시 기록합니다.
        public void Enter(ScrollCaptureStage stage, string location)
        {
            Options.Diagnostics?.EnterStage(stage, location);
        }

        // 수집 중단은 후속 PNG 생성을 허용하고 외부로 전달되는 실패만 종료합니다.
        public void Fail(Exception exception, bool final = false)
        {
            var firstObservation = observedFailures.Add(exception);
            if (!firstObservation && !final) return;
            if (exception is OperationCanceledException)
            {
                Options.Diagnostics?.RecordMeasurement("종료 사유", "사용자 취소");
                Options.Diagnostics?.Cancel();
                return;
            }
            var code = exception switch
            {
                ScrollCaptureForegroundException => "SC-FOCUS",
                ScrollCaptureOperationException operation => operation.Code,
                _ => "SC-UNKNOWN"
            };
            Options.Diagnostics?.RecordMeasurement("종료 사유", code);
            var observation = code switch
            {
                "SC-SELECT" => "선택 영역 또는 입력 위치가 유효하지 않습니다.",
                "SC-TARGET" => "선택한 창의 신원·경계·입력 위치 검증을 통과하지 못했습니다.",
                "SC-INPUT" => "스크롤 입력 준비 또는 휠 전송을 완료하지 못했습니다.",
                "SC-CAPTURE" => "선택 영역 화면을 촬영하거나 픽셀로 변환하지 못했습니다.",
                "SC-STABILITY" => "추가 휠 없는 재촬영에서 화면 변화가 계속 관측되었습니다.",
                "SC-PROCESSING-TIMEOUT" => "처리 시간 제한으로 판정을 완료하지 못했습니다. 화면 불안정 여부는 미확정입니다.",
                "SC-OVERLAP" => "프레임의 겹치는 위치를 확정하지 못했습니다.",
                "SC-LIMIT" => "스크롤 캡처의 자원 안전 상한을 초과했습니다.",
                "SC-STITCH" => "검증된 프레임을 최종 PNG로 합성하지 못했습니다.",
                "SC-NOMOVE" => "선택 영역에서 실제 스크롤 이동을 확인하지 못했습니다.",
                _ => null
            };
            if (final)
                Options.Diagnostics?.Fail(code, exception, observation);
            else if (Options.Diagnostics?.GetSnapshot().Stage == ScrollCaptureStage.Capturing)
                Options.Diagnostics.RecordCollectionStop(code, exception);
            if (firstObservation && exception.Data[ScrollCaptureOperationException.CleanupFailureKey] is Exception cleanup)
            {
                Options.Diagnostics?.AddCleanupFailure(cleanup);
            }
        }

        // 안내창 복원 오류가 첫 실패나 취소를 덮어쓰지 않게 보존합니다.
        public void RestoreGuide(Exception? primaryFailure)
        {
            try
            {
                Options.AfterFrameCapture?.Invoke();
            }
            catch (Exception cleanupFailure)
            {
                Options.Diagnostics?.AddCleanupFailure(cleanupFailure);
                if (primaryFailure is null)
                {
                    Fail(cleanupFailure);
                    throw;
                }
            }
        }

        // 호환 경로에서만 기존 본문 신원과 경계 재검증을 실행합니다.
        public async Task ValidateTargetAsync(CancellationToken cancellationToken)
        {
            if (Target is null || Resolver is null)
            {
                return;
            }
            Exception? primaryFailure = null;
            try
            {
                Options.BeforeFrameCapture?.Invoke();
                var resolution = await Resolver.RevalidateAsync(Target, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!resolution.IsSupported)
                {
                    throw new ScrollCaptureOperationException("SC-TARGET", resolution.FailureReason ?? "선택한 스크롤 대상의 재검증에 실패했습니다.");
                }
            }
            catch (Exception exception)
            {
                primaryFailure = exception;
                Fail(exception);
                throw;
            }
            finally
            {
                RestoreGuide(primaryFailure);
            }
        }
    }
}
