using EzShot.App.Overlays;
using EzShot.App.Views;
using EzShot.Core.Capture;

namespace EzShot.App.Services;

public static class UnitRegionSelectionService
{
    public static async Task<UnitRegionCandidate?> SelectAsync()
    {
        var shouldRestoreHistory = CaptureHistoryDialog.HideForCaptureOrRecording();

        try
        {
            await AreaSelectionService.HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);

            var detectionService = new UnitRegionDetectionService();
            var overlay = new UnitRegionSelectionWindow(detectionService);
            return await overlay.SelectAsync();
        }
        finally
        {
            if (shouldRestoreHistory)
            {
                CaptureHistoryDialog.RestoreAfterCaptureOrRecording();
            }
        }
    }
}
