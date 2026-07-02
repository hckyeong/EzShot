using System.Diagnostics;

namespace EzShot.App.Services;

public sealed class WindowsPrintScreenShortcutService
{
    private const string PrintScreenSettingsUri = "ms-settings:devices-keyboard";

    public void OpenSettings()
    {
        Process.Start(new ProcessStartInfo(PrintScreenSettingsUri)
        {
            UseShellExecute = true
        });
    }
}
