# Start Menu Snapshot Dismiss Overlay Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 시작 메뉴가 열린 상태에서 영역 캡처를 실행해도 시작 메뉴가 캡처 배경에는 포함되고, 실제 영역 선택 오버레이는 시작 메뉴에 가려지지 않게 만든다.

**Architecture:** 영역 선택 시작 시 현재 데스크톱을 먼저 PNG 스냅샷으로 고정한다. 그 다음 foreground 창이 Windows Shell flyout으로 확인되는 경우에만 `Escape` 입력으로 실제 시작 메뉴/검색 패널을 닫고, 닫힌 실제 화면 위에 스냅샷 기반 `CaptureOverlayWindow`를 띄운다. 무조건 `Escape`를 보내지 않고 Shell 프로세스 allowlist를 통과한 경우에만 닫아 일반 앱 메뉴나 편집 상태를 건드리지 않는다.

**Tech Stack:** C#/.NET 8, WinUI 3, Windows App SDK, Win32 `GetForegroundWindow`/`GetWindowThreadProcessId`/`SendInput`, DWM `DwmFlush`, xUnit source-layout tests

---

## 배경과 원인

현재 `CaptureOverlayWindow`는 `SetWindowPos(HWND_TOPMOST)`, `SetForegroundWindow`, `BringWindowToTop`, 50ms topmost 보강 타이머를 이미 사용한다. 이 방식은 일반 앱 창 앞에서는 동작하지만, 시작 메뉴는 일반 앱 창이 아니라 Windows Shell flyout 계층이므로 WinUI topmost 창이 항상 그 위에 그려진다고 보장할 수 없다.

이번 변경은 topmost 호출을 더 늘리지 않는다. 대신 시작 메뉴가 보이는 순간을 스냅샷으로 저장한 뒤 실제 Shell flyout은 닫고, 사용자가 조작하는 오버레이는 고정된 스냅샷 위에서 표시한다.

참고 문서:
- Microsoft Learn `SetWindowPos`: `HWND_TOPMOST`는 topmost/non-topmost z-order 계약을 다루며 Shell UI 위 표시를 보장하는 API가 아니다.
- Microsoft Learn `SetForegroundWindow`: foreground 전환에는 Windows의 사용자 입력/포커스 제한이 있다.
- Microsoft Learn `SendInput`: 키보드 입력 주입 결과를 반환값으로 확인해야 한다.

## 파일 구조

- Modify: `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`
  - 영역 선택 서비스가 스냅샷을 먼저 만들고, Shell flyout 닫기 후 오버레이를 생성하는 순서를 source test로 고정한다.
- Modify: `tests/EzShot.Core.Tests/App/HotkeyIntegrationLayoutTests.cs`
  - 새 Shell flyout 닫기 서비스가 foreground Shell 프로세스만 대상으로 `Escape`를 보내는 구조를 source test로 고정한다.
- Create: `src/EzShot.App/Services/ShellFlyoutDismissalService.cs`
  - foreground window의 프로세스명을 검사하고, 시작 메뉴/검색 패널 계열일 때만 `SendInput(Escape)`를 수행한다.
  - 닫기 후 DWM composition settle을 기다려 실제 Shell flyout이 내려간 뒤 오버레이가 생성되게 한다.
- Modify: `src/EzShot.App/Services/AreaSelectionService.cs`
  - 데스크톱 스냅샷 생성 직후, 오버레이 생성 직전에 `ShellFlyoutDismissalService.DismissIfForegroundShellFlyoutAsync()`를 호출한다.

## 범위 제외

- UAC 보안 화면, 잠금 화면, 관리자 권한 elevated 창 위 표시까지 보장하지 않는다.
- 시작 메뉴를 실제로 덮는 privileged overlay나 `uiAccess` 매니페스트는 도입하지 않는다.
- 일반 앱의 팝업 메뉴까지 자동으로 닫는 기능은 이번 범위에 포함하지 않는다.
- PrintScreen 저수준 훅 구조는 변경하지 않는다.
- 캡처 좌표 clamp, 저장, 편집기, 녹화 기능은 변경하지 않는다.

## Task 1: 스냅샷 이후 Shell flyout 닫기 순서 테스트

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`

- [ ] **Step 1: RED 테스트 추가**

`AreaSelectionService_Skips_Hide_Before_Snapshot_When_Main_Window_Is_Already_Hidden` 테스트 아래에 다음 테스트를 추가한다.

```csharp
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
```

- [ ] **Step 2: RED 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter AreaSelectionService_Dismisses_Shell_Flyout_After_Snapshot_Before_Overlay_Creation
```

Expected: `ShellFlyoutDismissalService.DismissIfForegroundShellFlyoutAsync` 호출이 아직 없어 실패한다.

## Task 2: Shell flyout 닫기 서비스 구조 테스트

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/HotkeyIntegrationLayoutTests.cs`

- [ ] **Step 1: RED 테스트 추가**

`HotkeyRegistrationManager_Routes_PrintScreen_Through_Interceptor_Instead_Of_RegisterHotKey` 테스트 아래에 다음 테스트를 추가한다.

```csharp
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
    Assert.Contains("if (!IsForegroundShellFlyout())", dismissMethod);
    Assert.Contains("return;", dismissMethod);
    Assert.Contains("SendEscapeKeyPress();", dismissMethod);
    Assert.Contains("await WaitForDesktopCompositionToSettleAsync();", dismissMethod);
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
```

- [ ] **Step 2: 프로세스명 판정 테스트 추가**

바로 아래에 다음 테스트를 추가한다.

```csharp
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
```

- [ ] **Step 3: RED 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "ShellFlyoutDismissalService_Only_Sends_Escape_For_Known_Shell_Foreground_Processes|ShellFlyoutDismissalService_Does_Not_Treat_Normal_App_Processes_As_Shell_Flyouts"
```

Expected: `src\EzShot.App\Services\ShellFlyoutDismissalService.cs`가 아직 없어 실패한다.

## Task 3: ShellFlyoutDismissalService 구현

**Files:**
- Create: `src/EzShot.App/Services/ShellFlyoutDismissalService.cs`

- [ ] **Step 1: 서비스 파일 생성**

아래 파일을 새로 만든다.

```csharp
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace EzShot.App.Services;

internal static class ShellFlyoutDismissalService
{
    private const int DismissSettleDelayMilliseconds = 80;
    private const int InputKeyboard = 1;
    private const ushort VkEscape = 0x1B;
    private const uint KeyeventfKeyup = 0x0002;

    private static readonly HashSet<string> ShellFlyoutProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost",
        "SearchHost",
        "ShellExperienceHost"
    };

    public static async Task DismissIfForegroundShellFlyoutAsync()
    {
        if (!IsForegroundShellFlyout())
        {
            return;
        }

        SendEscapeKeyPress();
        await WaitForDesktopCompositionToSettleAsync();
    }

    internal static bool IsShellFlyoutProcessName(string? processName)
    {
        return !string.IsNullOrWhiteSpace(processName)
            && ShellFlyoutProcessNames.Contains(processName);
    }

    private static bool IsForegroundShellFlyout()
    {
        var foregroundWindow = GetForegroundWindow();
        if (foregroundWindow == nint.Zero)
        {
            return false;
        }

        _ = GetWindowThreadProcessId(foregroundWindow, out var processId);
        if (processId == 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(unchecked((int)processId));
            return IsShellFlyoutProcessName(process.ProcessName);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static void SendEscapeKeyPress()
    {
        var inputs = new[]
        {
            new Input
            {
                Type = InputKeyboard,
                Data = new InputUnion
                {
                    Keyboard = new KeyboardInput
                    {
                        VirtualKey = VkEscape
                    }
                }
            },
            new Input
            {
                Type = InputKeyboard,
                Data = new InputUnion
                {
                    Keyboard = new KeyboardInput
                    {
                        VirtualKey = VkEscape,
                        Flags = KeyeventfKeyup
                    }
                }
            }
        };

        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent == inputs.Length)
        {
            return;
        }

        var error = Marshal.GetLastWin32Error();
        throw new InvalidOperationException($"시작 메뉴를 닫기 위한 Escape 입력을 전송하지 못했습니다. Win32 오류: {error}.");
    }

    private static async Task WaitForDesktopCompositionToSettleAsync()
    {
        FlushDesktopComposition();
        await Task.Delay(DismissSettleDelayMilliseconds);
        FlushDesktopComposition();
    }

    private static void FlushDesktopComposition()
    {
        var result = DwmFlush();
        if (result == 0)
        {
            return;
        }

        var hresult = unchecked((uint)result);
        throw new InvalidOperationException($"시작 메뉴 닫기 후 화면 합성 대기 중 실패했습니다. HRESULT: 0x{hresult:X8}");
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, Input[] inputs, int inputSize);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmFlush();

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }
}
```

- [ ] **Step 2: 서비스 구조 테스트 GREEN 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "ShellFlyoutDismissalService_Only_Sends_Escape_For_Known_Shell_Foreground_Processes|ShellFlyoutDismissalService_Does_Not_Treat_Normal_App_Processes_As_Shell_Flyouts"
```

Expected: 새 서비스 구조 테스트 2개가 통과한다.

## Task 4: AreaSelectionService에 스냅샷 후 닫기 연결

**Files:**
- Modify: `src/EzShot.App/Services/AreaSelectionService.cs`

- [ ] **Step 1: 스냅샷 직후 Shell flyout 닫기 호출 추가**

`SelectAsync`를 아래 구조로 변경한다.

```csharp
public static async Task<CaptureSelectionResult?> SelectAsync(ScreenRect? initialRect = null)
{
    var shouldHideMainWindow = IsMainWindowVisible(AppServices.MainWindow);
    if (shouldHideMainWindow)
    {
        await HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);
    }

    var snapshotBounds = AppServices.ScreenshotCapture.GetVirtualScreenBounds();
    var desktopSnapshotPng = AppServices.ScreenshotCapture.CaptureRegionPng(snapshotBounds);
    await ShellFlyoutDismissalService.DismissIfForegroundShellFlyoutAsync();
    var overlay = new CaptureOverlayWindow(snapshotBounds, desktopSnapshotPng, initialRect);
    return await overlay.SelectAsync();
}
```

- [ ] **Step 2: 순서 테스트 GREEN 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter AreaSelectionService_Dismisses_Shell_Flyout_After_Snapshot_Before_Overlay_Creation
```

Expected: 스냅샷 생성, Shell flyout 닫기, 오버레이 생성 순서 테스트가 통과한다.

## Task 5: 회귀 테스트와 빌드

**Files:**
- Verify only

- [ ] **Step 1: 관련 source-layout 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureOverlayWindowVisualTests|HotkeyIntegrationLayoutTests"
```

Expected: 캡처 오버레이 및 단축키 통합 source-layout 테스트가 모두 통과한다.

- [ ] **Step 2: Core 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected: Core 테스트가 모두 통과한다.

- [ ] **Step 3: 앱 Release 빌드**

Run:

```powershell
dotnet build src\EzShot.App\EzShot.App.csproj -c Release
```

Expected: 오류 없이 Release 빌드가 통과한다.

## Task 6: Windows 11 수동 검증

**Files:**
- Verify only

- [ ] **Step 1: 시작 메뉴 위 영역 선택 확인**

1. EzShot을 실행하고 영역 캡처 단축키를 확인한다.
2. 메인 창을 숨긴다.
3. Windows 시작 메뉴를 연다.
4. 영역 캡처 단축키를 누른다.
5. 시작 메뉴가 실제로 닫히고, 시작 메뉴가 포함된 고정 배경 스냅샷 위에 EzShot 흰색 오버레이가 전체 화면에 보이는지 확인한다.
6. 시작 메뉴가 있던 위치 위에서도 드래그 선택이 가능한지 확인한다.
7. 저장된 이미지에 시작 메뉴가 포함되는지 확인한다.

- [ ] **Step 2: 검색 패널 위 영역 선택 확인**

1. Windows 검색 패널을 연다.
2. 영역 캡처 단축키를 누른다.
3. 검색 패널이 포함된 고정 배경 스냅샷 위에서 영역 선택이 가능한지 확인한다.
4. 저장된 이미지에 검색 패널이 포함되는지 확인한다.

- [ ] **Step 3: 일반 앱 foreground 안전성 확인**

1. 메모장이나 브라우저 같은 일반 앱을 foreground로 둔다.
2. 시작 메뉴나 검색 패널을 열지 않은 상태에서 영역 캡처 단축키를 누른다.
3. 일반 앱에 불필요한 `Escape` 동작이 발생하지 않는지 확인한다.
4. 영역 선택과 저장이 기존처럼 동작하는지 확인한다.

## 위험과 대응

- **Shell 프로세스명 변경:** Windows 업데이트로 시작 메뉴 프로세스명이 바뀌면 닫기 조건이 동작하지 않을 수 있다. 이 경우 임시 로그를 남기지 말고, 재현 환경에서 `GetForegroundWindow` 기준 프로세스명과 class name을 별도 진단한 뒤 allowlist를 갱신한다.
- **무조건 Escape 전송 위험:** 일반 앱의 메뉴나 입력 상태를 취소할 수 있으므로 금지한다. 반드시 `IsForegroundShellFlyout()`이 `true`인 경우에만 `SendInput`을 호출한다.
- **SendInput 실패:** 실패를 무시하면 기존처럼 오버레이가 시작 메뉴 뒤에 가려질 수 있으므로 Win32 오류를 포함해 예외로 올린다.
- **DWM settle 지연:** 80ms 대기와 전후 `DwmFlush`로 시작 메뉴 닫힘 반영을 기다린다. 수동 검증에서 닫힘 잔상이 보이면 지연값을 올리기 전에 실제 composition 완료 여부를 재진단한다.

## 자체 검토

- 요구 반영: 시작 메뉴가 캡처 결과에 포함되고, 실제 오버레이는 시작 메뉴에 가려지지 않는 구조를 반영했다.
- 안전성: 일반 앱 foreground에서는 `Escape`를 보내지 않도록 Shell 프로세스 allowlist를 필수 조건으로 두었다.
- 테스트 가능성: source-layout 테스트로 호출 순서와 Win32 입력 주입 구조를 고정하고, Windows 11 수동 검증으로 Shell UI 실제 동작을 확인한다.
- 배포 영향: 새 외부 의존성은 없고 배포 용량 증가는 코드 크기 수준이다. installer/portable 구조 변경은 필요 없다.
