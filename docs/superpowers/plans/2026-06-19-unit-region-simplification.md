# 단위영역 단순화 구현 계획

> **에이전트 작업자 필수 하위 스킬:** 이 계획을 구현할 때는 `superpowers:subagent-driven-development`를 우선 사용하고, 상황상 단일 세션 구현이 더 적합하면 `superpowers:executing-plans`를 사용한다. 각 단계는 체크박스(`- [x]`)를 갱신하면서 진행한다.

**목표:** 단위영역 선택을 UI Automation 정밀 요소 감지에서 Win32 HWND 기반 창/큰 패널 감지로 단순화한다.

**아키텍처:** 기존 `UnitRegionSelectionWindow`와 캡처/녹화 연결은 유지하고, `UnitRegionDetectionService`의 감지 우선순위를 Win32 API 중심으로 바꾼다. Core의 `UnitRegionCandidate` 보정은 그대로 사용하고, 앱 쪽에서 너무 작은 HWND 후보는 root 창 후보로 승격한다.

**기술 스택:** C# 12, .NET 8, WinUI 3, Win32 User32/DWM interop, xUnit 문자열 기반 앱 구조 테스트.

---

## 파일 구조

- Modify: `src/EzShot.App/Services/UnitRegionDetectionService.cs`
  - UI Automation 호출을 제거하고 Win32 HWND 후보만 반환한다.
- Modify: `src/EzShot.App/Overlays/UnitRegionSelectionWindow.xaml.cs`
  - 후보가 없을 때 왼쪽 클릭으로 선택창이 닫히지 않게 한다.
- Modify: `tests/EzShot.Core.Tests/App/UnitRegionSelectionWindowVisualTests.cs`
  - UI Automation 제거, Win32 기반 탐지, 후보 없음 클릭 무시 동작을 테스트한다.

---

### Task 1: UI Automation 제거 요구 테스트

- [x] **Step 1: 실패 테스트 작성**

`tests/EzShot.Core.Tests/App/UnitRegionSelectionWindowVisualTests.cs`의 단위영역 감지 테스트를 Win32 전용 요구로 바꿨다.

```csharp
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
    Assert.Contains("GetWindowRect", code);
    Assert.Contains("UnitRegionSource.Window", code);
    Assert.Contains("UnitRegionSource.Fallback", code);
}
```

- [x] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter UnitRegionDetectionService_Uses_Win32_Hwnd_Detection_Without_Uia
```

Expected: 기존 `AutomationElement`와 `ElementFromPoint`가 남아 있어 실패한다.

- [x] **Step 3: Win32 감지 서비스로 단순화**

`UnitRegionDetectionService`에서 `System.Windows.Automation` using과 `TryDetectAutomationElementFromPoint`를 제거했다. `DetectAtCursor()`는 `TryDetectWindow(point, virtualScreenBounds)`만 호출한다.

추가 동작:

- 마우스 아래 HWND를 먼저 후보로 시도한다.
- 자식 HWND 후보가 너무 작거나 유효하지 않으면 `GetAncestor(GA_ROOT)`로 얻은 root HWND를 fallback 후보로 시도한다.
- 자식 후보는 `UnitRegionSource.Window`, root fallback은 `UnitRegionSource.Fallback`으로 반환한다.

- [x] **Step 4: 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter UnitRegionDetectionService_Uses_Win32_Hwnd_Detection_Without_Uia
```

Expected: 테스트가 통과한다.

---

### Task 2: 후보 없음 클릭 동작 안정화

- [x] **Step 1: 실패 테스트 작성**

`tests/EzShot.Core.Tests/App/UnitRegionSelectionWindowVisualTests.cs`에 다음 테스트를 추가했다.

```csharp
[Fact]
public void UnitRegionSelectionWindow_Ignores_Left_Click_When_No_Candidate_Is_Selected()
{
    var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
    var completeMethod = ExtractMethod(code, "private bool TryCompleteSelection()");
    var mouseHookMethod = ExtractMethod(code, "private nint MouseHookCallback");

    Assert.Contains("if (_currentCandidate is null)", completeMethod);
    Assert.Contains("return false;", completeMethod);
    Assert.Contains("if (TryCompleteSelection())", mouseHookMethod);
}
```

- [x] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter UnitRegionSelectionWindow_Ignores_Left_Click_When_No_Candidate_Is_Selected
```

Expected: 기존 `CompleteSelection()`이 후보 null도 완료 처리하므로 실패한다.

- [x] **Step 3: 선택 완료 메서드 변경**

`CompleteSelection()`을 `TryCompleteSelection()`으로 바꿨다.

```csharp
private bool TryCompleteSelection()
{
    if (_currentCandidate is null)
    {
        return false;
    }

    _completion.TrySetResult(_currentCandidate);
    Close();
    return true;
}
```

`MouseHookCallback`은 왼쪽 클릭 때 성공한 경우만 입력을 소비한다.

```csharp
else if (wParam == WmLbuttonDown)
{
    if (TryCompleteSelection())
    {
        return 1;
    }
}
```

- [x] **Step 4: 테스트 통과 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "UnitRegionSelectionWindow_Ignores_Left_Click_When_No_Candidate_Is_Selected|UnitRegionSelectionWindowVisualTests"
```

Expected: 단위영역 선택창 구조 테스트가 통과한다.

---

### Task 3: 전체 검증

- [x] **Step 1: Core 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
```

Expected: 모든 Core 테스트가 통과한다.

- [x] **Step 2: Infrastructure 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

Expected: 모든 Infrastructure 테스트가 통과한다. 샌드박스 권한 문제로 실패해 같은 명령을 권한 상승으로 다시 실행했다.

- [x] **Step 3: 솔루션 빌드 실행**

Run:

```powershell
dotnet build EzShot.sln --no-restore -p:OutputPath=C:\tmp\EzShotBuild\out\
```

Expected: 오류 0개로 빌드된다. 샌드박스 권한 문제로 실패해 같은 명령을 권한 상승으로 다시 실행했다.

- [x] **Step 4: 상태 확인**

Run:

```powershell
git status --short
```

Expected: 단위영역 단순화 관련 파일과 이전 작업에서 의도한 변경만 남는다. `Backup/`, `UpgradeLog.htm`는 커밋하지 않는다.

## Self-Review

- Spec coverage: UI Automation 기본 흐름 제거, Win32 HWND 기반 후보, 너무 작은 후보 제외, EzShot 프로세스 제외, 후보 없음 클릭 무시를 모두 포함했다.
- Placeholder scan: 미정 항목 없이 파일 경로, 테스트 이름, 구현 방향, 검증 명령을 명시했다.
- Type consistency: 기존 `UnitRegionCandidate`, `UnitRegionSource`, `ScreenRect` 타입을 그대로 사용했다.
