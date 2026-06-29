# Capture Overlay Topmost Activation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 단축키로 영역 캡처를 시작했을 때 `CaptureOverlayWindow`가 다른 창 뒤에 가려져 클릭할 수 없는 상태를 줄이고, topmost 설정 실패를 조용히 무시하지 않게 만든다.

**Architecture:** 캡처 선택 오버레이는 사용자가 직접 클릭해야 하는 인터랙티브 전체 화면 창이므로 표시 직후 전경 활성화를 시도하고, 선택이 끝나거나 취소되어 창이 닫힐 때까지 `HWND_TOPMOST` 보강을 유지한다. `SetWindowPos` topmost 실패는 `Marshal.GetLastWin32Error()`를 포함한 예외로 보존하되, `SetForegroundWindow`는 Windows 전경 제한에 걸릴 수 있으므로 보조 시도로만 사용한다.

**Tech Stack:** C#/.NET 8, WinUI 3, Windows App SDK, Win32 `SetWindowPos`/`SetForegroundWindow`, xUnit 문자열 기반 WinUI 회귀 테스트

---

## 원인 요약

현재 `CaptureOverlayWindow`는 `SelectAsync()`에서 `Activate()`, `MoveToTopmost()`, `StartTopmostReinforcement()`를 호출하지만 topmost 보강은 `TopmostReinforcementDurationMilliseconds = 500d` 동안만 유지된다. 이후 다른 topmost 창이나 전체화면 창이 앞으로 올라오면 캡처 오버레이가 뒤에 가릴 수 있다.

또한 `KeepWindowTopmost()`의 `SetWindowPos(HWND_TOPMOST, ..., SWP_NOACTIVATE | SWP_SHOWWINDOW)` 반환값을 확인하지 않는다. 실패해도 사용자에게 보이는 오류가 없고, 단축키 흐름에서는 메인 창이 이미 숨겨져 있어 앱이 무반응처럼 보인다.

## 파일 구조

- Modify: `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`
  - 시작 시 500ms만 topmost 보강하는 기존 계약을 제거하고, 선택 종료까지 보강을 유지하는 구조를 테스트한다.
  - 인터랙티브 오버레이 활성화와 topmost 실패 처리 구조를 테스트한다.
- Modify: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs`
  - topmost 보강 타이머를 창이 닫힐 때까지 유지한다.
  - 표시 직후 `AppWindow.Show(true)`, `Activate()`, `SetForegroundWindow(_hwnd)`를 수행하는 helper를 추가한다.
  - `SetWindowPos` topmost 실패를 `InvalidOperationException`으로 전파한다.

## 비범위

- 선택 좌표 clamp, 스냅샷 PNG 생성, `CaptureSelectionResult`, 캡처/녹화 엔진은 변경하지 않는다.
- `RecordingOverlayWindow`와 `UnitRegionSelectionWindow`는 클릭 방식과 입력 구조가 다르므로 변경하지 않는다.
- 전역 단축키 등록 정책과 설정 UI는 변경하지 않는다.
- 현재 작업 트리에 이전 변경이 많으므로 이번 작업은 새 계획서와 위 두 파일만 추가 변경한다.

## Task 1: topmost 보강 계약을 테스트로 갱신

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`

- [x] **Step 1: RED 테스트로 기존 500ms 보강 계약 교체**

`CaptureOverlayWindow_Reinforces_Topmost_During_Startup` 테스트를 아래 테스트로 교체한다.

```csharp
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
```

- [x] **Step 2: 인터랙티브 활성화와 실패 처리 RED 테스트 추가**

위 테스트 바로 아래에 아래 테스트를 추가한다.

```csharp
[Fact]
public void CaptureOverlayWindow_Activates_Interactive_Overlay_And_Checks_Topmost_Failures()
{
    var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));
    var activateMethod = ExtractMethod(code, "private void ActivateOverlayForSelection");
    var keepTopmostMethod = ExtractMethod(code, "private void KeepWindowTopmost");
    var tryTopmostMethod = ExtractMethod(code, "private void TrySetWindowTopmost");

    Assert.Contains("AppWindow.Show(true);", activateMethod);
    Assert.Contains("Activate();", activateMethod);
    Assert.Contains("SetForegroundWindow(_hwnd);", activateMethod);
    Assert.Contains("TrySetWindowTopmost(HwndTopmost", keepTopmostMethod);
    Assert.Contains("Marshal.GetLastWin32Error()", tryTopmostMethod);
    Assert.Contains("캡처 오버레이를 최상단으로 이동하지 못했습니다.", tryTopmostMethod);
    Assert.Contains("SetLastError = true", code);
    Assert.Contains("private static extern bool SetForegroundWindow", code);
}
```

- [x] **Step 3: RED 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureOverlayWindow_Reinforces_Topmost_Until_Selection_Window_Closes|CaptureOverlayWindow_Activates_Interactive_Overlay_And_Checks_Topmost_Failures"
```

Expected: 현재 코드에는 500ms duration과 `_topmostReinforcementStartedAt`가 남아 있고, `ActivateOverlayForSelection`, `TrySetWindowTopmost`, `SetForegroundWindow`가 없으므로 실패한다.

Result: 2026-06-28에 새 테스트 2개가 실패하는 RED를 확인했다.

## Task 2: 캡처 오버레이 topmost/활성화 구현

**Files:**
- Modify: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs`

- [x] **Step 1: duration 기반 상태 제거**

아래 상수와 필드를 제거한다.

```csharp
private const double TopmostReinforcementDurationMilliseconds = 500d;
private DateTimeOffset _topmostReinforcementStartedAt;
```

- [x] **Step 2: SelectAsync 표시 순서 변경**

`SelectAsync()`를 아래 구조로 바꾼다. 리뷰에서 초기 topmost 실패 시 표시된 오버레이가 남을 수 있다는 문제가 확인되어, `MoveToTopmost()`, `ActivateOverlayForSelection()`, `StartTopmostReinforcement()` 전체를 `try/catch`로 감싼다.

```csharp
public Task<CaptureSelectionResult?> SelectAsync()
{
    try
    {
        MoveToTopmost();
        ActivateOverlayForSelection();
        StartTopmostReinforcement();
    }
    catch (InvalidOperationException ex)
    {
        FailSelection(ex);
    }

    _ = OverlayPage.Focus(FocusState.Programmatic);
    return _completion.Task;
}
```

- [x] **Step 3: 인터랙티브 활성화 helper 추가**

`MoveToTopmost()` 근처에 아래 메서드를 추가한다.

```csharp
private void ActivateOverlayForSelection()
{
    AppWindow.Show(true);
    Activate();
    SetForegroundWindow(_hwnd);
}
```

- [x] **Step 4: topmost 보강 타이머를 닫힐 때까지 유지**

`StartTopmostReinforcement()`와 `TopmostReinforcementTimer_Tick()`를 아래 구조로 바꾼다.

```csharp
private void StartTopmostReinforcement()
{
    KeepWindowTopmost();
    _topmostReinforcementTimer.Start();
}

private void TopmostReinforcementTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
{
    try
    {
        KeepWindowTopmost();
    }
    catch (InvalidOperationException ex)
    {
        FailSelection(ex);
    }
}
```

`CancelSelection()` 근처에 timer 예외를 선택 실패로 연결하는 helper를 추가한다.

```csharp
private void FailSelection(Exception exception)
{
    _topmostReinforcementTimer.Stop();
    _completion.TrySetException(exception);
    Close();
}
```

- [x] **Step 5: SetWindowPos topmost 실패 처리 추가**

`KeepWindowTopmost()`를 아래 구조로 바꾸고, 바로 아래에 `TrySetWindowTopmost()`를 추가한다.

```csharp
private void KeepWindowTopmost()
{
    TrySetWindowTopmost(
        HwndTopmost,
        SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
}

private void TrySetWindowTopmost(nint insertAfter, uint flags)
{
    if (SetWindowPos(
        _hwnd,
        insertAfter,
        0,
        0,
        0,
        0,
        flags))
    {
        return;
    }

    var error = Marshal.GetLastWin32Error();
    throw new InvalidOperationException($"캡처 오버레이를 최상단으로 이동하지 못했습니다. Win32 오류: {error}.");
}
```

- [x] **Step 6: SetForegroundWindow P/Invoke 추가**

기존 `SetWindowPos` P/Invoke 아래에 추가한다.

```csharp
[DllImport("user32.dll")]
private static extern bool SetForegroundWindow(nint hwnd);
```

- [x] **Step 7: GREEN 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureOverlayWindow_Reinforces_Topmost_Until_Selection_Window_Closes|CaptureOverlayWindow_Activates_Interactive_Overlay_And_Checks_Topmost_Failures"
```

Expected: 새 topmost/활성화 구조 테스트가 통과한다.

Result: 2026-06-28에 topmost/활성화/초기 실패 처리 집중 테스트 3개가 통과했다.

## Task 3: 회귀 테스트, 리뷰, 빌드 검증

**Files:**
- Verify only

- [x] **Step 1: 캡처 오버레이 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter CaptureOverlayWindowVisualTests
```

Expected: 캡처 오버레이 구조 테스트가 모두 통과한다.

Result: 19개 통과.

- [x] **Step 2: 전체 Core 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected: 전체 Core 테스트가 통과한다.

Result: 342개 통과.

- [x] **Step 3: Infrastructure 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

Expected: 전체 Infrastructure 테스트가 통과한다.

Result: 61개 통과.

- [x] **Step 4: 앱 빌드 실행**

Run:

```powershell
dotnet build src\EzShot.App\EzShot.App.csproj
```

Expected: 앱 프로젝트 빌드가 통과한다.

Result: 경고 0개, 오류 0개로 통과.

- [ ] **Step 5: 수동 확인 항목**

1. 앱을 실행하고 캡처 단축키를 설정한다.
2. 다른 앱 창을 크게 열고, 가능하면 항상 위 또는 전체화면 창을 앞에 둔다.
3. 캡처 단축키를 누른다.
4. 영역 선택 오버레이가 다른 창 뒤에 숨지 않고 화면 전체에서 드래그 가능한지 확인한다.
5. `Esc`로 취소했을 때 앱이 정상 복귀하는지 확인한다.
6. 영역을 드래그해 캡처했을 때 기존 클립보드/기록 추가가 유지되는지 확인한다.

## 자체 검토

- 요구사항 반영: 단축키 입력 후 오버레이가 다른 창에 가려져 클릭할 수 없는 현상에 직접 대응한다.
- 원인 대응: 500ms 시작 보강만 하던 구조를 선택 창 생명주기 동안 보강하는 구조로 변경한다.
- 실패 처리: `SetWindowPos` 실패를 무시하지 않고 Win32 오류를 포함해 보존한다.
- 범위 제한: 캡처 좌표, 스냅샷, 녹화 오버레이, 단위영역 오버레이는 변경하지 않는다.
- 테스트 전략: 기존 문자열 기반 WinUI 회귀 테스트 패턴을 유지한다.
