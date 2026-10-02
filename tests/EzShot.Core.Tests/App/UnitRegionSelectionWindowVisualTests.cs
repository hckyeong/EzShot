using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class UnitRegionSelectionWindowVisualTests
{
    // 원격 표시를 막는 캡처 제외 설정 없이 창 준비 실패의 정리 경로를 유지합니다.
    [Fact]
    public void UnitRegionSelectionWindow_Preserves_Remote_Visibility_And_Cleans_Up_Start_Failure()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var constructor = ExtractMethod(code, "public UnitRegionSelectionWindow(UnitRegionDetectionService detectionService,");
        var cleanup = ExtractMethod(code, "private void CleanupFailedSelectionStart()");

        Assert.DoesNotContain("SetWindowDisplayAffinity", code);
        Assert.Contains("CleanupFailedSelectionStart();", constructor);
        var uninstallIndex = cleanup.IndexOf("UninstallHooks();", StringComparison.Ordinal);
        var closeIndex = cleanup.IndexOf("Close();", StringComparison.Ordinal);
        Assert.True(uninstallIndex >= 0 && closeIndex > uninstallIndex);
    }

    // 선택 오버레이 XAML이 현재 후보의 투명 외곽선만 정의하는지 확인합니다.
    [Fact]
    public void UnitRegionSelectionWindow_Renders_Only_Current_Candidate_Outline()
    {
        var xaml = XDocument.Load(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        var rectangle = xaml
            .Descendants(presentation + "Rectangle")
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "UnitRegionRectangle");

        Assert.Equal("Transparent", (string?)rectangle.Attribute("Fill"));
        Assert.Equal("#2D8CFF", (string?)rectangle.Attribute("Stroke"));
        Assert.Equal("2", (string?)rectangle.Attribute("StrokeThickness"));
        Assert.Equal("Collapsed", (string?)rectangle.Attribute("Visibility"));
    }

    // 선택 오버레이 코드가 입력 투과 최상위 창 스타일을 유지하는지 확인합니다.
    [Fact]
    public void UnitRegionSelectionWindow_Uses_PassThrough_Topmost_Frameless_Overlay()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));

        Assert.Contains("WsExLayered", code);
        Assert.Contains("WsExTransparent", code);
        Assert.Contains("WsExToolWindow", code);
        Assert.Contains("WsExNoActivate", code);
        Assert.Contains("FramelessStyleMask", code);
        Assert.Contains("SetWindowStyle", code);
        Assert.Contains("SetExtendedWindowStyle", code);
        Assert.Contains("SetWindowPos", code);
        Assert.Contains("HwndTopmost", code);
        Assert.Contains("SetWindowsHookEx", code);
        Assert.Contains("WhMouseLl", code);
        Assert.Contains("WhKeyboardLl", code);
        Assert.Contains("VirtualKey.Escape", code);
    }

    // 마우스 이동 훅이 좌표만 전달하고 네이티브 후보 탐지를 직접 실행하지 않는지 확인합니다.
    [Fact]
    public void UnitRegionSelectionWindow_Coalesces_Mouse_Move_Detection_Outside_Hook_Callback()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var mouseHookMethod = ExtractMethod(code, "private nint MouseHookCallback");

        Assert.Contains("QueueCandidateDetection(point);", mouseHookMethod);
        Assert.DoesNotContain("UpdateCurrentCandidate();", mouseHookMethod);
        Assert.DoesNotContain("DetectTargetAtPoint", mouseHookMethod);
        Assert.Contains("_isDetectionQueued", code);
        Assert.Contains("DispatcherQueue.TryEnqueue", code);
    }

    // 상세 선택 시작 경로가 최초 후보 강조를 수행하는지 확인합니다.
    [Fact]
    public void UnitRegionSelectionWindow_Detects_Current_Candidate_When_Selection_Starts()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var selectMethod = ExtractMethod(code, "public Task<UnitRegionSelectionResult?> SelectWithTargetAsync()");

        Assert.Contains("UpdateCurrentCandidate();", selectMethod);
    }

    // 클릭 훅이 down과 up을 소비하면서 재검증과 종료를 UI 큐에 위임하는지 확인합니다.
    [Fact]
    public void UnitRegionSelectionWindow_Queues_Click_Pair_Without_Detecting_Or_Closing_In_Hook()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var mouseHookMethod = ExtractMethod(code, "private nint MouseHookCallback");

        Assert.Contains("TryReadMousePoint(lParam, out var point)", mouseHookMethod);
        Assert.Contains("TryQueueSelectionClick(point)", mouseHookMethod);
        Assert.Contains("TryQueueSelectionClickRelease()", mouseHookMethod);
        Assert.Contains("WmLbuttonUp", code);
        Assert.DoesNotContain("DetectTargetAtPoint", mouseHookMethod);
        Assert.DoesNotContain("Close();", mouseHookMethod);
    }

    // 후보가 없거나 표시 경계 밖을 클릭해도 대상 앱에 전달하지 않고 새 후보만 강조하는지 확인합니다.
    [Fact]
    public void UnitRegionSelectionWindow_Consumes_Click_Outside_Visible_Candidate_For_Revalidation()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var queueClickMethod = ExtractMethod(code, "private bool TryQueueSelectionClick(PointInt32 point)");

        Assert.Contains("_selectionClickHighlightedTarget = _currentTarget is not null", queueClickMethod);
        Assert.Contains("&& Contains(_currentTarget.Candidate.Bounds, point)", queueClickMethod);
        Assert.Contains("? _currentTarget", queueClickMethod);
        Assert.Contains(": null;", queueClickMethod);
        Assert.DoesNotContain("QueueCandidateDetection(point)", queueClickMethod);
        Assert.DoesNotContain("_currentTarget is null ||", queueClickMethod);
    }

    // 클릭 좌표의 후보를 다시 탐지하고 달라진 후보를 확정하지 않고 재강조하는지 확인합니다.
    [Fact]
    public void UnitRegionSelectionWindow_Revalidates_Clicked_Target_Before_Finalizing()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var processClickMethod = ExtractMethod(code, "private void ProcessSelectionClick()");

        Assert.Contains("DetectTargetAtPoint(_selectionClickPoint)", processClickMethod);
        Assert.Contains("!HasSameSelectionTarget(_selectionClickHighlightedTarget, clickedTarget)", processClickMethod);
        Assert.Contains("UpdateCandidate(clickedTarget.Candidate);", processClickMethod);
        Assert.Contains("_pendingResult = clickedTarget;", processClickMethod);
        Assert.Contains("_isSelectionFinalized = true;", processClickMethod);

        var updateIndex = processClickMethod.IndexOf("UpdateCandidate(clickedTarget.Candidate);", StringComparison.Ordinal);
        var pendingIndex = processClickMethod.IndexOf("_pendingResult = clickedTarget;", StringComparison.Ordinal);
        Assert.True(updateIndex >= 0);
        Assert.True(pendingIndex > updateIndex);
    }

    // 선택 결과가 Closed에서 훅 정리 이후에만 완료되는지 확인합니다.
    [Fact]
    public void UnitRegionSelectionWindow_Completes_Pending_Result_After_Hook_Cleanup()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var closedMethod = ExtractMethod(code, "private void UnitRegionSelectionWindow_Closed");

        Assert.Contains("_pendingResult", code);
        Assert.DoesNotContain("_completion.TrySetResult", ExtractMethod(code, "private void ProcessSelectionClick()"));

        var uninstallIndex = closedMethod.IndexOf("UninstallHooks();", StringComparison.Ordinal);
        var completionIndex = closedMethod.IndexOf("_completion.TrySet", StringComparison.Ordinal);
        Assert.True(uninstallIndex >= 0);
        Assert.True(completionIndex > uninstallIndex);
    }

    // 종료 후 콜백이 입력을 소비하지 않고 해제 실패 훅의 수명을 유지하는지 확인합니다.
    [Fact]
    public void UnitRegionSelectionWindow_Passes_Through_After_Close_And_Retains_Failed_Hooks()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var mouseHookMethod = ExtractMethod(code, "private nint MouseHookCallback");
        var keyboardHookMethod = ExtractMethod(code, "private nint KeyboardHookCallback");
        var uninstallMethod = ExtractMethod(code, "private void UninstallHooks()");

        var mouseClosingIndex = mouseHookMethod.IndexOf("if (_isClosing)", StringComparison.Ordinal);
        var mouseProcessingIndex = mouseHookMethod.IndexOf("TryReadMousePoint", StringComparison.Ordinal);
        var keyboardClosingIndex = keyboardHookMethod.IndexOf("if (_isClosing)", StringComparison.Ordinal);
        var keyboardProcessingIndex = keyboardHookMethod.IndexOf("VirtualKey.Escape", StringComparison.Ordinal);
        Assert.True(mouseClosingIndex >= 0);
        Assert.True(mouseProcessingIndex > mouseClosingIndex);
        Assert.True(keyboardClosingIndex >= 0);
        Assert.True(keyboardProcessingIndex > keyboardClosingIndex);
        Assert.Contains("if (UnhookWindowsHookEx(_mouseHookHandle))", uninstallMethod);
        Assert.Contains("if (UnhookWindowsHookEx(_keyboardHookHandle))", uninstallMethod);
        Assert.Contains("RetainFailedHook(_mouseHookHandle, _mouseHookProc);", uninstallMethod);
        Assert.Contains("RetainFailedHook(_keyboardHookHandle, _keyboardHookProc);", uninstallMethod);
        Assert.Contains("_isMouseUnhookAttempted", uninstallMethod);
        Assert.Contains("_isKeyboardUnhookAttempted", uninstallMethod);
        Assert.Contains("FailedHookRegistrations", code);
    }

    // 키보드 훅 등록 오류가 마우스 훅 해제 전에 보존되는지 확인합니다.
    [Fact]
    public void UnitRegionSelectionWindow_Preserves_Keyboard_Hook_Error_Before_Cleanup()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var installMethod = ExtractMethod(code, "private void InstallHooks()");

        var errorIndex = installMethod.IndexOf("var keyboardHookError = Marshal.GetLastWin32Error();", StringComparison.Ordinal);
        var uninstallIndex = installMethod.IndexOf("UninstallHooks();", StringComparison.Ordinal);
        Assert.True(errorIndex >= 0);
        Assert.True(uninstallIndex > errorIndex);
        Assert.Contains("Win32 오류: {keyboardHookError}", installMethod);
    }

    // 상세 선택 결과가 후보, 대상 창, 루트 창, 각 PID와 클릭 좌표를 보관하는지 확인합니다.
    [Fact]
    public void UnitRegionSelectionResult_Preserves_Target_Identity_And_Input_Point()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "UnitRegionSelectionResult.cs"));

        Assert.Contains("UnitRegionCandidate Candidate", code);
        Assert.Contains("nint WindowHandle", code);
        Assert.Contains("nint RootWindowHandle", code);
        Assert.Contains("uint WindowProcessId", code);
        Assert.Contains("uint RootProcessId", code);
        Assert.Contains("PointInt32 InputPoint", code);
    }

    // 탐지 서비스가 선택 HWND의 현재 경계를 같은 DWM 대체 경로와 화면 클리핑으로 제공하는지 확인합니다.
    [Fact]
    public void UnitRegionDetectionService_Uses_Win32_Hwnd_Detection_Without_Uia()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "UnitRegionDetectionService.cs"));

        Assert.DoesNotContain("System.Windows.Automation", code);
        Assert.DoesNotContain("AutomationElement", code);
        Assert.DoesNotContain("ElementFromPoint", code);
        Assert.Contains("WindowFromPoint", code);
        Assert.Contains("GetAncestor", code);
        Assert.Contains("DwmGetWindowAttribute", code);
        Assert.Contains("DwmWindowAttributeExtendedFrameBounds", code);
        Assert.Contains("GetWindowRect", code);
        Assert.Contains("IsWindowEnabled", code);
        Assert.Contains("UnitRegionSource.Window", code);
        Assert.Contains("UnitRegionSource.Fallback", code);
        Assert.Contains("DetectTargetAtPoint", code);
        Assert.Contains("TryGetCurrentCandidateBounds", code);
        Assert.Contains("visibleBounds.ClipTo(virtualScreenBounds)", code);
        Assert.Contains("windowProcessId", code);
        Assert.Contains("rootProcessId", code);
        Assert.DoesNotContain("Console.WriteLine", code);
        Assert.DoesNotContain("Debug.WriteLine", code);
    }

    // 기존 선택 API가 같은 상세 선택 경로를 호출한 뒤 후보만 투영하는지 확인합니다.
    [Fact]
    public void UnitRegionSelectionService_Projects_Legacy_Result_From_Detailed_Selection()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "UnitRegionSelectionService.cs"));
        var legacyMethod = ExtractMethod(code, "public static async Task<UnitRegionCandidate?> SelectAsync()");

        Assert.Contains("await SelectWithTargetAsync()", legacyMethod);
        Assert.Contains("return result?.Candidate;", legacyMethod);
    }

    // 상세 선택 서비스가 메인 창을 숨긴 다음 오버레이를 생성하는 순서를 확인합니다.
    [Fact]
    public void UnitRegionSelectionService_Hides_Main_Before_Showing_Overlay_Without_Managing_History()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "UnitRegionSelectionService.cs"));
        var normalizedCode = code.Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Contains("AreaSelectionService.HideMainWindowForAreaSelectionAsync(AppServices.MainWindow)", code);
        Assert.Contains("new UnitRegionSelectionWindow", code);
        Assert.Contains("UnitRegionDetectionService", code);
        Assert.DoesNotContain("CaptureHistoryDialog.HideForCaptureOrRecording", code);
        Assert.DoesNotContain("CaptureHistoryDialog.RestoreAfterCaptureOrRecording", code);

        var hideIndex = normalizedCode.IndexOf("AreaSelectionService.HideMainWindowForAreaSelectionAsync(AppServices.MainWindow)", StringComparison.Ordinal);
        var overlayIndex = normalizedCode.IndexOf("new UnitRegionSelectionWindow", StringComparison.Ordinal);

        Assert.True(hideIndex >= 0);
        Assert.True(overlayIndex > hideIndex);
    }

    // 스크롤 선택도 창을 먼저 숨기며 기본 HWND 선택 경로에 접근성 탐지를 섞지 않는지 확인합니다.
    [Fact]
    public void ScrollSelection_Is_OptIn_And_Hides_Main_Before_Constructing_Overlay()
    {
        var service = File.ReadAllText(FindAppFilePath("Services", "UnitRegionSelectionService.cs"));
        var scrollMethod = ExtractMethod(service, "public static async Task<ScrollCaptureTarget?> SelectScrollTargetAsync");
        var defaultMethod = ExtractMethod(service, "public static async Task<UnitRegionSelectionResult?> SelectWithTargetAsync()");
        Assert.True(scrollMethod.IndexOf("HideMainWindowForAreaSelectionAsync", StringComparison.Ordinal)
            < scrollMethod.IndexOf("new UnitRegionSelectionWindow", StringComparison.Ordinal));
        Assert.DoesNotContain("resolver", defaultMethod, StringComparison.OrdinalIgnoreCase);

        var overlay = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        Assert.DoesNotContain("ResolveAsync", ExtractMethod(overlay, "private nint MouseHookCallback"));
        Assert.DoesNotContain("RevalidateAsync", ExtractMethod(overlay, "private nint MouseHookCallback"));
        Assert.DoesNotContain("AutomationElement", overlay);
    }

    // 버튼 놓기가 재검증보다 빨라도 클릭을 초기화하지 않으면서 Esc 종료를 우선하는지 확인합니다.
    [Fact]
    public void ScrollSelection_Release_Waits_For_Validation_But_Allows_Cancellation()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var release = ExtractMethod(code, "private void FinishSelectionClickAfterRelease()");
        var cancellation = release.IndexOf("if (_isCancellationPending)", StringComparison.Ordinal);
        var validation = release.IndexOf("if (_isSelectionValidationPending)", StringComparison.Ordinal);
        var reset = release.IndexOf("ResetSelectionClick();", StringComparison.Ordinal);
        Assert.True(cancellation >= 0 && validation > cancellation && reset > validation);

        var click = ExtractMethod(code, "private bool TryQueueSelectionClick(PointInt32 point)");
        Assert.True(click.IndexOf("_isSelectionValidationPending =", StringComparison.Ordinal)
            < click.IndexOf("DispatcherQueue.TryEnqueue", StringComparison.Ordinal));
        var cancel = ExtractMethod(code, "private void CancelSelection()");
        Assert.Contains("CancelScrollResolution();", cancel);
    }

    // 클릭 위치와 본문 신원을 다시 확인하고 공통 완료 작업을 관찰한 결과만 반환하는지 확인합니다.
    [Fact]
    public void ScrollSelection_Revalidates_Click_Point_And_Observes_Common_Completion()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var click = ExtractMethod(code, "private async Task ProcessScrollSelectionClickAsync()");
        Assert.Contains("DetectTargetAtPoint(_selectionClickPoint)", click);
        Assert.Contains("WithWindowSelection(clickedTarget)", click);
        Assert.Contains("RevalidateAsync", click);
        Assert.Contains("target.RuntimeId.SequenceEqual", click);
        Assert.Contains("target.CaptureBounds ==", click);
        Assert.Contains("target.Source == highlightedTarget.Source", click);
        Assert.Contains("target.NativeScrollWindowHandle == highlightedTarget.NativeScrollWindowHandle", click);
        Assert.DoesNotContain("_completion.TrySet", click);

        var hover = ExtractMethod(code, "private async Task ResolveScrollCandidateAsync");
        Assert.Contains("generation != _hoverGeneration", hover);
        Assert.Contains("_isClosing", hover);
        var select = ExtractMethod(code, "public async Task<ScrollCaptureTarget?> SelectScrollTargetAsync()");
        Assert.Contains("await SelectWithTargetAsync()", select);
    }

    // 재검증 중 둘째 down이 첫 up 상태를 지우고 마지막 up 전에는 종료하지 않는지 확인합니다.
    [Fact]
    public void ScrollSelection_Repeated_Down_Keeps_Hook_Until_The_Final_Release()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var click = ExtractMethod(code, "private bool TryQueueSelectionClick(PointInt32 point)");
        var repeatedDown = ExtractMethod(click, "if (_isSelectionClickActive)");
        Assert.Contains("_isSelectionClickUpReceived = false;", repeatedDown);
        Assert.DoesNotContain("ResetSelectionClick", repeatedDown);
        Assert.DoesNotContain("Close", repeatedDown);
        Assert.True(repeatedDown.IndexOf("_isSelectionClickUpReceived = false;", StringComparison.Ordinal)
            < repeatedDown.IndexOf("return true;", StringComparison.Ordinal));

        var release = ExtractMethod(code, "private void FinishSelectionClickAfterRelease()");
        Assert.True(release.IndexOf("!_isSelectionClickUpReceived", StringComparison.Ordinal)
            < release.IndexOf("RequestClose", StringComparison.Ordinal));
        var validation = ExtractMethod(code, "private async Task ProcessScrollSelectionClickAsync()");
        Assert.Contains("if (!_isClosing && _isSelectionClickUpReceived) FinishSelectionClickAfterRelease();", validation);
        Assert.DoesNotContain("RequestClose", validation);
    }

    // 선택 화면은 안내판 없이 테두리만 정의하고 실패 사유는 상세 진단에 보관합니다.
    [Fact]
    public void ScrollSelection_Contains_Only_Outline_And_Keeps_Failure_Diagnostics()
    {
        var xaml = XDocument.Load(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        Assert.Empty(xaml.Descendants(presentation + "Border"));
        Assert.Empty(xaml.Descendants(presentation + "TextBlock"));
        Assert.Single(xaml.Descendants(presentation + "Rectangle"));
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        Assert.DoesNotContain("ScrollGuidance", code);
        Assert.DoesNotContain("MoveAndResize(work)", code);
        Assert.DoesNotContain("ApplyScrollWindowRegion", code);
        var show = ExtractMethod(code, "private void ShowScrollCandidate(");
        Assert.Contains("RecordSelectionUnavailable(failureReason)", show);
        Assert.Contains("RenderCandidateBounds(target?.CaptureBounds)", show);
        Assert.DoesNotContain("Activate()", show);
    }

    // 진단 선택도 본문 탐지기 없이 기존 HWND 경계를 표시하고 같은 클릭 재검증을 사용하는지 확인합니다.
    [Fact]
    public void DiagnosticSelection_Uses_Common_Hwnd_Selection_And_Preserves_Failure_Categories()
    {
        var service = File.ReadAllText(FindAppFilePath("Services", "UnitRegionSelectionService.cs"));
        var select = ExtractMethod(service,
            "public static async Task<UnitRegionSelectionResult?> SelectWithTargetAsync(ScrollCaptureDiagnosticSession diagnostics)");
        Assert.Contains("resolver: null, diagnostics: diagnostics", select);
        Assert.Contains("await overlay.SelectWithTargetAsync()", select);

        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var update = ExtractMethod(code, "private void UpdateCandidate(");
        Assert.Contains("RenderCandidateBounds(candidate?.Bounds)", update);
        Assert.Contains("RecordSelectionUnavailable", update);
        Assert.Contains("SC-SELECT-DISPLAY", update);
        var click = ExtractMethod(code, "private void ProcessSelectionClick()");
        Assert.Contains("ScrollCaptureStage.Confirming", click);
        Assert.Contains("SC-CONFIRM", click);
        Assert.Contains("RecordSelectionUnavailable", click);
        var cleanup = ExtractMethod(code, "private void RecordHookCleanupFailure(");
        Assert.Contains("AddCleanupFailure(exception)", cleanup);
        Assert.Contains("SC-CLEANUP", cleanup);
        var close = ExtractMethod(code, "private void RequestClose(");
        Assert.True(close.IndexOf("AddCleanupFailure(exception)", StringComparison.Ordinal)
            < close.IndexOf("Fail(\"SC-CLEANUP\"", StringComparison.Ordinal));
        Assert.Contains("AddCleanupFailure(exception)", close);
    }

    // 같은 경계와 DPI에서는 네이티브 이동·재그리기를 생략하고 실제 변경만 한 번 배치합니다.
    [Fact]
    public void UnitRegionSelectionWindow_Skips_Unchanged_Outline_And_Preserves_Dpi_Layout()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var update = ExtractMethod(code, "private void UpdateCandidate(");
        var render = ExtractMethod(code, "private void RenderCandidateBounds(");
        Assert.Contains("RenderCandidateBounds(candidate?.Bounds)", update);
        Assert.Contains("UpdateCandidateOutline(outerBounds, outerBounds)", render);
        var unchanged = render.IndexOf("_displayedCandidateBounds == selectedBounds && _displayedCandidateDpi == dpi", StringComparison.Ordinal);
        var move = render.IndexOf("AppWindow.MoveAndResize(outerBounds)", StringComparison.Ordinal);
        Assert.True(unchanged >= 0 && move > unchanged);
        Assert.Equal(1, render.Split("AppWindow.MoveAndResize(outerBounds)").Length - 1);
        Assert.Contains("if (_displayedCandidateBounds is null) return;", render);
        Assert.Contains("_displayedCandidateDpi = GetDpiForWindow(_hwnd)", render);
        var outline = ExtractMethod(code, "private void UpdateCandidateOutline(");
        Assert.Contains("visibleOutline.Width / scale", outline);
        Assert.Contains("visibleOutline.Height / scale", outline);
        Assert.Contains("(visibleOutline.X - windowBounds.X) / scale", outline);
        Assert.Contains("(visibleOutline.Y - windowBounds.Y) / scale", outline);
        Assert.Contains("GetDpiForWindow(_hwnd)", outline);
    }

    // 저장소 루트까지 올라가 앱 소스 파일의 절대 경로를 찾습니다.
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

    // 중괄호 깊이를 따라 지정한 시그니처의 메서드 본문을 추출합니다.
    private static string ExtractMethod(string code, string signature)
    {
        var startIndex = code.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(startIndex >= 0);

        var openingBraceIndex = code.IndexOf('{', startIndex);
        Assert.True(openingBraceIndex >= 0);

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

        throw new InvalidOperationException($"{signature} 메서드 끝을 찾을 수 없습니다.");
    }
}
