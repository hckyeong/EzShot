namespace EzShot.App.Views;

public static class CaptureHistoryDialog
{
    public static Task OpenOrActivateAsync()
    {
        return ImageEditorWindow.OpenOrActivateLatestAsync();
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
