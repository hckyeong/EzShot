using EzShot.App.Overlays;
using EzShot.Core.Capture;
using WinRT.Interop;

namespace EzShot.App.Services;

public static class UnitRegionSelectionService
{
    // 기존 호출자에게 상세 선택 결과의 후보만 투영해 반환합니다.
    public static async Task<UnitRegionCandidate?> SelectAsync()
    {
        var result = await SelectWithTargetAsync();
        return result?.Candidate;
    }

    // 후보와 입력 대상을 선택하고 선택 창의 합성 잔상이 사라진 뒤 반환합니다.
    public static async Task<UnitRegionSelectionResult?> SelectWithTargetAsync()
    {
        await AreaSelectionService.HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);

        var detectionService = new UnitRegionDetectionService();
        var overlay = new UnitRegionSelectionWindow(detectionService);
        var hwnd = WindowNative.GetWindowHandle(overlay);
        var result = await overlay.SelectWithTargetAsync();
        if (result is not null)
        {
            await AreaSelectionService.WaitForSelectionOverlayToDisappearAsync(hwnd);
        }

        return result;
    }

    // 선택과 종료 후 합성 대기에 실행별 상세 진단을 연결합니다.
    public static async Task<UnitRegionSelectionResult?> SelectWithTargetAsync(ScrollCaptureDiagnosticSession diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        diagnostics.EnterStage(ScrollCaptureStage.Selecting, "선택 창 준비");
        try
        {
            await AreaSelectionService.HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);
            var overlay = new UnitRegionSelectionWindow(new UnitRegionDetectionService(), resolver: null, diagnostics: diagnostics);
            var hwnd = WindowNative.GetWindowHandle(overlay);
            var result = await overlay.SelectWithTargetAsync();
            if (result is not null)
            {
                await AreaSelectionService.WaitForSelectionOverlayToDisappearAsync(hwnd);
            }

            return result;
        }
        catch (Exception exception)
        {
            diagnostics.Fail("SC-SELECT", exception, "선택 작업을 완료하지 못했습니다.", "진단을 복사한 뒤 선택을 다시 시작하세요.");
            throw;
        }
    }

    // 스크롤 대상을 선택하고 선택 창의 합성 잔상이 사라진 뒤 반환합니다.
    public static async Task<ScrollCaptureTarget?> SelectScrollTargetAsync(ScrollCaptureTargetResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        await AreaSelectionService.HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);

        var overlay = new UnitRegionSelectionWindow(new UnitRegionDetectionService(), resolver);
        var hwnd = WindowNative.GetWindowHandle(overlay);
        var result = await overlay.SelectScrollTargetAsync();
        if (result is not null)
        {
            await AreaSelectionService.WaitForSelectionOverlayToDisappearAsync(hwnd);
        }

        return result;
    }
}
