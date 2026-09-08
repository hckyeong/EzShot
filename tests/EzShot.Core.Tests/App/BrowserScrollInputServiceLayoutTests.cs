namespace EzShot.Core.Tests.App;

public sealed class BrowserScrollInputServiceLayoutTests
{
    // 기존 사각형 경로와 단위영역 선택 결과 경로의 공개 세션 API를 확인합니다.
    [Fact]
    public void Service_Exposes_Session_Api_For_Scroll_Capture_Integration()
    {
        var code = ReadServiceCode();

        Assert.Contains("public sealed class BrowserScrollInputService : IDisposable", code);
        Assert.Contains("public static BrowserScrollInputService Create(ScreenRect selectionBounds)", code);
        Assert.Contains("public static BrowserScrollInputService Create(UnitRegionSelectionResult selection)", code);
        Assert.Contains("public void EnsureTargetIsForeground()", code);
        Assert.Contains("public void ScrollUp(int detents)", code);
        Assert.Contains("public void ScrollDown(int detents)", code);
        Assert.Contains("public bool IsEscapePressed()", code);
        Assert.Contains("public void Dispose()", code);
    }

    // 새 생성 경로가 중앙점을 다시 계산하지 않고 저장된 경계와 입력점을 사용하는지 확인합니다.
    [Fact]
    public void Unit_Region_Create_Uses_The_Persisted_Bounds_And_Input_Point()
    {
        var code = ReadServiceCode();
        var createMethod = ExtractMethod(
            code,
            "public static BrowserScrollInputService Create(UnitRegionSelectionResult selection)");

        Assert.Contains("selection.InputPoint.X", createMethod);
        Assert.Contains("selection.InputPoint.Y", createMethod);
        Assert.Contains("selection.Candidate.Bounds", createMethod);
        Assert.Contains("selection.WindowHandle", createMethod);
        Assert.Contains("selection.RootWindowHandle", createMethod);
        Assert.DoesNotContain("GetSelectionCenter(", createMethod);
        Assert.DoesNotContain("WindowFromPoint(", createMethod);
    }

    // 단위영역 창과 루트 창의 핸들·PID·GA_ROOT 관계를 서로 독립적으로 재검증하는지 확인합니다.
    [Fact]
    public void Unit_Region_Target_Revalidates_Both_Window_Identities_And_Root_Relationship()
    {
        var code = ReadServiceCode();
        var validationMethod = ExtractMethod(code, "private static void ValidatePersistedUnitRegionTarget");
        var identityMethod = ExtractMethod(code, "private static void ValidateWindowIdentity");

        Assert.Contains("ValidateWindowIdentity(selectionWindow, selectionWindowProcessId", validationMethod);
        Assert.Contains("ValidateWindowIdentity(rootWindow, rootProcessId", validationMethod);
        Assert.Contains("GetAncestor(selectionWindow, GaRoot)", validationMethod);
        Assert.Contains("currentRootWindow != rootWindow", validationMethod);
        Assert.Contains("window == nint.Zero || !IsWindow(window)", identityMethod);
        Assert.Contains("GetTargetProcessId(window)", identityMethod);
        Assert.Contains("currentProcessId != expectedProcessId", identityMethod);
        Assert.Contains("currentProcessId == (uint)Environment.ProcessId", identityMethod);
        Assert.Contains("IsShellTarget(window, currentProcessId)", identityMethod);
    }

    // 선택 경계의 크기 상한과 입력점 포함 여부를 생성 전 검증하는지 확인합니다.
    [Fact]
    public void Unit_Region_Target_Validates_Bounds_Size_And_Input_Point()
    {
        var code = ReadServiceCode();
        var method = ExtractMethod(code, "private static void ValidateSelectionBoundsAndInputPoint");

        Assert.Contains("ScrollCaptureLimits.ValidateFrameSize(selectionBounds.Width, selectionBounds.Height)", method);
        Assert.Contains("(long)selectionBounds.X + selectionBounds.Width", method);
        Assert.Contains("(long)selectionBounds.Y + selectionBounds.Height", method);
        Assert.Contains("right > int.MaxValue", method);
        Assert.Contains("bottom > int.MaxValue", method);
        Assert.Contains("inputPoint.X < selectionBounds.X", method);
        Assert.Contains("inputPoint.X >= right", method);
        Assert.Contains("inputPoint.Y < selectionBounds.Y", method);
        Assert.Contains("inputPoint.Y >= bottom", method);
    }

    // 현재 후보 경계와 입력점 아래의 선택 HWND 계층이 매번 유지되는지 확인합니다.
    [Fact]
    public void Unit_Region_Target_Revalidates_Current_Bounds_And_Exact_Hwnd_Subtree()
    {
        var code = ReadServiceCode();
        var validationMethod = ExtractMethod(code, "private static void ValidatePersistedUnitRegionTarget");
        var pointMethod = ExtractMethod(code, "private static void EnsureInputPointTargetsPersistedWindow");

        Assert.Contains(
            "UnitRegionDetectionService.TryGetCurrentCandidateBounds(selectionWindow, out var currentBounds)",
            validationMethod);
        Assert.Contains("currentBounds != selectionBounds", validationMethod);
        Assert.Contains("WindowFromPoint(inputPoint)", pointMethod);
        Assert.Contains("GetAncestor(hitWindow, GaRoot)", pointMethod);
        Assert.Contains("hitRootWindow != rootWindow", pointMethod);
        Assert.Contains("hitWindow != selectionWindow && !IsChild(selectionWindow, hitWindow)", pointMethod);
    }

    // 공개 전경 확인이 새 경로의 전체 선택 상태 검증을 호출하는지 확인합니다.
    [Fact]
    public void Unit_Region_Target_Is_Revalidated_During_Every_Foreground_Check()
    {
        var code = ReadServiceCode();
        var foregroundMethod = ExtractMethod(code, "internal void EnsureTargetIsForeground(string stage)");
        var sendMethod = ExtractMethod(code, "private void SendWheel");

        Assert.Contains("if (_usesPersistedUnitRegionTarget)", foregroundMethod);
        Assert.Contains("ValidatePersistedUnitRegionTarget(", foregroundMethod);
        Assert.True(CountOccurrences(sendMethod, "EnsureTargetIsForeground(") >= 2);
        AssertAppearsBefore(sendMethod, "EnsureTargetIsForeground(", "SendInput");
    }

    [Fact]
    public void Create_Resolves_Selection_Center_To_A_Root_Target_Window()
    {
        var code = ReadServiceCode();
        var createMethod = ExtractMethod(code, "public static BrowserScrollInputService Create");
        var centerMethod = ExtractMethod(code, "private static NativePoint GetSelectionCenter");

        Assert.Contains("selectionBounds.Width <= 0", centerMethod);
        Assert.Contains("selectionBounds.Height <= 0", centerMethod);
        Assert.Contains("(long)selectionBounds.X", centerMethod);
        Assert.Contains("(long)selectionBounds.Y", centerMethod);
        Assert.Contains("GetSelectionCenter(selectionBounds)", createMethod);
        Assert.Contains("WindowFromPoint(selectionCenter)", createMethod);
        Assert.Contains("GetAncestor(hitWindow, GaRoot)", createMethod);
        Assert.Contains("hitWindow == nint.Zero", createMethod);
        Assert.Contains("targetWindow == nint.Zero", createMethod);
        AssertAppearsBefore(createMethod, "WindowFromPoint(selectionCenter)", "GetAncestor(hitWindow, GaRoot)");
    }

    [Fact]
    public void Create_Rejects_Invalid_Own_Process_And_Shell_Targets()
    {
        var code = ReadServiceCode();
        var createMethod = ExtractMethod(code, "public static BrowserScrollInputService Create");
        var processMethod = ExtractMethod(code, "private static uint GetTargetProcessId");
        var shellMethod = ExtractMethod(code, "private static bool IsShellTarget");

        Assert.Contains("IsWindow(targetWindow)", createMethod);
        Assert.Contains("GetTargetProcessId(targetWindow)", createMethod);
        Assert.Contains("targetProcessId == (uint)Environment.ProcessId", createMethod);
        Assert.Contains("IsShellTarget(targetWindow, targetProcessId)", createMethod);
        Assert.Contains("GetWindowThreadProcessId", processMethod);
        Assert.Contains("threadId == 0", processMethod);
        Assert.Contains("GetDesktopWindow()", shellMethod);
        Assert.Contains("GetShellWindow()", shellMethod);
        Assert.Contains("targetProcessId == shellProcessId", shellMethod);
    }

    [Fact]
    public void Create_Requires_Foreground_Activation_And_Actual_Foreground_Match()
    {
        var code = ReadServiceCode();
        var createMethod = ExtractMethod(code, "public static BrowserScrollInputService Create");
        var activationMethod = ExtractMethod(code, "private static void ActivateTargetWindow");

        Assert.Contains("ActivateTargetWindow(targetWindow);", createMethod);
        Assert.Contains("if (!SetForegroundWindow(targetWindow))", activationMethod);
        Assert.Contains("GetForegroundWindow() != targetWindow", activationMethod);
        AssertAppearsBefore(activationMethod, "SetForegroundWindow(targetWindow)", "GetForegroundWindow() != targetWindow");
    }

    [Fact]
    public void Foreground_Activation_Waits_For_The_Target_Message_Queue_Before_Verification()
    {
        var code = ReadServiceCode();
        var activationMethod = ExtractMethod(code, "private static void ActivateTargetWindow");

        Assert.Contains("SendMessageTimeout(", activationMethod);
        Assert.Contains("WmNull", activationMethod);
        Assert.Contains("SmtoBlock | SmtoAbortIfHung | SmtoErrorOnExit", activationMethod);
        Assert.Contains("ForegroundActivationBarrierTimeoutMilliseconds", activationMethod);
        Assert.Contains("activationBarrier == nint.Zero", activationMethod);
        AssertAppearsBefore(activationMethod, "SetForegroundWindow(targetWindow)", "SendMessageTimeout(");
        AssertAppearsBefore(activationMethod, "SendMessageTimeout(", "GetForegroundWindow() != targetWindow");
        Assert.Contains("private static extern nint SendMessageTimeout", code);
    }

    [Fact]
    public void Session_Moves_And_Restores_Cursor_With_Checked_Return_Values()
    {
        var code = ReadServiceCode();
        var createMethod = ExtractMethod(code, "public static BrowserScrollInputService Create");
        var moveMethod = ExtractMethod(code, "private void MoveCursorToSelectionPoint");
        var disposeMethod = ExtractMethod(code, "public void Dispose()");

        Assert.Contains("if (!GetCursorPos(out var originalCursorPosition))", createMethod);
        Assert.Contains("if (!SetCursorPos(_selectionCenter.X, _selectionCenter.Y))", moveMethod);
        Assert.Contains("if (!SetCursorPos(_originalCursorPosition.X, _originalCursorPosition.Y))", disposeMethod);
        Assert.Contains("Marshal.GetLastWin32Error()", createMethod);
        Assert.Contains("Marshal.GetLastWin32Error()", moveMethod);
        Assert.Contains("Marshal.GetLastWin32Error()", disposeMethod);
    }

    [Fact]
    public void Wheel_Input_Uses_Full_Input_Union_And_Verifies_SendInput_Count()
    {
        var code = ReadServiceCode();
        var sendMethod = ExtractMethod(code, "private void SendWheel");
        var deltaMethod = ExtractMethod(code, "private static int GetWheelDelta");
        var inputUnion = ExtractStruct(code, "private struct InputUnion");
        var mouseInput = ExtractStruct(code, "private struct MouseInput");

        Assert.Contains("Marshal.SizeOf<Input>()", sendMethod);
        Assert.Contains("ValidateInputSize(inputSize);", sendMethod);
        Assert.Contains("Type = InputMouse", sendMethod);
        Assert.Contains("MouseData = unchecked((uint)wheelDelta)", sendMethod);
        Assert.Contains("Flags = MouseEventfWheel", sendMethod);
        Assert.Contains("SendInput((uint)inputs.Length, inputs, inputSize)", sendMethod);
        Assert.Contains("sentInputCount != (uint)inputs.Length", sendMethod);
        Assert.Contains("Marshal.GetLastWin32Error()", sendMethod);
        Assert.Contains("관리자 권한으로 실행된 브라우저의 UIPI 차단", sendMethod);
        Assert.Contains("detents <= 0", deltaMethod);
        Assert.Contains("detents > int.MaxValue / WheelDelta", deltaMethod);
        Assert.Contains("checked(detents * WheelDelta)", deltaMethod);
        Assert.Contains("[StructLayout(LayoutKind.Explicit)]", code);
        Assert.Contains("[FieldOffset(0)]", inputUnion);
        Assert.Contains("public MouseInput MouseInput;", inputUnion);
        Assert.Contains("public KeyboardInput KeyboardInput;", inputUnion);
        Assert.Contains("public HardwareInput HardwareInput;", inputUnion);
        Assert.Contains("public uint MouseData;", mouseInput);
        Assert.Contains("public nint ExtraInfo;", mouseInput);
        Assert.Contains("IntPtr.Size == 8 ? 40 : 28", code);
    }

    [Fact]
    public void Escape_Cancellation_Uses_The_Async_Key_Down_Bit()
    {
        var code = ReadServiceCode();
        var escapeMethod = ExtractMethod(code, "public bool IsEscapePressed()");

        Assert.Contains("GetAsyncKeyState(VirtualKeyEscape)", escapeMethod);
        Assert.Contains("& KeyStatePressed", escapeMethod);
        Assert.Contains("!= 0", escapeMethod);
    }

    [Fact]
    public void Wheel_Input_Rejects_Pressed_Modifier_Keys()
    {
        var code = ReadServiceCode();
        var sendMethod = ExtractMethod(code, "private void SendWheel");
        var modifierMethod = ExtractMethod(code, "private static void EnsureNoModifierKeysPressed");

        Assert.True(CountOccurrences(sendMethod, "EnsureNoModifierKeysPressed();") >= 2);
        Assert.Contains("VirtualKeyShift", modifierMethod);
        Assert.Contains("VirtualKeyControl", modifierMethod);
        Assert.Contains("VirtualKeyMenu", modifierMethod);
        Assert.Contains("Ctrl, Shift, Alt 키를 놓아 주세요.", modifierMethod);
    }

    // 단계 이름을 전달하더라도 커서 이동 전후의 전경 검증 순서를 유지합니다.
    [Fact]
    public void Every_Wheel_Input_Revalidates_Foreground_Immediately_Before_SendInput()
    {
        var code = ReadServiceCode();
        var scrollUpMethod = ExtractMethod(code, "public void ScrollUp(int detents)");
        var scrollDownMethod = ExtractMethod(code, "public void ScrollDown(int detents)");
        var sendMethod = ExtractMethod(code, "private void SendWheel");

        Assert.Contains("SendWheel(GetWheelDelta(detents, 1));", scrollUpMethod);
        Assert.Contains("SendWheel(GetWheelDelta(detents, -1));", scrollDownMethod);

        var firstFocusCheck = sendMethod.IndexOf("EnsureTargetIsForeground(", StringComparison.Ordinal);
        var cursorMove = sendMethod.IndexOf("MoveCursorToSelectionPoint();", StringComparison.Ordinal);
        var pointTargetCheck = sendMethod.IndexOf("EnsureSelectionPointTargetsWindow();", StringComparison.Ordinal);
        var secondFocusCheck = sendMethod.IndexOf(
            "EnsureTargetIsForeground(",
            firstFocusCheck + "EnsureTargetIsForeground(".Length,
            StringComparison.Ordinal);
        var sendInput = sendMethod.IndexOf("SendInput", StringComparison.Ordinal);

        Assert.True(firstFocusCheck >= 0);
        Assert.True(cursorMove > firstFocusCheck);
        Assert.True(pointTargetCheck > cursorMove);
        Assert.True(secondFocusCheck > pointTargetCheck);
        Assert.True(sendInput > secondFocusCheck);
        Assert.True(CountOccurrences(sendMethod, "IsEscapePressed()") >= 2);
    }

    [Fact]
    public void Wheel_Input_Revalidates_The_Window_Under_The_Selection_Point()
    {
        var code = ReadServiceCode();
        var method = ExtractMethod(code, "private void EnsureSelectionPointTargetsWindow");

        Assert.Contains("WindowFromPoint(_selectionCenter)", method);
        Assert.Contains("GetAncestor(hitWindow, GaRoot)", method);
        Assert.Contains("rootWindow != _targetWindow", method);
        Assert.Contains("다른 창이 스크롤 캡처 영역을 가려", method);
    }

    // 입력 전송 실패와 대상 변경을 문자열 해석 없이 서로 다른 코드로 보존합니다.
    [Fact]
    public void Input_And_Target_Failures_Have_Explicit_Codes()
    {
        var code = ReadServiceCode();
        var send = ExtractMethod(code, "private void SendWheel");
        var target = ExtractMethod(code, "private static void ValidatePersistedUnitRegionTarget");
        Assert.Contains("new ScrollCaptureOperationException(\"SC-INPUT\"", send);
        Assert.Contains("new ScrollCaptureOperationException(\"SC-TARGET\"", target);
        Assert.Contains("new ScrollCaptureForegroundException(", code);
        Assert.DoesNotContain("new AggregateException", code);
        Assert.Contains("creationException.Data[ScrollCaptureOperationException.CleanupFailureKey] = restoreException", code);
    }

    private static int CountOccurrences(string code, string value)
    {
        var count = 0;
        var index = 0;

        while ((index = code.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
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
        return ExtractBlock(code, methodSignature, "method");
    }

    private static string ExtractStruct(string code, string structSignature)
    {
        return ExtractBlock(code, structSignature, "struct");
    }

    private static string ExtractBlock(string code, string signature, string blockKind)
    {
        var blockStart = code.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(blockStart >= 0, $"{signature} was not found.");

        var braceStart = code.IndexOf('{', blockStart);
        Assert.True(braceStart >= 0, $"{signature} body was not found.");

        var depth = 0;
        for (var index = braceStart; index < code.Length; index++)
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
                    return code[blockStart..(index + 1)];
                }
            }
        }

        throw new InvalidOperationException($"{signature} {blockKind} body was not found.");
    }

    private static string ReadServiceCode()
    {
        return File.ReadAllText(FindAppFilePath("Services", "BrowserScrollInputService.cs"));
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
