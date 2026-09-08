namespace EzShot.App.Views;

public static class CaptureHistoryDialog
{
    public static Task OpenOrActivateAsync()
    {
        return ImageEditorWindow.OpenOrActivateLatestAsync();
    }

    // 지정한 스크롤 결과 PNG의 로딩 완료와 사용자 전환 취소를 호출자에게 전달합니다.
    public static Task<bool> OpenAndConfirmImageAsync(EzShot.Core.History.ScreenshotHistoryItem item)
    {
        return ImageEditorWindow.OpenAndConfirmImageAsync(item);
    }

    public static nint CurrentWindowHandle => ImageEditorWindow.CurrentWindowHandle;

    public static IDisposable SuspendTopmostForModalDialog()
    {
        return ImageEditorWindow.SuspendCurrentTopmostForModalDialog();
    }

    public static bool HideForCaptureOrRecording()
    {
        return ImageEditorWindow.HideForCaptureOrRecording();
    }

    public static void RestoreAfterCaptureOrRecording()
    {
        ImageEditorWindow.RestoreAfterCaptureOrRecording();
    }
}
