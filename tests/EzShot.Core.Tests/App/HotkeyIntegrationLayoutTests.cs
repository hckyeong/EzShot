namespace EzShot.Core.Tests.App;

public sealed class HotkeyIntegrationLayoutTests
{
    [Fact]
    public void MainWindow_Registers_Global_Hotkeys_And_Dispatches_App_Commands()
    {
        var code = File.ReadAllText(FindAppFilePath("MainWindow.xaml.cs"));

        Assert.Contains("HotkeyRegistrationManager", code);
        Assert.Contains("RefreshGlobalHotkeys", code);
        Assert.Contains("WmHotkey", code);
        Assert.Contains("SetWindowSubclass", code);
        Assert.Contains("ExecuteCommandAsync", code);
        Assert.Contains("ExecuteCaptureCommandAsync", code);
        Assert.Contains("ExecuteRecordingCommandAsync", code);
        Assert.Contains("RemoveWindowSubclass", code);
    }

    [Fact]
    public void CapturePage_Exposes_Public_Command_Methods_For_Hotkeys()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));

        Assert.Contains("public Task ExecuteDirectCaptureAsync()", code);
        Assert.Contains("public Task ExecuteRegionCaptureAsync()", code);
        Assert.Contains("public Task ExecuteFullScreenCaptureAsync()", code);
        Assert.Contains("public Task ExecuteMonitorCaptureAsync()", code);
        Assert.Contains("public async Task OpenHistoryDialogAsync()", code);
    }

    [Fact]
    public void RecordingPage_Exposes_Public_Command_Methods_For_Hotkeys()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("public async Task StartAreaRecordingAsync()", code);
        Assert.Contains("public async Task StartMonitorRecordingAsync()", code);
    }

    [Fact]
    public void SettingsPage_Refreshes_Global_Hotkeys_After_Saving()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml.cs"));

        Assert.Contains("RefreshGlobalHotkeys", code);
    }

    private static string FindAppFilePath(params string[] relativePathParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var parts = new[]
            {
                directory.FullName,
                "src",
                "EzShot.App"
            }.Concat(relativePathParts).ToArray();
            var path = Path.Combine(parts);

            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"{Path.Combine(relativePathParts)} was not found.");
    }
}
