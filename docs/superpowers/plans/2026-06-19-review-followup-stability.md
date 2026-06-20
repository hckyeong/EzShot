# EzShot Review Follow-up Stability Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 리뷰에서 확인된 창 생명주기, 기록창 숨김 책임, 저장창 위치 복원, Win32 호출 안정성 문제를 제품 동작에 맞게 정리합니다.

**Architecture:** 녹화/캡처 흐름의 UI 복귀 시점은 호출한 페이지가 책임지고, 단위영역 선택 서비스는 영역 선택만 담당하도록 역할을 분리합니다. 독립 창 위치 보정은 Core의 순수 정책 함수로 분리해 테스트하고, WinUI 창에서는 해당 정책을 사용해 오프스크린 복원을 막습니다.

**Tech Stack:** C# 12, .NET 8, WinUI 3, Win32 interop, xUnit, 기존 문자열 기반 UI 구조 테스트와 Core 순수 로직 테스트.

---

## 파일 구조

- Create: `src/EzShot.Core/Display/WindowPlacementPolicy.cs`
  - 저장창/기록창의 마지막 위치가 현재 모니터 영역 밖이면 안전한 위치로 보정하는 순수 정책입니다.
- Create: `tests/EzShot.Core.Tests/Display/WindowPlacementPolicyTests.cs`
  - 위치 보정 정책을 WinUI 없이 검증합니다.
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
  - 버튼으로 시작한 녹화가 중지되면 저장창을 띄우기 전에 메인창을 먼저 복귀시킵니다.
- Modify: `src/EzShot.App/Services/UnitRegionSelectionService.cs`
  - 단위영역 선택 서비스에서 기록창 숨김/복원 책임을 제거합니다.
- Modify: `src/EzShot.App/Views/CaptureHistoryDialog.xaml.cs`
  - 마지막 창 위치 복원 시 오프스크린 보정을 적용하고, topmost Win32 호출 실패를 명시적으로 처리합니다.
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
  - 마지막 창 위치 복원 시 오프스크린 보정을 적용합니다.
- Modify: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs`
  - DWM 정리 호출은 best-effort임을 코드로 명확히 하고, 필수 Win32 호출은 실패 시 원인을 보존합니다.
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`
  - 녹화 중지 후 메인창 복귀 순서와 단위영역 선택 서비스 책임 분리를 고정합니다.
- Modify: `tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`
  - 기록창/저장창 위치 보정 연결과 topmost 처리 구조를 고정합니다.

---

### Task 1: 녹화 중지 후 메인창 복귀 시점 조정

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`

- [ ] **Step 1: 실패 테스트 작성**

`tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`에 다음 테스트를 추가합니다.

```csharp
[Fact]
public void RecordingPage_Restores_Main_Window_Before_Save_Dialog_Preparation()
{
    var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
    var stopMethod = ExtractMethod(code, "private async Task StopRecordingAsync");

    var stopIndex = stopMethod.IndexOf("var segment = await session.StopAsync(CancellationToken.None);", StringComparison.Ordinal);
    var restoreIndex = stopMethod.IndexOf("RestoreMainWindowAfterRecording();", stopIndex, StringComparison.Ordinal);
    var prepareIndex = stopMethod.IndexOf("preparedSave = await PrepareRecordingSaveAsync(", StringComparison.Ordinal);

    Assert.True(stopIndex >= 0);
    Assert.True(restoreIndex > stopIndex);
    Assert.True(prepareIndex > restoreIndex);
}
```

- [ ] **Step 2: 테스트 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingPage_Restores_Main_Window_Before_Save_Dialog_Preparation
```

Expected: 현재 `RestoreMainWindowAfterRecording()`이 `finally`에만 있으므로 실패합니다.

- [ ] **Step 3: 메인창 복귀 호출 위치 이동**

`src/EzShot.App/Views/RecordingPage.xaml.cs`의 `StopRecordingAsync()`에서 `session.StopAsync()` 직후에 메인창 복귀를 호출합니다. `finally`의 기존 호출은 정리용으로 유지합니다. `RestoreMainWindowAfterRecording()`은 내부에서 `_mainWindowStateBeforeRecording = null;`을 수행하므로 두 번 호출되어도 동작이 중복되지 않습니다.

```csharp
var segment = await session.StopAsync(CancellationToken.None);
RestoreMainWindowAfterRecording();

preparedSave = await PrepareRecordingSaveAsync(
    segment.Duration,
    segment.SourceRect,
    segment.RawVideoPath,
    includeSystemAudio: false,
    segment.FrameRate);
```

- [ ] **Step 4: 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingPage_Restores_Main_Window_Before_Save_Dialog_Preparation
```

Expected: 통과합니다.

- [ ] **Step 5: 커밋**

```powershell
git add src\EzShot.App\Views\RecordingPage.xaml.cs tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs
git commit -m "fix: restore main window before recording save dialog"
```

---

### Task 2: 단위영역 선택 서비스에서 기록창 복원 책임 제거

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`
- Modify: `tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`
- Modify: `src/EzShot.App/Services/UnitRegionSelectionService.cs`

- [ ] **Step 1: 실패 테스트 작성**

`tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`에 다음 테스트를 추가합니다.

```csharp
[Fact]
public void UnitRegionSelectionService_Does_Not_Restore_Capture_History_Window()
{
    var code = File.ReadAllText(FindAppFilePath("Services", "UnitRegionSelectionService.cs"));

    Assert.DoesNotContain("CaptureHistoryDialog.HideForCaptureOrRecording", code);
    Assert.DoesNotContain("CaptureHistoryDialog.RestoreAfterCaptureOrRecording", code);
}
```

`tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`의 기존 `CapturePage_Restores_Main_Window_After_Capture_By_Trigger_Policy` 테스트에는 다음 검증을 유지하거나 추가합니다.

```csharp
Assert.Contains("CaptureHistoryDialog.HideForCaptureOrRecording();", runCaptureMethod);
Assert.Contains("CaptureHistoryDialog.RestoreAfterCaptureOrRecording();", runCaptureMethod);
```

- [ ] **Step 2: 테스트 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter UnitRegionSelectionService_Does_Not_Restore_Capture_History_Window
```

Expected: 현재 `UnitRegionSelectionService.SelectAsync()`가 기록창 숨김/복원을 직접 호출하므로 실패합니다.

- [ ] **Step 3: 서비스 책임 축소**

`src/EzShot.App/Services/UnitRegionSelectionService.cs`를 다음 구조로 단순화합니다.

```csharp
using EzShot.App.Overlays;
using EzShot.Core.Capture;

namespace EzShot.App.Services;

public static class UnitRegionSelectionService
{
    public static async Task<UnitRegionCandidate?> SelectAsync()
    {
        await AreaSelectionService.HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);

        var detectionService = new UnitRegionDetectionService();
        var overlay = new UnitRegionSelectionWindow(detectionService);
        return await overlay.SelectAsync();
    }
}
```

이 변경 후 기록창 숨김/복원은 `CapturePage.RunCaptureAsync()`와 `RecordingPage`의 녹화 시작/종료 흐름만 담당합니다.

- [ ] **Step 4: 관련 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "UnitRegionSelectionService_Does_Not_Restore_Capture_History_Window|CapturePage_Restores_Main_Window_After_Capture_By_Trigger_Policy|RecordingPage_Hides_Capture_History_Window_While_Recording"
```

Expected: 세 테스트가 모두 통과합니다.

- [ ] **Step 5: 커밋**

```powershell
git add src\EzShot.App\Services\UnitRegionSelectionService.cs tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs tests\EzShot.Core.Tests\App\CaptureHistoryDialogLayoutTests.cs
git commit -m "fix: centralize capture history visibility ownership"
```

---

### Task 3: 독립 창 위치 복원 정책 추가

**Files:**
- Create: `src/EzShot.Core/Display/WindowPlacementPolicy.cs`
- Create: `tests/EzShot.Core.Tests/Display/WindowPlacementPolicyTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

`tests/EzShot.Core.Tests/Display/WindowPlacementPolicyTests.cs`를 생성합니다.

```csharp
using EzShot.Core.Capture;
using EzShot.Core.Display;

namespace EzShot.Core.Tests.Display;

public sealed class WindowPlacementPolicyTests
{
    [Fact]
    public void ResolveVisibleBounds_Keeps_Window_When_Enough_Area_Is_Visible()
    {
        var requested = new ScreenRect(100, 120, 1040, 720);
        var monitors = new[]
        {
            new DisplayMonitor("모니터 1", new ScreenRect(0, 0, 1920, 1080), true)
        };

        var resolved = WindowPlacementPolicy.ResolveVisibleBounds(requested, monitors);

        Assert.Equal(requested, resolved);
    }

    [Fact]
    public void ResolveVisibleBounds_Centers_Window_On_Primary_Monitor_When_Offscreen()
    {
        var requested = new ScreenRect(4000, 3000, 1040, 720);
        var monitors = new[]
        {
            new DisplayMonitor("모니터 1", new ScreenRect(0, 0, 1920, 1080), true)
        };

        var resolved = WindowPlacementPolicy.ResolveVisibleBounds(requested, monitors);

        Assert.Equal(new ScreenRect(440, 180, 1040, 720), resolved);
    }

    [Fact]
    public void ResolveVisibleBounds_Uses_First_Monitor_When_Primary_Is_Not_Marked()
    {
        var requested = new ScreenRect(-3000, -2000, 1200, 620);
        var monitors = new[]
        {
            new DisplayMonitor("모니터 1", new ScreenRect(100, 50, 1600, 900), false)
        };

        var resolved = WindowPlacementPolicy.ResolveVisibleBounds(requested, monitors);

        Assert.Equal(new ScreenRect(300, 190, 1200, 620), resolved);
    }

    [Fact]
    public void ResolveVisibleBounds_Returns_Requested_When_Monitor_List_Is_Empty()
    {
        var requested = new ScreenRect(4000, 3000, 1040, 720);

        var resolved = WindowPlacementPolicy.ResolveVisibleBounds(requested, Array.Empty<DisplayMonitor>());

        Assert.Equal(requested, resolved);
    }
}
```

- [ ] **Step 2: 테스트 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter WindowPlacementPolicyTests
```

Expected: `WindowPlacementPolicy`가 없어서 컴파일 실패합니다.

- [ ] **Step 3: 위치 보정 정책 구현**

`src/EzShot.Core/Display/WindowPlacementPolicy.cs`를 생성합니다.

```csharp
using EzShot.Core.Capture;

namespace EzShot.Core.Display;

public static class WindowPlacementPolicy
{
    private const int MinimumVisiblePixels = 80;

    public static ScreenRect ResolveVisibleBounds(
        ScreenRect requestedWindowBounds,
        IReadOnlyList<DisplayMonitor> monitors)
    {
        if (requestedWindowBounds.Width <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedWindowBounds), "창 너비는 0보다 커야 합니다.");
        }

        if (requestedWindowBounds.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedWindowBounds), "창 높이는 0보다 커야 합니다.");
        }

        if (monitors.Count == 0 || HasMinimumVisibleArea(requestedWindowBounds, monitors))
        {
            return requestedWindowBounds;
        }

        var targetMonitor = monitors.FirstOrDefault(monitor => monitor.IsPrimary) ?? monitors[0];
        return CenterInside(requestedWindowBounds, targetMonitor.Bounds);
    }

    private static bool HasMinimumVisibleArea(ScreenRect windowBounds, IReadOnlyList<DisplayMonitor> monitors)
    {
        return monitors.Any(monitor =>
        {
            var intersectionWidth = GetIntersectionLength(
                windowBounds.X,
                windowBounds.X + windowBounds.Width,
                monitor.Bounds.X,
                monitor.Bounds.X + monitor.Bounds.Width);
            var intersectionHeight = GetIntersectionLength(
                windowBounds.Y,
                windowBounds.Y + windowBounds.Height,
                monitor.Bounds.Y,
                monitor.Bounds.Y + monitor.Bounds.Height);

            return intersectionWidth >= MinimumVisiblePixels && intersectionHeight >= MinimumVisiblePixels;
        });
    }

    private static int GetIntersectionLength(int firstStart, int firstEnd, int secondStart, int secondEnd)
    {
        return Math.Max(0, Math.Min(firstEnd, secondEnd) - Math.Max(firstStart, secondStart));
    }

    private static ScreenRect CenterInside(ScreenRect windowBounds, ScreenRect monitorBounds)
    {
        var x = monitorBounds.X + Math.Max(0, (monitorBounds.Width - windowBounds.Width) / 2);
        var y = monitorBounds.Y + Math.Max(0, (monitorBounds.Height - windowBounds.Height) / 2);

        return new ScreenRect(x, y, windowBounds.Width, windowBounds.Height);
    }
}
```

- [ ] **Step 4: 정책 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter WindowPlacementPolicyTests
```

Expected: 네 테스트가 모두 통과합니다.

- [ ] **Step 5: 커밋**

```powershell
git add src\EzShot.Core\Display\WindowPlacementPolicy.cs tests\EzShot.Core.Tests\Display\WindowPlacementPolicyTests.cs
git commit -m "feat: add safe window placement policy"
```

---

### Task 4: 기록창과 녹화 저장창에 위치 보정 적용

**Files:**
- Modify: `src/EzShot.App/Views/CaptureHistoryDialog.xaml.cs`
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

`tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`의 `CaptureHistoryDialog_Reopens_At_Last_Closed_Position`에 다음 검증을 추가합니다.

```csharp
Assert.Contains("WindowPlacementPolicy.ResolveVisibleBounds", code);
Assert.Contains("AppServices.DisplayMonitors.GetMonitors()", code);
Assert.Contains("MoveToResolvedLastClosedPosition", code);
```

`tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`의 `RecordingSaveDialog_Reopens_At_Last_Closed_Position`에 다음 검증을 추가합니다.

```csharp
Assert.Contains("WindowPlacementPolicy.ResolveVisibleBounds", code);
Assert.Contains("AppServices.DisplayMonitors.GetMonitors()", code);
Assert.Contains("MoveToResolvedLastClosedPosition", code);
```

- [ ] **Step 2: 테스트 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureHistoryDialog_Reopens_At_Last_Closed_Position|RecordingSaveDialog_Reopens_At_Last_Closed_Position"
```

Expected: 위치 보정 코드가 아직 없으므로 실패합니다.

- [ ] **Step 3: 기록창 위치 복원 보정**

`src/EzShot.App/Views/CaptureHistoryDialog.xaml.cs`에 `EzShot.Core.Capture`, `EzShot.Core.Display`, `EzShot.App.Services` using을 확인하고, `RestoreLastClosedPosition()`을 다음 구조로 바꿉니다.

```csharp
private void RestoreLastClosedPosition()
{
    if (_lastClosedPosition is null)
    {
        return;
    }

    MoveToResolvedLastClosedPosition(_lastClosedPosition.Value, InitialWindowSize);
}

private void MoveToResolvedLastClosedPosition(PointInt32 savedPosition, SizeInt32 windowSize)
{
    try
    {
        var requestedBounds = new ScreenRect(
            savedPosition.X,
            savedPosition.Y,
            windowSize.Width,
            windowSize.Height);
        var resolvedBounds = WindowPlacementPolicy.ResolveVisibleBounds(
            requestedBounds,
            AppServices.DisplayMonitors.GetMonitors());

        AppWindow.Move(new PointInt32(resolvedBounds.X, resolvedBounds.Y));
    }
    catch (InvalidOperationException)
    {
        AppWindow.Move(savedPosition);
    }
}
```

- [ ] **Step 4: 녹화 저장창 위치 복원 보정**

`src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`에도 같은 메서드 구조를 적용합니다.

```csharp
private void RestoreLastClosedPosition()
{
    if (_lastClosedPosition is null)
    {
        return;
    }

    MoveToResolvedLastClosedPosition(_lastClosedPosition.Value, InitialWindowSize);
}

private void MoveToResolvedLastClosedPosition(PointInt32 savedPosition, SizeInt32 windowSize)
{
    try
    {
        var requestedBounds = new ScreenRect(
            savedPosition.X,
            savedPosition.Y,
            windowSize.Width,
            windowSize.Height);
        var resolvedBounds = WindowPlacementPolicy.ResolveVisibleBounds(
            requestedBounds,
            AppServices.DisplayMonitors.GetMonitors());

        AppWindow.Move(new PointInt32(resolvedBounds.X, resolvedBounds.Y));
    }
    catch (InvalidOperationException)
    {
        AppWindow.Move(savedPosition);
    }
}
```

- [ ] **Step 5: 관련 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "WindowPlacementPolicyTests|CaptureHistoryDialog_Reopens_At_Last_Closed_Position|RecordingSaveDialog_Reopens_At_Last_Closed_Position"
```

Expected: 위치 보정 정책과 두 창의 연결 검증이 통과합니다.

- [ ] **Step 6: 커밋**

```powershell
git add src\EzShot.App\Views\CaptureHistoryDialog.xaml.cs src\EzShot.App\Views\RecordingSaveDialog.xaml.cs tests\EzShot.Core.Tests\App\CaptureHistoryDialogLayoutTests.cs tests\EzShot.Core.Tests\App\RecordingOverlayWindowVisualTests.cs
git commit -m "fix: keep independent dialogs on visible monitors"
```

---

### Task 5: Win32/DWM 호출 실패 처리 명확화

**Files:**
- Modify: `src/EzShot.App/Views/CaptureHistoryDialog.xaml.cs`
- Modify: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs`
- Modify: `tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`
- Modify: `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`

- [ ] **Step 1: 실패 테스트 작성**

`tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`의 `CaptureHistoryDialog_Keeps_Window_Above_Main_Page`에 다음 검증을 추가합니다.

```csharp
Assert.Contains("TrySetWindowTopmost", code);
Assert.Contains("Marshal.GetLastWin32Error()", code);
Assert.Contains("SetLastError = true", code);
```

`tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`의 `CaptureOverlayWindow_Suppresses_Dwm_Border_And_Corners`에 다음 검증을 추가합니다.

```csharp
Assert.Contains("TryApplyDwmVisualCleanup", code);
Assert.Contains("DWM 시각 정리는 실패해도 캡처 좌표에는 영향을 주지 않습니다.", code);
```

- [ ] **Step 2: 테스트 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureHistoryDialog_Keeps_Window_Above_Main_Page|CaptureOverlayWindow_Suppresses_Dwm_Border_And_Corners"
```

Expected: 새 helper 이름과 주석이 없으므로 실패합니다.

- [ ] **Step 3: 기록창 topmost 호출 결과 처리**

`src/EzShot.App/Views/CaptureHistoryDialog.xaml.cs`에서 `KeepWindowTopmost()`와 `ClearWindowTopmost()`를 다음 구조로 바꿉니다.

```csharp
private void KeepWindowTopmost()
{
    TrySetWindowTopmost(HwndTopmost);
}

private void ClearWindowTopmost()
{
    TrySetWindowTopmost(HwndNotopmost);
}

private void TrySetWindowTopmost(nint insertAfter)
{
    if (SetWindowPos(
        _hwnd,
        insertAfter,
        0,
        0,
        0,
        0,
        SwpNoMove | SwpNoSize | SwpNoActivate))
    {
        return;
    }

    var error = Marshal.GetLastWin32Error();
    throw new InvalidOperationException($"창 topmost 상태를 변경하지 못했습니다. Win32 오류: {error}.");
}
```

Topmost는 기록창이 메인창보다 위에 있어야 한다는 제품 요구와 직접 연결되어 있으므로 실패를 무시하지 않습니다.

- [ ] **Step 4: 캡처 오버레이 DWM 호출 의도 명확화**

`src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs`에서 `ApplyDwmVisualCleanup()` 이름을 `TryApplyDwmVisualCleanup()`으로 바꾸고 호출부도 함께 변경합니다.

```csharp
TryApplyDwmVisualCleanup();
```

메서드에는 다음 한국어 주석을 둡니다.

```csharp
private void TryApplyDwmVisualCleanup()
{
    // DWM 시각 정리는 실패해도 캡처 좌표에는 영향을 주지 않습니다.
    var noBorderColor = DwmColorNone;
    _ = DwmSetWindowAttribute(
        _hwnd,
        DwmWindowAttributeBorderColor,
        ref noBorderColor,
        Marshal.SizeOf<int>());

    var cornerPreference = DwmWindowCornerPreferenceDoNotRound;
    _ = DwmSetWindowAttribute(
        _hwnd,
        DwmWindowAttributeWindowCornerPreference,
        ref cornerPreference,
        Marshal.SizeOf<int>());
}
```

- [ ] **Step 5: 관련 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "CaptureHistoryDialog_Keeps_Window_Above_Main_Page|CaptureOverlayWindow_Suppresses_Dwm_Border_And_Corners"
```

Expected: 통과합니다.

- [ ] **Step 6: 커밋**

```powershell
git add src\EzShot.App\Views\CaptureHistoryDialog.xaml.cs src\EzShot.App\Overlays\CaptureOverlayWindow.xaml.cs tests\EzShot.Core.Tests\App\CaptureHistoryDialogLayoutTests.cs tests\EzShot.Core.Tests\App\CaptureOverlayWindowVisualTests.cs
git commit -m "fix: make window interop failure handling explicit"
```

---

### Task 6: 전체 검증

**Files:**
- Verify only.

- [ ] **Step 1: Core 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected: 모든 테스트가 통과합니다.

- [ ] **Step 2: Infrastructure 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

Expected: 모든 테스트가 통과합니다. Windows SDK 또는 AppData 접근 제한으로 실패하면 같은 명령을 권한 상승으로 다시 실행합니다.

- [ ] **Step 3: 앱 빌드 실행**

Run:

```powershell
dotnet build EzShot.sln --no-restore -p:OutputPath=C:\tmp\EzShotBuild\out\
```

Expected: 오류 0개로 빌드됩니다.

- [ ] **Step 4: 수동 시나리오 확인**

1. 메인창이 열린 상태에서 버튼으로 영역 녹화를 시작합니다.
2. `Esc`로 녹화를 중지합니다.
3. 저장창이 뜨기 전에 메인창이 기존 위치로 복귀하는지 확인합니다.
4. 단축키로 영역 녹화를 시작한 경우에는 기존 숨김 상태 정책이 유지되는지 확인합니다.
5. 캡처 기록창이 떠 있는 상태에서 단위영역 캡처와 단위영역 녹화를 각각 실행하고, 기록창이 캡처/녹화 영역에 끼어들지 않는지 확인합니다.
6. 기록창과 녹화 저장창을 보조 모니터에 둔 뒤 닫고, 모니터 구성을 바꾼 다음 다시 열어 화면 밖으로 사라지지 않는지 확인합니다.
7. 기록창에서 저장 버튼을 눌러 파일 탐색기가 앞에 뜨고, 탐색기를 닫으면 기록창 topmost가 복구되는지 확인합니다.

- [ ] **Step 5: 작업 상태 확인**

Run:

```powershell
git status --short
```

Expected: 의도한 변경만 남아 있습니다. 기존 미추적 항목인 `Backup/`, `UpgradeLog.htm`은 사용자가 별도로 요청하지 않는 한 커밋하지 않습니다.

---

## 리스크와 보완 기준

- 녹화 중지 후 메인창 복귀를 앞당기면 저장창과 메인창의 z-order가 달라질 수 있습니다. 저장창은 독립 topmost 창이므로 저장창이 뒤로 숨지 않는지 수동 확인이 필요합니다.
- 단위영역 선택 서비스에서 기록창 복원을 제거하면 호출자가 없는 미래 사용처에서는 기록창 복원이 자동으로 되지 않습니다. 이 서비스는 영역 선택만 담당한다는 원칙을 문서화하고, 새 호출자는 캡처/녹화 lifecycle에서 기록창을 직접 관리해야 합니다.
- 위치 보정은 현재 모니터의 전체 bounds 기준입니다. 작업 표시줄을 피하는 work-area 기준 보정은 별도 제품 요구가 있을 때 추가합니다.
- topmost 실패를 예외로 올리면 드문 Win32 실패에서 기록창 열기가 실패할 수 있습니다. 이 동작은 topmost가 제품 요구인 기록창에만 적용하고, DWM 시각 정리처럼 기능 결과에 영향이 없는 호출은 best-effort로 둡니다.

## Self-Review

- Spec coverage: 리뷰에서 나온 메인창 복귀 시점, 단위영역 기록창 책임 중복, 오프스크린 위치 복원, Win32/DWM 호출 처리, 테스트 보강을 모두 작업으로 분리했습니다.
- Placeholder scan: 빈 항목 없이 파일 경로, 테스트 이름, 수정 코드, 검증 명령을 명시했습니다.
- Type consistency: 새 정책은 기존 `ScreenRect`, `DisplayMonitor` 타입만 사용하므로 App과 Core 경계가 기존 구조와 맞습니다.
