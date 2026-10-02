using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class CaptureOverlayWindowVisualTests
{
    [Fact]
    public void CaptureOverlayWindow_Does_Not_Draw_Dim_Background()
    {
        var xaml = XDocument.Load(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        var overlayPage = xaml
            .Descendants(presentation + "Page")
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "OverlayPage");

        Assert.Equal("Transparent", (string?)overlayPage.Attribute("Background"));
    }

    [Fact]
    public void CaptureOverlayWindow_Draws_White_Mask_Outside_Selected_Region()
    {
        var xaml = XDocument.Load(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        var expectedMasks = new[]
        {
            "TopMaskRectangle",
            "LeftMaskRectangle",
            "RightMaskRectangle",
            "BottomMaskRectangle"
        };

        foreach (var maskName in expectedMasks)
        {
            var mask = xaml
                .Descendants(presentation + "Rectangle")
                .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == maskName);

            Assert.Equal("#38FFFFFF", (string?)mask.Attribute("Fill"));
        }
    }

    [Fact]
    public void CaptureOverlayWindow_Renders_Desktop_Snapshot_Behind_Overlay()
    {
        var xaml = XDocument.Load(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        var grid = xaml
            .Descendants(presentation + "Grid")
            .Single();
        var firstChild = grid
            .Elements()
            .First();

        Assert.Equal(presentation + "Image", firstChild.Name);
        Assert.Equal("DesktopSnapshotImage", (string?)firstChild.Attribute(xamlNamespace + "Name"));
        Assert.Equal("Fill", (string?)firstChild.Attribute("Stretch"));
        Assert.Equal("False", (string?)firstChild.Attribute("IsHitTestVisible"));
    }

    [Fact]
    public void CaptureOverlayWindow_Loads_Desktop_Snapshot_After_Service_Hides_Main_Window()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));
        var serviceCode = File.ReadAllText(FindAppFilePath("Services", "AreaSelectionService.cs"));

        Assert.Contains("public CaptureOverlayWindow(ScreenRect snapshotBounds, byte[] desktopSnapshotPng, ScreenRect? initialRect = null)", code);
        Assert.Contains("_snapshotBounds = snapshotBounds;", code);
        Assert.Contains("_desktopSnapshotPng = desktopSnapshotPng.ToArray();", code);
        Assert.DoesNotContain("AppServices.ScreenshotCapture", code);
        Assert.Contains("var snapshotBounds = AppServices.ScreenshotCapture.GetVirtualScreenBounds();", serviceCode);
        Assert.Contains("var desktopSnapshotPng = AppServices.ScreenshotCapture.CaptureRegionPng(snapshotBounds);", serviceCode);
        Assert.Contains("new CaptureOverlayWindow(snapshotBounds, desktopSnapshotPng, initialRect);", serviceCode);
        Assert.Contains("LoadDesktopSnapshotAsync", code);
        Assert.Contains("DesktopSnapshotImage.Source", code);
        Assert.Contains("BitmapImage", code);
        Assert.Contains("InMemoryRandomAccessStream", code);
        Assert.Contains("DataWriter", code);
    }

    [Fact]
    public void CaptureOverlayWindow_Returns_Selection_With_Original_Desktop_Snapshot()
    {
        var overlayCode = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));
        var selectionServiceCode = File.ReadAllText(FindAppFilePath("Services", "AreaSelectionService.cs"));
        var resultCode = File.ReadAllText(FindAppFilePath("Services", "CaptureSelectionResult.cs"));

        Assert.Contains("TaskCompletionSource<CaptureSelectionResult?>", overlayCode);
        Assert.Contains("public Task<CaptureSelectionResult?> SelectAsync()", overlayCode);
        Assert.Contains("new CaptureSelectionResult(", overlayCode);
        Assert.Contains("_snapshotBounds", overlayCode);
        Assert.Contains("_desktopSnapshotPng", overlayCode);
        Assert.Contains("public static async Task<CaptureSelectionResult?> SelectAsync", selectionServiceCode);
        Assert.Contains("ScreenRect SelectedRect", resultCode);
        Assert.Contains("ScreenRect SnapshotBounds", resultCode);
        Assert.Contains("byte[] SnapshotPng", resultCode);
    }

    [Fact]
    public void CaptureOverlayWindow_Completes_Selection_Only_After_The_Window_Closes()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));
        var completeMethod = ExtractMethod(code, "private void CompleteSelection");
        var failMethod = ExtractMethod(code, "private void FailSelection");
        var closedMethod = ExtractMethod(code, "private void CaptureOverlayWindow_Closed");

        Assert.Contains("_pendingSelectionResult =", completeMethod);
        Assert.Contains("_pendingSelectionException = exception;", failMethod);
        Assert.DoesNotContain("_completion.TrySet", completeMethod);
        Assert.DoesNotContain("_completion.TrySet", failMethod);
        Assert.Contains("_completion.TrySetException(_pendingSelectionException)", closedMethod);
        Assert.Contains("_completion.TrySetResult(_pendingSelectionResult)", closedMethod);
    }

    [Fact]
    public void CaptureOverlayWindow_Keeps_Selected_Region_Uncovered()
    {
        var xaml = XDocument.Load(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        var selection = xaml
            .Descendants(presentation + "Rectangle")
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "SelectionRectangle");

        Assert.Equal("Transparent", (string?)selection.Attribute("Fill"));
    }

    [Fact]
    public void CaptureOverlayWindow_Shows_Crosshair_Guides()
    {
        var xaml = XDocument.Load(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        var vertical = xaml
            .Descendants(presentation + "Line")
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "VerticalCrosshairLine");
        var horizontal = xaml
            .Descendants(presentation + "Line")
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "HorizontalCrosshairLine");

        Assert.Equal("#75E7F8", (string?)vertical.Attribute("Stroke"));
        Assert.Equal("#75E7F8", (string?)horizontal.Attribute("Stroke"));
    }

    [Fact]
    public void CaptureOverlayWindow_Avoids_Layered_Transparency_For_Snapshot_Surface()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));

        Assert.Contains("WsExToolWindow", code);
        Assert.DoesNotContain("WsExLayered", code);
        Assert.DoesNotContain("WsExTransparent", code);
        Assert.DoesNotContain("SetLayeredWindowAttributes", code);
        Assert.DoesNotContain("LwaAlpha", code);
        Assert.DoesNotContain("LayeredWindowOpaqueAlpha", code);
        Assert.DoesNotContain("ApplyLayeredTransparency", code);
    }

    [Fact]
    public void CaptureOverlayWindow_Removes_NonClient_Frame_To_Avoid_Snapshot_Offset()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));

        Assert.Contains("GwlStyle = -16", code);
        Assert.Contains("WsCaption", code);
        Assert.Contains("WsThickFrame", code);
        Assert.Contains("WsBorder", code);
        Assert.Contains("FramelessStyleMask", code);
        Assert.Contains("SetWindowStyle", code);
        Assert.Contains("currentWindowStyle & ~FramelessStyleMask", code);
        Assert.Contains("SwpFrameChanged", code);
    }

    [Fact]
    public void CaptureOverlayWindow_Suppresses_Dwm_Border_And_Corners()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));

        Assert.Contains("DwmWindowAttributeBorderColor = 34", code);
        Assert.Contains("DwmWindowAttributeWindowCornerPreference = 33", code);
        Assert.Contains("DwmColorNone = unchecked((int)0xFFFFFFFE)", code);
        Assert.Contains("DwmWindowCornerPreferenceDoNotRound = 1", code);
        Assert.Contains("TryApplyDwmVisualCleanup();", code);
        Assert.Contains("DWM 시각 정리는 실패해도 캡처 좌표에는 영향을 주지 않습니다.", code);
        Assert.Contains("DwmSetWindowAttribute", code);
    }

    [Fact]
    public void CaptureOverlayWindow_Clamps_Selection_Coordinates_To_Snapshot_Bounds()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));
        var constructor = ExtractMethod(code, "public CaptureOverlayWindow");
        var toScreenPointMethod = ExtractMethod(code, "private ScreenPoint ToScreenPoint");
        var completeSelectionMethod = ExtractMethod(code, "private void CompleteSelection");

        Assert.Contains("rect.ClipTo(_snapshotBounds)", constructor);
        Assert.Contains("Math.Clamp", toScreenPointMethod);
        Assert.Contains("_snapshotBounds.X + _snapshotBounds.Width", toScreenPointMethod);
        Assert.Contains("_snapshotBounds.Y + _snapshotBounds.Height", toScreenPointMethod);
        Assert.Contains("selectedRect.ClipTo(_snapshotBounds)", completeSelectionMethod);
        Assert.Contains("clippedRect.IsTooSmall(MinimumSelectionPixels)", completeSelectionMethod);
    }

    [Fact]
    public void CaptureOverlayWindow_Reinforces_Topmost_Until_Selection_Window_Closes()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));
        var selectMethod = ExtractMethod(code, "public Task<CaptureSelectionResult?> SelectAsync");
        var closedMethod = ExtractMethod(code, "private void CaptureOverlayWindow_Closed");
        var tickMethod = ExtractMethod(code, "private void TopmostReinforcementTimer_Tick");

        Assert.Contains("using Microsoft.UI.Dispatching;", code);
        Assert.Contains("TopmostReinforcementInterval = TimeSpan.FromMilliseconds(50)", code);
        Assert.Contains("_topmostReinforcementTimer = DispatcherQueue.CreateTimer();", code);
        Assert.Contains("_topmostReinforcementTimer.Tick += TopmostReinforcementTimer_Tick;", code);
        Assert.Contains("MoveToTopmost();", selectMethod);
        Assert.Contains("ActivateOverlayForSelection();", selectMethod);
        Assert.Contains("StartTopmostReinforcement();", selectMethod);
        Assert.Contains("KeepWindowTopmost();", tickMethod);
        Assert.DoesNotContain("_topmostReinforcementTimer.Stop();", tickMethod);
        Assert.Contains("_topmostReinforcementTimer.Stop();", closedMethod);
        Assert.Contains("_topmostReinforcementTimer.Tick -= TopmostReinforcementTimer_Tick;", closedMethod);
        Assert.DoesNotContain("TopmostReinforcementDurationMilliseconds", code);
        Assert.DoesNotContain("_topmostReinforcementStartedAt", code);
    }

    [Fact]
    public void CaptureOverlayWindow_Activates_Interactive_Overlay_And_Checks_Topmost_Failures()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));
        var activateMethod = ExtractMethod(code, "private void ActivateOverlayForSelection");
        var keepTopmostMethod = ExtractMethod(code, "private void KeepWindowTopmost");
        var tryTopmostMethod = ExtractMethod(code, "private void TrySetWindowTopmost");
        var setWindowPosDeclaration = ExtractDllImportDeclaration(code, "SetWindowPos");

        Assert.Contains("AppWindow.Show(true);", activateMethod);
        Assert.Contains("Activate();", activateMethod);
        Assert.Contains("SetForegroundWindow(_hwnd);", activateMethod);
        Assert.Contains("TrySetWindowTopmost(HwndTopmost", keepTopmostMethod);
        Assert.Contains("Marshal.GetLastWin32Error()", tryTopmostMethod);
        Assert.Contains("캡처 오버레이를 최상단으로 이동하지 못했습니다.", tryTopmostMethod);
        Assert.Contains("SetLastError = true", setWindowPosDeclaration);
        Assert.Contains("private static extern bool SetForegroundWindow", code);
    }

    [Fact]
    public void CaptureOverlayWindow_Reinforces_Topmost_After_Foreground_Activation()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));
        var activateMethod = ExtractMethod(code, "private void ActivateOverlayForSelection");

        Assert.Contains("AppWindow.Show(true);", activateMethod);
        Assert.Contains("Activate();", activateMethod);
        Assert.Contains("SetForegroundWindow(_hwnd);", activateMethod);
        Assert.Contains("BringWindowToTop(_hwnd);", activateMethod);
        Assert.Contains("TrySetWindowTopmost(HwndTopmost, SwpNoMove | SwpNoSize | SwpShowWindow);", activateMethod);
        Assert.Contains("private static extern bool BringWindowToTop", code);
        AssertAppearsBefore(activateMethod, "SetForegroundWindow(_hwnd);", "BringWindowToTop(_hwnd);");
        AssertAppearsBefore(activateMethod, "BringWindowToTop(_hwnd);", "TrySetWindowTopmost(HwndTopmost, SwpNoMove | SwpNoSize | SwpShowWindow);");
    }

    [Fact]
    public void CaptureOverlayWindow_Faults_And_Closes_When_Initial_Topmost_Reinforcement_Fails()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));
        var selectMethod = ExtractMethod(code, "public Task<CaptureSelectionResult?> SelectAsync");

        Assert.Contains("try", selectMethod);
        Assert.Contains("MoveToTopmost();", selectMethod);
        Assert.Contains("StartTopmostReinforcement();", selectMethod);
        Assert.Contains("catch (InvalidOperationException ex)", selectMethod);
        Assert.Contains("FailSelection(ex);", selectMethod);
        AssertAppearsBefore(selectMethod, "MoveToTopmost();", "ActivateOverlayForSelection();");
        AssertAppearsBefore(selectMethod, "ActivateOverlayForSelection();", "StartTopmostReinforcement();");
        AssertAppearsBefore(selectMethod, "StartTopmostReinforcement();", "return _completion.Task;");
    }

    [Fact]
    public void CapturePage_Uses_Shared_Area_Selection_Service()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));

        Assert.Contains("AreaSelectionService.SelectAsync", code);
        Assert.DoesNotContain("new CaptureOverlayWindow", code);
        Assert.DoesNotContain("private static async Task HideMainWindowForAreaSelectionAsync", code);
        Assert.DoesNotContain("DwmFlush", code);
        Assert.DoesNotContain("IsWindowVisible", code);
    }

    [Fact]
    // 메인 창 숨김과 합성 대기가 스냅샷 생성보다 먼저 수행되는 구조를 확인합니다.
    public void AreaSelectionService_Skips_Hide_Before_Snapshot_When_Main_Window_Is_Already_Hidden()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "AreaSelectionService.cs"));
        var normalizedCode = code.Replace("\r\n", "\n");

        Assert.Contains("var shouldHideMainWindow = IsMainWindowVisible(AppServices.MainWindow);", code);
        Assert.Contains("if (shouldHideMainWindow)", code);
        Assert.Contains("private static bool IsMainWindowVisible(Window? mainWindow)", code);
        Assert.Contains("mainWindow.AppWindow.Hide();", code);
        Assert.Contains("WaitForWindowToBecomeHiddenAsync", code);
        Assert.Contains("await WaitForDesktopCompositionToSettleAsync();", code);
        Assert.Contains("var snapshotBounds = AppServices.ScreenshotCapture.GetVirtualScreenBounds();", code);
        Assert.Contains("var desktopSnapshotPng = AppServices.ScreenshotCapture.CaptureRegionPng(snapshotBounds);", code);
        Assert.Contains("new CaptureOverlayWindow(snapshotBounds, desktopSnapshotPng, initialRect);", code);

        var hideIndex = normalizedCode.IndexOf("mainWindow.AppWindow.Hide();", StringComparison.Ordinal);
        var hiddenWaitIndex = normalizedCode.IndexOf("await WaitForWindowToBecomeHiddenAsync(WindowNative.GetWindowHandle(mainWindow));", StringComparison.Ordinal);
        var settleWaitIndex = normalizedCode.IndexOf("await WaitForDesktopCompositionToSettleAsync();", StringComparison.Ordinal);
        var visibleCheckIndex = normalizedCode.IndexOf("var shouldHideMainWindow = IsMainWindowVisible(AppServices.MainWindow);", StringComparison.Ordinal);
        var conditionalHideIndex = normalizedCode.IndexOf("if (shouldHideMainWindow)", StringComparison.Ordinal);
        var snapshotBoundsIndex = normalizedCode.IndexOf("var snapshotBounds = AppServices.ScreenshotCapture.GetVirtualScreenBounds();", StringComparison.Ordinal);
        var snapshotPngIndex = normalizedCode.IndexOf("var desktopSnapshotPng = AppServices.ScreenshotCapture.CaptureRegionPng(snapshotBounds);", StringComparison.Ordinal);
        var overlayIndex = normalizedCode.IndexOf("new CaptureOverlayWindow(snapshotBounds, desktopSnapshotPng, initialRect);", StringComparison.Ordinal);

        Assert.True(hideIndex >= 0);
        Assert.True(hiddenWaitIndex >= 0);
        Assert.True(settleWaitIndex >= 0);
        Assert.True(visibleCheckIndex >= 0);
        Assert.True(conditionalHideIndex >= 0);
        Assert.True(snapshotBoundsIndex >= 0);
        Assert.True(snapshotPngIndex >= 0);
        Assert.True(overlayIndex >= 0);
        Assert.True(hideIndex < hiddenWaitIndex);
        Assert.True(hiddenWaitIndex < settleWaitIndex);
        Assert.True(visibleCheckIndex < conditionalHideIndex);
        Assert.True(conditionalHideIndex < snapshotBoundsIndex);
        Assert.True(snapshotBoundsIndex < snapshotPngIndex);
        Assert.True(snapshotPngIndex < overlayIndex);
    }

    [Fact]
    public void AreaSelectionService_Dismisses_Shell_Flyout_After_Snapshot_Before_Overlay_Creation()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "AreaSelectionService.cs"));
        var normalizedCode = code.Replace("\r\n", "\n");

        Assert.Contains("ShellFlyoutDismissalService.DismissIfForegroundShellFlyoutAsync", code);

        var snapshotBoundsIndex = normalizedCode.IndexOf(
            "var snapshotBounds = AppServices.ScreenshotCapture.GetVirtualScreenBounds();",
            StringComparison.Ordinal);
        var snapshotPngIndex = normalizedCode.IndexOf(
            "var desktopSnapshotPng = AppServices.ScreenshotCapture.CaptureRegionPng(snapshotBounds);",
            StringComparison.Ordinal);
        var dismissIndex = normalizedCode.IndexOf(
            "await ShellFlyoutDismissalService.DismissIfForegroundShellFlyoutAsync();",
            StringComparison.Ordinal);
        var overlayIndex = normalizedCode.IndexOf(
            "var overlay = new CaptureOverlayWindow(snapshotBounds, desktopSnapshotPng, initialRect);",
            StringComparison.Ordinal);

        Assert.True(snapshotBoundsIndex >= 0);
        Assert.True(snapshotPngIndex >= 0);
        Assert.True(dismissIndex >= 0);
        Assert.True(overlayIndex >= 0);
        Assert.True(snapshotBoundsIndex < snapshotPngIndex);
        Assert.True(snapshotPngIndex < dismissIndex);
        Assert.True(dismissIndex < overlayIndex);
    }

    [Fact]
    // 합성 대기의 두 반영 요청과 실패 검사가 유지되는지 확인합니다.
    public void AreaSelectionService_Checks_DwmFlush_Result_Before_Overlay_Creation()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "AreaSelectionService.cs"));
        var normalizedCode = code.Replace("\r\n", "\n");

        Assert.Contains("private const int CompositionSettleDelayMilliseconds = 150;", code);
        Assert.Contains("private static async Task WaitForDesktopCompositionToSettleAsync()", code);
        Assert.Contains("await Task.Delay(CompositionSettleDelayMilliseconds);", code);
        Assert.Contains("var result = DwmFlush();", code);
        Assert.Contains("if (result != 0)", code);
        Assert.Contains("데스크톱 합성 반영에 실패했습니다.", code);
        Assert.Contains(
            "FlushDesktopComposition();\n        await Task.Delay(CompositionSettleDelayMilliseconds);\n        FlushDesktopComposition();",
            normalizedCode);
    }

    [Fact]
    public void AreaSelectionService_Does_Not_Depend_On_Fixed_Snapshot_Delay()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "AreaSelectionService.cs"));

        Assert.DoesNotContain("await Task.Delay(120);", code);
        Assert.Contains("WaitForWindowToBecomeHiddenAsync", code);
        Assert.Contains("FlushDesktopComposition();", code);
    }

    [Fact]
    // 창이 계속 보이면 제한 시간 초과로 실패하는지 확인합니다.
    public void AreaSelectionService_Fails_If_Main_Window_Remains_Visible()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "AreaSelectionService.cs"));

        Assert.Contains("throw new TimeoutException", code);
        Assert.Contains("IsWindowVisible(hwnd)", code);
        Assert.Contains("창이 제한 시간 안에 숨겨지거나 닫히지 않았습니다.", code);
    }

    [Fact]
    // 선택 창의 숨김 또는 파괴 확인 뒤 기존 합성 대기를 재사용하는지 확인합니다.
    public void AreaSelectionService_Waits_For_Selection_Overlay_Disappearance_Then_Composition()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "AreaSelectionService.cs"));
        var disappearanceMethod = ExtractMethod(code, "internal static async Task WaitForSelectionOverlayToDisappearAsync(nint hwnd)");
        var hiddenMethod = ExtractMethod(code, "private static async Task WaitForWindowToBecomeHiddenAsync(nint hwnd)");

        AssertAppearsBefore(disappearanceMethod, "await WaitForWindowToBecomeHiddenAsync(hwnd);", "await WaitForDesktopCompositionToSettleAsync();");
        Assert.Contains("!IsWindow(hwnd) || !IsWindowVisible(hwnd)", hiddenMethod);
        Assert.Contains("IsWindow(hwnd) && IsWindowVisible(hwnd)", hiddenMethod);
        Assert.Contains("await Task.Delay(HideStatePollIntervalMilliseconds);", hiddenMethod);
        Assert.Contains("throw new TimeoutException", hiddenMethod);
    }

    [Theory]
    [InlineData("public static async Task<UnitRegionSelectionResult?> SelectWithTargetAsync()", "SelectWithTargetAsync")]
    [InlineData("public static async Task<UnitRegionSelectionResult?> SelectWithTargetAsync(ScrollCaptureDiagnosticSession diagnostics)", "SelectWithTargetAsync")]
    [InlineData("public static async Task<ScrollCaptureTarget?> SelectScrollTargetAsync(ScrollCaptureTargetResolver resolver)", "SelectScrollTargetAsync")]
    // 각 선택 경로가 핸들을 미리 보관하고 성공 결과에만 종료 후 합성 대기를 수행하는지 확인합니다.
    public void UnitRegionSelectionService_Waits_For_Composition_Only_After_Success(string signature, string selectionMethod)
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "UnitRegionSelectionService.cs"));
        var method = ExtractMethod(code, signature);
        var wait = "await AreaSelectionService.WaitForSelectionOverlayToDisappearAsync(hwnd);";
        var selection = $"var result = await overlay.{selectionMethod}();";

        AssertAppearsBefore(method, "var hwnd = WindowNative.GetWindowHandle(overlay);", selection);
        AssertAppearsBefore(method, selection, "if (result is not null)");
        var successBlock = ExtractMethod(method, "if (result is not null)");
        Assert.Contains(wait, successBlock);
        Assert.Equal(1, method.Split(wait, StringSplitOptions.None).Length - 1);
        AssertAppearsBefore(method, wait, "return result;");
        var wrapper = ExtractMethod(code, "public static async Task<UnitRegionCandidate?> SelectAsync()");
        Assert.DoesNotContain("WaitForSelectionOverlayToDisappearAsync", wrapper);
    }

    private static string FindCaptureOverlayXamlPath(string fileName)
    {
        return FindAppFilePath("Overlays", fileName);
    }

    private static string FindAppFilePath(string directoryName, string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(
                directory.FullName,
                "src",
                "EzShot.App",
                directoryName,
                fileName);

            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"{fileName} was not found.");
    }

    private static void AssertAppearsBefore(string text, string first, string second)
    {
        var firstIndex = text.IndexOf(first, StringComparison.Ordinal);
        var secondIndex = text.IndexOf(second, StringComparison.Ordinal);

        Assert.True(firstIndex >= 0, $"'{first}'를 찾을 수 없습니다.");
        Assert.True(secondIndex >= 0, $"'{second}'를 찾을 수 없습니다.");
        Assert.True(firstIndex < secondIndex, $"'{first}'가 '{second}'보다 먼저 나와야 합니다.");
    }

    private static string ExtractDllImportDeclaration(string code, string methodName)
    {
        var methodIndex = code.IndexOf($"private static extern bool {methodName}", StringComparison.Ordinal);
        if (methodIndex < 0)
        {
            throw new InvalidOperationException($"{methodName} P/Invoke 선언을 찾을 수 없습니다.");
        }

        var attributeStartIndex = code.LastIndexOf("[DllImport", methodIndex, StringComparison.Ordinal);
        if (attributeStartIndex < 0)
        {
            throw new InvalidOperationException($"{methodName} DllImport 특성을 찾을 수 없습니다.");
        }

        var semicolonIndex = code.IndexOf(';', methodIndex);
        if (semicolonIndex < 0)
        {
            throw new InvalidOperationException($"{methodName} P/Invoke 선언의 끝을 찾을 수 없습니다.");
        }

        return code[attributeStartIndex..(semicolonIndex + 1)];
    }

    private static string ExtractMethod(string code, string signature)
    {
        var startIndex = code.IndexOf(signature, StringComparison.Ordinal);
        if (startIndex < 0)
        {
            throw new InvalidOperationException($"{signature} 메서드를 찾을 수 없습니다.");
        }

        var openingBraceIndex = code.IndexOf('{', startIndex);
        if (openingBraceIndex < 0)
        {
            throw new InvalidOperationException($"{signature} 메서드 본문을 찾을 수 없습니다.");
        }

        var depth = 0;
        for (var index = openingBraceIndex; index < code.Length; index++)
        {
            if (code[index] == '{')
            {
                depth++;
            }
            else if (code[index] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return code[startIndex..(index + 1)];
                }
            }
        }

        throw new InvalidOperationException($"{signature} 메서드의 끝을 찾을 수 없습니다.");
    }
}
