# Start Menu Visible Shell Dismissal Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 시작 메뉴가 foreground 창으로 잡히지 않아도, 스냅샷 캡처 후 실제 시작 메뉴를 닫고 오버레이를 띄우게 만든다.

**Architecture:** 기존 `AreaSelectionService`의 순서는 유지한다: 화면 스냅샷 생성, Shell flyout 닫기, `CaptureOverlayWindow` 생성. `ShellFlyoutDismissalService`는 foreground 창만 보지 않고 visible top-level 창을 열거해 시작 메뉴/Search/Shell flyout 프로세스를 찾으며, `Escape` 전송 후 해당 창이 사라질 때까지 짧게 polling한다.

**Tech Stack:** C# 12, .NET 8, WinUI 3, Win32 `EnumWindows`/`IsWindowVisible`/`GetWindowThreadProcessId`/`SendInput`, DWM `DwmFlush`, xUnit source-layout tests, Inno Setup packaging.

---

### Task 1: RED 테스트 추가

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/HotkeyIntegrationLayoutTests.cs`

- [ ] **Step 1: visible top-level Shell 창 열거 요구 테스트 추가**

`ShellFlyoutDismissalService_Only_Sends_Escape_For_Known_Shell_Foreground_Processes` 아래에 다음 테스트를 추가한다.

```csharp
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
```

- [ ] **Step 2: 닫힘 확인 polling 요구 테스트 추가**

같은 테스트 파일에 다음 테스트를 추가한다.

```csharp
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
```

- [ ] **Step 3: RED 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "ShellFlyoutDismissalService_Detects_Visible_Top_Level_Shell_Flyouts_When_Not_Foreground|ShellFlyoutDismissalService_Waits_Until_Shell_Flyout_Is_No_Longer_Visible"
```

Expected: 현재 `EnumWindows`, `HasVisibleShellFlyoutWindow`, `WaitForShellFlyoutToCloseAsync`가 없어서 실패한다.

### Task 2: Shell flyout 감지와 닫힘 대기 구현

**Files:**
- Modify: `src/EzShot.App/Services/ShellFlyoutDismissalService.cs`

- [ ] **Step 1: foreground 조건을 visible shell flyout 조건으로 확장**

`DismissIfForegroundShellFlyoutAsync`는 `IsForegroundShellFlyout()` 또는 `HasVisibleShellFlyoutWindow()` 중 하나가 참일 때만 `Escape`를 보낸다. 일반 앱 foreground에는 `Escape`를 보내지 않는다.

- [ ] **Step 2: top-level window 열거 구현**

`EnumWindows` 콜백에서 visible 창만 대상으로 하고, 창의 process name이 `StartMenuExperienceHost`, `SearchHost`, `ShellExperienceHost` 중 하나면 Shell flyout이 떠 있다고 판단한다.

- [ ] **Step 3: 닫힘 polling 구현**

`Escape` 전송 후 `ShellFlyoutCloseMaxWaitMilliseconds` 동안 `HasVisibleShellFlyoutWindow()`가 false가 될 때까지 대기한다. 대기 후에도 DWM flush를 수행해 실제 오버레이 생성 시점의 합성 상태를 안정화한다.

- [ ] **Step 4: 한글 예외 메시지 정정**

이미 깨져 있는 예외 메시지를 정상 UTF-8 한글 문장으로 교체한다.

### Task 3: 검증과 패키징

**Files:**
- Verify only

- [ ] **Step 1: 신규 RED 테스트 GREEN 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "ShellFlyoutDismissalService_Detects_Visible_Top_Level_Shell_Flyouts_When_Not_Foreground|ShellFlyoutDismissalService_Waits_Until_Shell_Flyout_Is_No_Longer_Visible"
```

- [ ] **Step 2: 관련 레이아웃 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureOverlayWindowVisualTests|HotkeyIntegrationLayoutTests"
```

- [ ] **Step 3: 전체 테스트와 빌드 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
dotnet build EzShot.sln -c Release
```

- [ ] **Step 4: 포터블과 설치용 산출물 재생성**

Run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\Build-SelfContainedInstaller.ps1
```

Expected: `artifacts\publish\EzShot-win-x64-portable\EzShot.App.exe`와 `artifacts\installer\EzShotSetup.exe`가 갱신된다.

## 자체 검토

- 기존 캡처 데이터 흐름은 바꾸지 않고 Shell flyout 감지와 닫힘 확인만 강화한다.
- 일반 앱에 무조건 `Escape`를 보내지 않는 안전 조건을 유지한다.
- 외부 의존성은 추가하지 않으며 배포 용량 변화는 코드 크기 수준이다.
