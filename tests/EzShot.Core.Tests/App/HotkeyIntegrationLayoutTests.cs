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
    public void HotkeyRegistrationManager_Preserves_Registration_Failures_For_Settings_Feedback()
    {
        var managerCode = File.ReadAllText(FindAppFilePath("Services", "HotkeyRegistrationManager.cs"));
        var failureCode = File.ReadAllText(FindAppFilePath("Services", "HotkeyRegistrationFailure.cs"));
        var settingsCode = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml.cs"));
        var mainWindowCode = File.ReadAllText(FindAppFilePath("MainWindow.xaml.cs"));

        Assert.Contains("private readonly List<HotkeyRegistrationFailure> _failures = new();", managerCode);
        Assert.Contains("public IReadOnlyList<HotkeyRegistrationFailure> RegisterAll", managerCode);
        Assert.Contains("_failures.Clear();", managerCode);
        Assert.Contains("_failures.Add(new HotkeyRegistrationFailure(commandKind, gesture));", managerCode);
        Assert.Contains("AppCommandKind CommandKind", failureCode);
        Assert.Contains("HotkeyGesture Gesture", failureCode);
        Assert.Contains("var registrationFailures = (AppServices.MainWindow as EzShot.App.MainWindow)?.RefreshGlobalHotkeys()", settingsCode);
        Assert.Contains("SetHotkeyRegistrationStatus(registrationFailures);", settingsCode);
        Assert.Contains("public IReadOnlyList<HotkeyRegistrationFailure> RefreshGlobalHotkeys()", mainWindowCode);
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
    public void PrintScreenHotkeyInterceptor_Uses_Low_Level_Hook_To_Suppress_Windows_Screenshot()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "PrintScreenHotkeyInterceptor.cs"));

        Assert.Contains("private const int WhKeyboardLl = 13;", code);
        Assert.Contains("private const int VkSnapshot = 0x2C;", code);
        Assert.Contains("SetWindowsHookEx", code);
        Assert.Contains("CallNextHookEx", code);
        Assert.Contains("UnhookWindowsHookEx", code);
        Assert.Contains("WmKeydown", code);
        Assert.Contains("WmSysKeydown", code);
        Assert.Contains("WmKeyup", code);
        Assert.Contains("WmSysKeyup", code);
        Assert.Contains("return 1;", code);
    }

    [Fact]
    public void PrintScreenHotkeyInterceptor_Tracks_PrintScreen_Press_State_For_KeyRepeat_And_KeyUp()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "PrintScreenHotkeyInterceptor.cs"));
        var callbackMethod = ExtractMethod(code, "private nint HookCallback");

        Assert.Contains("private AppCommandKind? _activePrintScreenCommand;", code);
        Assert.Contains("if (IsKeyUpMessage(wParam))", callbackMethod);
        Assert.Contains("_activePrintScreenCommand = null;", callbackMethod);
        Assert.Contains("return 1;", callbackMethod);
        Assert.Contains("if (_activePrintScreenCommand is not null)", callbackMethod);
        Assert.Contains("_activePrintScreenCommand = commandKind;", callbackMethod);
        AssertAppearsBefore(callbackMethod, "if (IsKeyUpMessage(wParam))", "if (!TryGetMatchingCommand(out var commandKind))");
        AssertAppearsBefore(callbackMethod, "if (_activePrintScreenCommand is not null)", "_activePrintScreenCommand = commandKind;");
        AssertAppearsBefore(callbackMethod, "_activePrintScreenCommand = commandKind;", "_commandDispatcher(commandKind);");
    }

    [Fact]
    public void HotkeyRegistrationManager_Routes_PrintScreen_Through_Interceptor_Instead_Of_RegisterHotKey()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "HotkeyRegistrationManager.cs"));
        var registerMethod = ExtractMethod(code, "private void Register(AppCommandKind commandKind, HotkeyGesture gesture)");
        var unregisterMethod = ExtractMethod(code, "public void UnregisterAll()");

        Assert.Contains("private readonly PrintScreenHotkeyInterceptor _printScreenInterceptor;", code);
        Assert.Contains("public HotkeyRegistrationManager(Action<AppCommandKind> commandDispatcher)", code);
        Assert.Contains("_printScreenInterceptor = new PrintScreenHotkeyInterceptor(commandDispatcher);", code);
        Assert.Contains("gesture.Key == HotkeyGesture.PrintScreenKey", registerMethod);
        Assert.Contains("_printScreenInterceptor.Register(commandKind, gesture)", registerMethod);
        Assert.Contains("_failures.Add(new HotkeyRegistrationFailure(commandKind, gesture));", registerMethod);
        Assert.Contains("_hotkeyService.Register(_windowHandle, id, gesture)", registerMethod);
        Assert.Contains("_printScreenInterceptor.Clear();", unregisterMethod);
        AssertAppearsBefore(
            registerMethod,
            "_printScreenInterceptor.Register(commandKind, gesture)",
            "_hotkeyService.Register(_windowHandle, id, gesture)");
    }

    [Fact]
    public void ShellFlyoutDismissalService_Only_Sends_Escape_For_Known_Shell_Foreground_Processes()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "ShellFlyoutDismissalService.cs"));
        var dismissMethod = ExtractMethod(code, "public static async Task DismissIfForegroundShellFlyoutAsync");
        var foregroundMethod = ExtractMethod(code, "private static bool IsForegroundShellFlyout");
        var escapeMethod = ExtractMethod(code, "private static void SendEscapeKeyPress");

        Assert.Contains("StartMenuExperienceHost", code);
        Assert.Contains("SearchHost", code);
        Assert.Contains("ShellExperienceHost", code);
        Assert.Contains("if (!IsForegroundShellFlyout() && !HasVisibleShellFlyoutWindow())", dismissMethod);
        Assert.Contains("return;", dismissMethod);
        Assert.Contains("SendEscapeKeyPress();", dismissMethod);
        Assert.Contains("await WaitForShellFlyoutToCloseAsync();", dismissMethod);
        Assert.Contains("await WaitForDesktopCompositionToSettleAsync();", dismissMethod);
        AssertAppearsBefore(
            dismissMethod,
            "if (!IsForegroundShellFlyout() && !HasVisibleShellFlyoutWindow())",
            "SendEscapeKeyPress();");
        Assert.Contains("GetForegroundWindow()", foregroundMethod);
        Assert.Contains("GetWindowThreadProcessId", foregroundMethod);
        Assert.Contains("Process.GetProcessById", foregroundMethod);
        Assert.Contains("IsShellFlyoutProcessName(process.ProcessName)", foregroundMethod);
        Assert.Contains("SendInput", escapeMethod);
        Assert.Contains("VkEscape", escapeMethod);
        Assert.Contains("KeyeventfKeyup", escapeMethod);
        Assert.Contains("Marshal.GetLastWin32Error()", escapeMethod);
        Assert.DoesNotContain("Thread.Sleep", code);
    }

    [Fact]
    public void ShellFlyoutDismissalService_Does_Not_Treat_Normal_App_Processes_As_Shell_Flyouts()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "ShellFlyoutDismissalService.cs"));
        var predicateMethod = ExtractMethod(code, "internal static bool IsShellFlyoutProcessName");

        Assert.Contains("HashSet<string>", code);
        Assert.Contains("StringComparer.OrdinalIgnoreCase", code);
        Assert.Contains("ShellFlyoutProcessNames.Contains(processName)", predicateMethod);
        Assert.DoesNotContain("\"explorer\"", code);
        Assert.DoesNotContain("\"notepad\"", code);
        Assert.DoesNotContain("\"chrome\"", code);
    }

    [Fact]
    public void ShellFlyoutDismissalService_Detects_Visible_Top_Level_Shell_Flyouts_When_Not_Foreground()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "ShellFlyoutDismissalService.cs"));
        var hasVisibleMethod = ExtractMethod(code, "private static bool HasVisibleShellFlyoutWindow");
        var callbackMethod = ExtractMethod(code, "private static bool ShellFlyoutWindowCallback");

        Assert.Contains("EnumWindows(ShellFlyoutWindowCallback", hasVisibleMethod);
        Assert.Contains("IsWindowVisible(hwnd)", callbackMethod);
        Assert.Contains("IsShellFlyoutProcessName(process.ProcessName)", callbackMethod);
        Assert.Contains("DismissIfForegroundShellFlyoutAsync", code);
        Assert.Contains("HasVisibleShellFlyoutWindow()", code);
    }

    [Fact]
    public void ShellFlyoutDismissalService_Waits_Until_Shell_Flyout_Is_No_Longer_Visible()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "ShellFlyoutDismissalService.cs"));
        var dismissMethod = ExtractMethod(code, "public static async Task DismissIfForegroundShellFlyoutAsync");
        var waitMethod = ExtractMethod(code, "private static async Task WaitForShellFlyoutToCloseAsync");

        Assert.Contains("await WaitForShellFlyoutToCloseAsync();", dismissMethod);
        Assert.Contains("ShellFlyoutCloseMaxWaitMilliseconds", code);
        Assert.Contains("ShellFlyoutClosePollIntervalMilliseconds", code);
        Assert.Contains("HasVisibleShellFlyoutWindow()", waitMethod);
        Assert.Contains("await Task.Delay(ShellFlyoutClosePollIntervalMilliseconds);", waitMethod);
    }

    [Fact]
    public void ShellFlyoutDismissalService_Uses_Full_Win32_Input_Union_For_SendInput_Size()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "ShellFlyoutDismissalService.cs"));
        var inputUnion = ExtractStruct(code, "private struct InputUnion");
        var mouseInput = ExtractStruct(code, "private struct MouseInput");
        var hardwareInput = ExtractStruct(code, "private struct HardwareInput");

        Assert.Contains("Marshal.SizeOf<Input>()", code);
        Assert.Contains("[StructLayout(LayoutKind.Explicit)]", code);
        Assert.Contains("[FieldOffset(0)]", inputUnion);
        Assert.Contains("public MouseInput MouseInput;", inputUnion);
        Assert.Contains("public KeyboardInput KeyboardInput;", inputUnion);
        Assert.Contains("public HardwareInput HardwareInput;", inputUnion);
        Assert.Contains("public int X;", mouseInput);
        Assert.Contains("public uint MouseData;", mouseInput);
        Assert.Contains("public nint ExtraInfo;", mouseInput);
        Assert.Contains("public uint Message;", hardwareInput);
        Assert.Contains("public ushort ParamL;", hardwareInput);
        Assert.Contains("public ushort ParamH;", hardwareInput);
    }

    [Fact]
    public void MainWindow_Routes_PrintScreen_Hook_Commands_Through_Existing_Hotkey_Command_Path()
    {
        var code = File.ReadAllText(FindAppFilePath("MainWindow.xaml.cs"));
        var queueMethod = ExtractMethod(code, "private void QueueHotkeyCommand");
        var subclassMethod = ExtractMethod(code, "private nint WindowSubclassProc");

        Assert.Contains("_hotkeyRegistrationManager = new HotkeyRegistrationManager(QueueHotkeyCommand);", code);
        Assert.Contains("DispatcherQueue.TryEnqueue(async () => await ExecuteHotkeyCommandAsync(commandKind))", queueMethod);
        Assert.Contains("QueueHotkeyCommand(commandKind);", subclassMethod);
        Assert.Contains("ExecuteHotkeyCommandAsync(commandKind)", queueMethod);
    }

    [Fact]
    public void ShowMainWindowHotkey_Registers_And_Restores_Main_Window()
    {
        var commandCode = File.ReadAllText(FindAppFilePath("Services", "AppCommandKind.cs"));
        var settingsCode = File.ReadAllText(FindAppFilePath("..", "EzShot.Core", "Settings", "AppSettings.cs"));
        var managerCode = File.ReadAllText(FindAppFilePath("Services", "HotkeyRegistrationManager.cs"));
        var mainWindowCode = File.ReadAllText(FindAppFilePath("MainWindow.xaml.cs"));
        var executeMethod = ExtractMethod(mainWindowCode, "private async Task ExecuteCommandAsync");

        Assert.Contains("ShowMainWindow", commandCode);
        Assert.Contains("public HotkeyGesture ShowMainWindowHotkey", settingsCode);
        Assert.Contains("Register(AppCommandKind.ShowMainWindow, settings.ShowMainWindowHotkey);", managerCode);
        Assert.Contains("case AppCommandKind.ShowMainWindow:", executeMethod);
        Assert.Contains("ShowFromExternalActivation();", executeMethod);
    }

    // 캡처 중 재진입을 막고 결과창 표시 뒤에는 기존 단축키 재실행을 허용하는지 확인합니다.
    [Fact]
    public void CapturePage_Allows_Capture_Hotkeys_After_Auto_Opening_History_Dialog()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));
        var runCaptureMethod = ExtractMethod(code, "private async Task RunCaptureAsync");

        Assert.Contains("private bool _isCaptureBusy;", code);
        Assert.Contains("if (_isCaptureBusy || (_activeScrollDiagnostics is not null", runCaptureMethod);
        Assert.Contains("!ReferenceEquals(_activeScrollDiagnostics, scrollDiagnostics)", runCaptureMethod);
        Assert.Contains("_isCaptureBusy = true;", runCaptureMethod);
        Assert.Contains("_ = OpenHistoryDialogAsync();", runCaptureMethod);
        Assert.DoesNotContain("await OpenHistoryDialogAsync();", runCaptureMethod);
        Assert.DoesNotContain("_isHistoryDialogOpen", code);

        var clearBusyIndex = runCaptureMethod.LastIndexOf("_isCaptureBusy = false;", StringComparison.Ordinal);
        var openHistoryIndex = runCaptureMethod.IndexOf("_ = OpenHistoryDialogAsync();", StringComparison.Ordinal);

        Assert.True(clearBusyIndex >= 0);
        Assert.True(openHistoryIndex > clearBusyIndex);
    }

    private static void AssertAppearsBefore(string code, string earlier, string later)
    {
        var earlierIndex = code.IndexOf(earlier, StringComparison.Ordinal);
        var laterIndex = code.IndexOf(later, StringComparison.Ordinal);

        Assert.True(earlierIndex >= 0, $"{earlier} was not found.");
        Assert.True(laterIndex >= 0, $"{later} was not found.");
        Assert.True(earlierIndex < laterIndex, $"{earlier} should appear before {later}.");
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

    private static string ExtractStruct(string code, string structSignature)
    {
        var structStart = code.IndexOf(structSignature, StringComparison.Ordinal);
        Assert.True(structStart >= 0);

        var braceStart = code.IndexOf('{', structStart);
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
                    return code[structStart..(i + 1)];
                }
            }
        }

        throw new InvalidOperationException($"{structSignature} struct body was not found.");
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
