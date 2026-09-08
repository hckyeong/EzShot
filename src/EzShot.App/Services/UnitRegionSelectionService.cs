using EzShot.App.Overlays;
using EzShot.Core.Capture;

namespace EzShot.App.Services;

public static class UnitRegionSelectionService
{
    // 기존 호출자에게 상세 선택 결과의 후보만 투영해 반환합니다.
    public static async Task<UnitRegionCandidate?> SelectAsync()
    {
        var result = await SelectWithTargetAsync();
        return result?.Candidate;
    }

    // 메인 창을 숨긴 뒤 후보와 실제 입력 대상 정보를 함께 선택합니다.
    public static async Task<UnitRegionSelectionResult?> SelectWithTargetAsync()
    {
        await AreaSelectionService.HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);

        var detectionService = new UnitRegionDetectionService();
        var overlay = new UnitRegionSelectionWindow(detectionService);
        return await overlay.SelectWithTargetAsync();
    }

    // 안내판 없이 공통 HWND 선택 경로에 실행별 상세 진단을 연결합니다.
    public static async Task<UnitRegionSelectionResult?> SelectWithTargetAsync(ScrollCaptureDiagnosticSession diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        diagnostics.EnterStage(ScrollCaptureStage.Selecting, "선택 창 준비");
        try
        {
            await AreaSelectionService.HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);
            var overlay = new UnitRegionSelectionWindow(new UnitRegionDetectionService(), resolver: null, diagnostics: diagnostics);
            return await overlay.SelectWithTargetAsync();
        }
        catch (Exception exception)
        {
            diagnostics.Fail("SC-SELECT", exception, "선택 작업을 완료하지 못했습니다.", "진단을 복사한 뒤 선택을 다시 시작하세요.");
            throw;
        }
    }

    // 스크롤 전용 탐지기를 사용해 창 신원과 실제 본문 경계를 함께 선택합니다.
    public static async Task<ScrollCaptureTarget?> SelectScrollTargetAsync(ScrollCaptureTargetResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        await AreaSelectionService.HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);

        var overlay = new UnitRegionSelectionWindow(new UnitRegionDetectionService(), resolver);
        return await overlay.SelectScrollTargetAsync();
    }
}
