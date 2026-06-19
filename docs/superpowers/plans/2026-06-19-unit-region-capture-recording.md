# 단위영역 캡처와 녹화 구현 계획

> **에이전트 작업자 필수 하위 스킬:** 이 계획을 구현할 때는 `superpowers:subagent-driven-development`를 우선 사용하고, 상황상 단일 세션 구현이 더 적합하면 `superpowers:executing-plans`를 사용한다. 각 단계는 체크박스(`- [ ]`)를 갱신하면서 진행한다.

**목표:** 알캡처의 단위영역 방식처럼 마우스 아래의 창, 패널, 버튼, 브라우저 영역 같은 UI 단위를 자동 감지하고, 사용자가 클릭하면 해당 사각형을 캡처하거나 녹화할 수 있게 한다.

**아키텍처:** 기존 드래그 기반 `AreaSelectionService`와 `CaptureOverlayWindow`는 유지한다. 단위영역은 UI Automation과 Win32 hit-test를 사용하는 별도 감지 서비스와, 마우스 이벤트를 가로채지 않는 pass-through 선택 오버레이로 분리한다. 캡처와 녹화 페이지는 공통 선택 서비스를 호출한 뒤 기존 `CaptureAndStoreAsync`와 `StartRecording` 흐름으로 연결한다.

**기술 스택:** WinUI 3, .NET 8, Windows UI Automation, Win32 User32/DWM interop, xUnit, FFmpeg 기존 녹화 파이프라인.

---

## 참고 기준

- Microsoft `IUIAutomation::ElementFromPoint`: <https://learn.microsoft.com/en-us/windows/win32/api/uiautomationclient/nf-uiautomationclient-iuiautomation-elementfrompoint>
- Microsoft `WindowFromPoint`: <https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-windowfrompoint>
- Microsoft `GetAncestor`: <https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getancestor>
- Microsoft `GetWindowRect`: <https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getwindowrect>

`ElementFromPoint`는 마우스 아래 접근성 요소의 경계를 얻는 1순위 후보로 사용한다. 요소가 사라진 경우 `UIA_E_ELEMENTNOTAVAILABLE`이 발생할 수 있으므로 실패를 정상적인 미검출 상태로 처리한다.

`WindowFromPoint`는 UI Automation으로 의미 있는 요소를 얻지 못했을 때의 2순위 후보로 사용한다. `GetAncestor(GA_ROOT)`로 최상위 창 후보를 얻고, 실제 표시 경계는 DWM 확장 프레임 경계를 우선 사용한다. `GetWindowRect`는 Microsoft 문서상 보이지 않는 resize border를 포함할 수 있으므로 fallback으로만 둔다.

---

## 사용자 경험

- 캡처 화면에 `단위영역 캡처` 버튼을 추가한다.
- 녹화 화면에 `단위영역 녹화` 버튼을 추가한다.
- 버튼을 누르면 EzShot 메인 창과 열린 캡처 기록 창을 숨긴다.
- 화면 전체에 연한 안내 오버레이가 뜨되, 실제 hit-test는 아래 앱을 대상으로 한다.
- 마우스를 움직이면 현재 감지된 UI 단위를 사각형 외곽선으로 표시한다.
- 왼쪽 클릭으로 현재 단위를 확정한다.
- `Esc`를 누르면 선택을 취소하고 원래 창 상태로 돌아간다.
- 단위영역 녹화는 선택 시점의 사각형을 고정해서 녹화한다. 대상 창이 이동하거나 크기가 바뀌어도 v1에서는 따라가지 않는다.
- 녹화가 시작되면 기존 영역 녹화처럼 빨간 녹화 사각형을 표시하고, `Esc`로 중지한다.
- 캡처 결과는 기존 캡처와 동일하게 클립보드에 복사하고 기록 창에 추가한다.

---

## 비범위

- 움직이는 창을 추적하면서 녹화 영역을 실시간으로 따라가는 기능은 이번 범위에 넣지 않는다.
- 웹페이지 DOM 요소를 브라우저 내부 API로 직접 분석하지 않는다.
- 앱별 플러그인 방식의 특수 감지는 구현하지 않는다.
- OCR이나 이미지 분할 기반 영역 추론은 구현하지 않는다.

---

## 구현 대상 파일

- Create: `src/EzShot.Core/Capture/UnitRegionCandidate.cs`
- Create: `src/EzShot.App/Services/UnitRegionDetectionService.cs`
- Create: `src/EzShot.App/Services/UnitRegionSelectionService.cs`
- Create: `src/EzShot.App/Overlays/UnitRegionSelectionWindow.xaml`
- Create: `src/EzShot.App/Overlays/UnitRegionSelectionWindow.xaml.cs`
- Modify: `src/EzShot.App/Views/CapturePage.xaml`
- Modify: `src/EzShot.App/Views/CapturePage.xaml.cs`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Modify: `src/EzShot.Core/Settings/AppSettings.cs`
- Modify: `src/EzShot.App/AppCommandKind.cs`
- Modify: `src/EzShot.App/Services/HotkeyRegistrationManager.cs`
- Modify: `src/EzShot.App/Views/SettingsPage.xaml`
- Modify: `src/EzShot.App/Views/SettingsPage.xaml.cs`
- Modify: `src/EzShot.Infrastructure/Settings/JsonSettingsStore.cs`
- Test: `tests/EzShot.Core.Tests/Capture/UnitRegionCandidateTests.cs`
- Test: `tests/EzShot.Core.Tests/App/UnitRegionSelectionWindowVisualTests.cs`
- Test: `tests/EzShot.Core.Tests/App/CapturePageVisualTests.cs`
- Test: `tests/EzShot.Core.Tests/App/RecordingPageVisualTests.cs`
- Test: `tests/EzShot.Core.Tests/Settings/HotkeyGestureTests.cs`
- Test: `tests/EzShot.Infrastructure.Tests/Settings/JsonSettingsStoreTests.cs`

---

## Task 1: 단위영역 후보 모델 추가

- [ ] `UnitRegionCandidate` 모델 테스트를 먼저 작성한다.

테스트 요구사항:

- 유효한 후보는 1픽셀보다 큰 양수 크기의 `ScreenRect`를 가진다.
- 후보는 감지 원본을 `AutomationElement`, `Window`, `Fallback` 중 하나로 표현한다.
- 화면 밖으로 일부 벗어난 후보는 가상 화면 경계로 보정할 수 있다.
- 보정 후 너비나 높이가 0이면 후보를 버린다.

- [ ] `src/EzShot.Core/Capture/UnitRegionCandidate.cs`를 추가한다.

모델 방향:

```csharp
namespace EzShot.Core.Capture;

public enum UnitRegionSource
{
    AutomationElement,
    Window,
    Fallback
}

public sealed record UnitRegionCandidate(
    ScreenRect Bounds,
    UnitRegionSource Source,
    string? Name);
```

- [ ] `UnitRegionCandidate` 또는 전용 helper에 후보 정규화 함수를 둔다.

정규화 규칙:

- `ScreenRect`는 현재 가상 화면 범위와 교집합을 취한다.
- 너무 작은 후보는 선택하지 않는다.
- 이름은 UI 표시용이며 기능 판단에 사용하지 않는다.

검증 명령:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter UnitRegionCandidateTests
```

예상 결과: 단위영역 후보 모델 테스트가 통과한다.

---

## Task 2: UI Automation 기반 감지 서비스 작성

- [ ] `UnitRegionDetectionService`의 순수 로직을 테스트 가능한 구조로 설계한다.

테스트 가능하게 분리할 인터페이스:

- 현재 마우스 위치 조회
- UI Automation element 조회
- Win32 window 조회
- DWM visible bounds 조회
- 가상 화면 경계 조회

- [ ] UI Automation 1순위 감지를 구현한다.

동작:

1. 현재 마우스 좌표를 가져온다.
2. `IUIAutomation.ElementFromPoint`로 아래 요소를 조회한다.
3. 요소의 bounding rectangle을 `ScreenRect`로 변환한다.
4. 너무 작거나 화면 밖인 후보를 정규화한다.
5. 성공하면 `AutomationElement` 후보를 반환한다.

예외 처리:

- 요소가 사라져 발생하는 UIA 관련 예외는 `null` 후보로 처리한다.
- COM 예외를 전체 앱 종료로 전파하지 않는다.
- 디버그 로그를 남기지 않는다.

- [ ] Win32 fallback 감지를 구현한다.

동작:

1. `WindowFromPoint`로 마우스 아래 HWND를 얻는다.
2. `GetAncestor(GA_ROOT)`로 최상위 창 후보를 얻는다.
3. `DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS)`를 우선 사용해 실제 보이는 경계를 얻는다.
4. 실패 시 `GetWindowRect`를 fallback으로 사용한다.
5. EzShot 자체 overlay나 main window 후보는 제외한다.

- [ ] 후보 필터링 규칙을 구현한다.

필터링 기준:

- 전체 가상 화면 전체와 거의 같은 후보는 fallback 우선순위를 낮춘다.
- 너비나 높이가 너무 작은 후보는 제외한다.
- invisible, disabled, zero-sized HWND는 제외한다.
- 현재 EzShot 프로세스의 선택 오버레이 HWND는 제외한다.

검증 명령:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter UnitRegionCandidateTests
dotnet build EzShot.sln -p:OutputPath=C:\tmp\EzShotBuild\out\
```

예상 결과: 순수 모델 테스트와 전체 빌드가 통과한다.

---

## Task 3: Pass-through 단위영역 선택 오버레이 추가

- [ ] `UnitRegionSelectionWindowVisualTests`를 먼저 작성한다.

테스트 요구사항:

- 새 오버레이는 기존 `CaptureOverlayWindow`와 다른 클래스로 존재한다.
- 선택 오버레이는 native title bar를 보이지 않게 한다.
- 선택 오버레이는 마우스 hit-test를 아래 창으로 통과시키는 Win32 확장 스타일을 적용한다.
- 선택 외곽선은 감지 후보의 bounds만 표시한다.
- `Esc` 취소 경로가 존재한다.

- [ ] `UnitRegionSelectionWindow.xaml`을 추가한다.

UI 구성:

- 전체 가상 화면을 덮는 투명 창.
- 현재 후보 영역만 외곽선으로 표시.
- 선택 모드 외곽선은 캡처/선택 계열의 파란색 또는 청록색을 사용한다.
- 녹화 중 빨간 사각형은 기존 `RecordingOverlayWindow`가 담당하므로 여기서는 사용하지 않는다.

- [ ] `UnitRegionSelectionWindow.xaml.cs`를 추가한다.

중요 구현:

- `WS_EX_LAYERED`
- `WS_EX_TRANSPARENT`
- `WS_EX_TOOLWINDOW`
- `WS_EX_NOACTIVATE`
- 가상 화면 전체 좌표에 맞춘 window 위치 설정
- `SetWindowPos`로 topmost 유지
- 필요 시 low-level mouse hook으로 mouse move와 left click을 관찰
- keyboard hook 또는 window key event로 `Esc` 취소 처리

주의:

- 이 오버레이가 hit-test를 가로채면 `ElementFromPoint`와 `WindowFromPoint`가 오버레이 자신을 반환하므로 실패한다.
- 기존 직접 지정 오버레이는 드래그 입력을 받아야 하므로 pass-through로 바꾸면 안 된다.

검증 명령:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter UnitRegionSelectionWindowVisualTests
dotnet build EzShot.sln -p:OutputPath=C:\tmp\EzShotBuild\out\
```

예상 결과: 새 선택 오버레이의 구조 테스트와 빌드가 통과한다.

---

## Task 4: 단위영역 선택 서비스 연결

- [ ] `UnitRegionSelectionService`를 추가한다.

책임:

- 메인 창과 캡처 기록 창 숨김.
- DWM 안정화 대기 흐름 재사용.
- `UnitRegionSelectionWindow` 표시.
- 마우스 이동마다 `UnitRegionDetectionService` 호출.
- 후보 변경 시 overlay 사각형 갱신.
- 클릭 확정 시 `UnitRegionCandidate` 반환.
- `Esc` 취소 시 `null` 반환.
- 종료 시 hook 해제와 overlay 닫기 보장.

- [ ] 기존 `AreaSelectionService.HideMainWindowForAreaSelectionAsync`의 안정화 대기 정책을 재사용한다.

현재 영역 선택에서 잔상 방지를 위해 사용 중인 숨김, `DwmFlush`, 150ms 대기, 재호출 흐름을 단위영역 선택에도 동일하게 적용한다. 단, 직접 지정 오버레이와 달리 snapshot 이미지를 띄우지 않고 실제 화면 위에 pass-through 외곽선을 그린다.

- [ ] 취소와 예외 정리를 보장한다.

정리 규칙:

- 선택 취소는 앱 오류로 처리하지 않는다.
- hook은 항상 해제한다.
- overlay는 항상 닫는다.
- 숨긴 창은 기존 정책에 맞춰 복구한다.

검증 명령:

```powershell
dotnet build EzShot.sln -p:OutputPath=C:\tmp\EzShotBuild\out\
```

예상 결과: 전체 빌드가 통과한다.

---

## Task 5: 캡처 페이지에 단위영역 캡처 추가

- [ ] `CapturePage` 시각 구조 테스트를 먼저 갱신한다.

테스트 요구사항:

- 캡처 페이지에 `단위영역 캡처` 버튼이 존재한다.
- 버튼 크기는 기존 캡처 버튼과 동일한 스타일을 사용한다.
- `SetButtonsEnabled`가 단위영역 캡처 버튼까지 제어한다.

- [ ] `CapturePage.xaml`에 버튼을 추가한다.

배치 원칙:

- `직접 지정`, `영역 캡처`, `전체 화면 캡처`, `선택 모니터 캡처`와 동일한 버튼 그룹에 둔다.
- 별도 모니터 버튼을 늘리지 않는 기존 UI 원칙을 유지한다.

- [ ] `CapturePage.xaml.cs`에 `ExecuteUnitRegionCaptureAsync`를 추가한다.

흐름:

1. 버튼 비활성화.
2. `UnitRegionSelectionService.SelectAsync()` 호출.
3. 후보가 없으면 취소 처리.
4. 후보가 있으면 `CaptureAndStoreAsync("단위영역 캡처", candidate.Bounds)` 호출.
5. 캡처 후 기록 창 열기 정책은 기존 캡처 흐름과 동일하게 유지.

- [ ] 캡처 기록에서 표시되는 모드 이름을 `단위영역 캡처`로 저장한다.

검증 명령:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter CapturePageVisualTests
dotnet build EzShot.sln -p:OutputPath=C:\tmp\EzShotBuild\out\
```

예상 결과: 캡처 페이지 테스트와 전체 빌드가 통과한다.

---

## Task 6: 녹화 페이지에 단위영역 녹화 추가

- [ ] `RecordingPage` 시각 구조 테스트를 먼저 갱신한다.

테스트 요구사항:

- 녹화 페이지에 `단위영역 녹화` 버튼이 존재한다.
- 버튼 크기는 기존 녹화 버튼과 동일한 스타일을 사용한다.
- `SetRecordingButtonsEnabled`가 단위영역 녹화 버튼까지 제어한다.

- [ ] `RecordingPage.xaml`에 버튼을 추가한다.

배치 원칙:

- `영역 녹화`, `전체 화면 녹화`, `선택 모니터 녹화`와 같은 실행 버튼 그룹에 둔다.
- 녹화 중지 버튼은 기존 요구대로 추가하지 않는다.

- [ ] `RecordingPage.xaml.cs`에 `StartUnitRegionRecordingAsync`를 추가한다.

흐름:

1. FFmpeg 사용 가능 여부를 기존 녹화와 동일하게 확인한다.
2. `UnitRegionSelectionService.SelectAsync()` 호출.
3. 후보가 없으면 취소 처리.
4. 후보가 있으면 `StartRecording(candidate.Bounds, "단위영역 녹화")` 호출.
5. 녹화 시작 후 기존 `RecordingOverlayWindow`가 빨간 녹화 사각형을 표시한다.

- [ ] 대상이 녹화 중 이동하더라도 선택 당시 좌표를 유지한다.

사용자에게 혼동을 줄 수 있으므로 v1에서는 설정명이나 안내 문구에 “선택한 영역 기준” 의미가 드러나야 한다. 단, 불필요한 긴 설명 문구는 화면에 추가하지 않는다.

검증 명령:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter RecordingPageVisualTests
dotnet build EzShot.sln -p:OutputPath=C:\tmp\EzShotBuild\out\
```

예상 결과: 녹화 페이지 테스트와 전체 빌드가 통과한다.

---

## Task 7: 단축키 설정에 단위영역 항목 추가

- [ ] 설정 저장 모델 테스트를 먼저 갱신한다.

테스트 요구사항:

- `AppSettings`에 `UnitRegionCaptureHotkey`와 `UnitRegionRecordingHotkey`가 추가된다.
- 기본값은 `없음`이다.
- 기존 설정 파일에 새 값이 없어도 정상 로드된다.
- 단축키 중복 검사에 새 항목이 포함된다.

- [ ] `AppCommandKind`에 새 명령을 추가한다.

추가 항목:

- `UnitRegionCapture`
- `UnitRegionRecording`

- [ ] `HotkeyRegistrationManager`에 새 명령 등록을 추가한다.

동작:

- 사용자가 지정한 경우에만 전역 단축키로 등록한다.
- OS나 다른 앱이 이미 사용 중이면 기존 단축키 실패 흐름을 따른다.

- [ ] `MainWindow` 단축키 라우팅에 새 명령을 연결한다.

라우팅:

- `UnitRegionCapture` -> `CapturePage.ExecuteUnitRegionCaptureAsync`
- `UnitRegionRecording` -> `RecordingPage.StartUnitRegionRecordingAsync`

- [ ] `SettingsPage`에 새 단축키 입력 행을 추가한다.

표시명:

- `단위영역 캡처`
- `단위영역 녹화`

검증 명령:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter HotkeyGestureTests
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj --filter JsonSettingsStoreTests
dotnet build EzShot.sln -p:OutputPath=C:\tmp\EzShotBuild\out\
```

예상 결과: 설정 모델, 저장소, 전체 빌드가 통과한다.

---

## Task 8: 수동 검증

- [ ] 앱을 실행한다.

```powershell
dotnet run --project src\EzShot.App\EzShot.App.csproj
```

- [ ] 캡처 페이지에서 `단위영역 캡처`를 누른다.
- [ ] Chrome 탭 영역, 탐색기 파일 항목, Visual Studio Code 패널, 일반 버튼 위에서 사각형이 바뀌는지 확인한다.
- [ ] 클릭한 단위가 캡처되고 클립보드에 복사되는지 확인한다.
- [ ] 캡처 기록 창에 `단위영역 캡처` 항목과 최근 이미지가 표시되는지 확인한다.
- [ ] 선택 중 `Esc`를 누르면 캡처가 취소되고 앱이 종료되지 않는지 확인한다.
- [ ] 녹화 페이지에서 `단위영역 녹화`를 누른다.
- [ ] 단위를 클릭하면 녹화가 시작되고 빨간 녹화 사각형이 유지되는지 확인한다.
- [ ] 녹화 중 `Esc`를 누르면 녹화가 중지되고 저장 창이 뜨는지 확인한다.
- [ ] MP4 저장 후 저장 폴더가 자동으로 열리는지 확인한다.
- [ ] GIF 저장 후 저장 진행 창과 저장 폴더 자동 열림이 정상인지 확인한다.
- [ ] 다중 모니터와 서로 다른 DPI 배율에서 감지 사각형과 결과물이 어긋나지 않는지 확인한다.

---

## 리스크와 대응

- UI Automation은 앱마다 반환하는 요소 크기가 다르다. 너무 작은 요소가 계속 잡히면 부모 요소 승격 규칙을 추가한다.
- 투명 오버레이가 hit-test를 가로채면 모든 감지가 overlay 자신을 반환한다. 단위영역 선택 오버레이는 반드시 pass-through 확장 스타일과 별도 mouse hook 구조를 사용한다.
- `GetWindowRect`는 보이지 않는 resize border를 포함할 수 있다. DWM visible bounds를 우선 사용하고, 실패 시에만 fallback으로 둔다.
- 브라우저 내부 콘텐츠는 UI Automation tree가 세분화되지 않을 수 있다. 이 경우 탭, 주소창, 브라우저 viewport 같은 접근 가능한 단위까지를 v1 목표로 한다.
- 녹화 중 대상 창 이동 추적은 이번 범위가 아니다. 선택 당시 사각형을 기준으로 녹화한다고 구현과 테스트에 명확히 고정한다.

---

## 완료 기준

- 단위영역 캡처 버튼이 동작한다.
- 단위영역 녹화 버튼이 동작한다.
- 단위영역 선택 중 EzShot 창 잔상이 남지 않는다.
- 단위영역 선택 오버레이가 hit-test를 가로채지 않는다.
- 캡처 결과가 클립보드와 기록 창에 정상 반영된다.
- 녹화 결과가 기존 저장 미리보기와 저장 진행 흐름에 정상 연결된다.
- 새 단축키 항목은 기본값 `없음`이며 사용자가 설정하면 전역 단축키로 동작한다.
- `dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj` 통과.
- `dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj` 통과.
- `dotnet build EzShot.sln -p:OutputPath=C:\tmp\EzShotBuild\out\` 통과.
