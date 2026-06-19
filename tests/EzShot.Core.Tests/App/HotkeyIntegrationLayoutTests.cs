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
        Assert.Contains("AppCommandKind.UnitRegionCapture", code);
        Assert.Contains("ExecuteUnitRegionCaptureAsync", code);
        Assert.Contains("AppCommandKind.UnitRegionRecording", code);
        Assert.Contains("StartUnitRegionRecordingAsync", code);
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
        Assert.Contains("public Task ExecuteUnitRegionCaptureAsync()", code);
        Assert.Contains("public async Task OpenHistoryDialogAsync()", code);
    }

    [Fact]
    public void RecordingPage_Exposes_Public_Command_Methods_For_Hotkeys()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("public async Task StartAreaRecordingAsync()", code);
        Assert.Contains("public async Task StartMonitorRecordingAsync()", code);
        Assert.Contains("public async Task StartUnitRegionRecordingAsync()", code);
    }

    [Fact]
    public void SettingsPage_Refreshes_Global_Hotkeys_After_Saving()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml.cs"));

        Assert.Contains("RefreshGlobalHotkeys", code);
    }

    [Fact]
    public void MainWindow_Contains_Hotkey_Dispatcher_Exceptions_Without_Global_Command_Lock()
    {
        var code = File.ReadAllText(FindAppFilePath("MainWindow.xaml.cs"));
        var method = ExtractMethod(code, "private async Task ExecuteHotkeyCommandAsync");

        Assert.Contains("ExecuteHotkeyCommandAsync(commandKind)", code);
        Assert.Contains("await ExecuteCommandAsync(commandKind);", method);
        Assert.Contains("catch (Exception)", method);
        Assert.DoesNotContain("_isHotkeyCommandRunning", code);
    }

    [Fact]
    public void CapturePage_Allows_Capture_Hotkeys_After_Auto_Opening_History_Dialog()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));
        var runCaptureMethod = ExtractMethod(code, "private async Task RunCaptureAsync");

        Assert.Contains("private bool _isCaptureBusy;", code);
        Assert.Contains("if (_isCaptureBusy)", runCaptureMethod);
        Assert.Contains("_isCaptureBusy = true;", runCaptureMethod);
        Assert.Contains("_ = OpenHistoryDialogAsync();", runCaptureMethod);
        Assert.DoesNotContain("await OpenHistoryDialogAsync();", runCaptureMethod);
        Assert.DoesNotContain("_isHistoryDialogOpen", code);

        var clearBusyIndex = runCaptureMethod.LastIndexOf("_isCaptureBusy = false;", StringComparison.Ordinal);
        var openHistoryIndex = runCaptureMethod.IndexOf("_ = OpenHistoryDialogAsync();", StringComparison.Ordinal);

        Assert.True(clearBusyIndex >= 0);
        Assert.True(openHistoryIndex > clearBusyIndex);
    }

    private static string ExtractMethod(string code, string methodSignature)
    {
        var methodStart = code.IndexOf(methodSignature, StringComparison.Ordinal);
        Assert.True(methodStart >= 0);

        var braceStart = code.IndexOf('{', methodStart);
        Assert.True(braceStart >= 0);

        var depth = 0;
        for (var i = braceStart; i < code.Length; i++)
        {
            if (code[i] == '{')
            {
                depth++;
            }
            else if (code[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return code[methodStart..(i + 1)];
                }
            }
        }

        throw new InvalidOperationException($"{methodSignature} method body was not found.");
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
