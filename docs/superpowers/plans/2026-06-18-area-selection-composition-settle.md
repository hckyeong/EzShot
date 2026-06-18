# 영역 선택 합성 안정화 계획

> **작업 지침:** 이 계획은 테스트를 먼저 추가하고, 실패를 확인한 뒤 구현을 수정하는 순서로 진행한다.

**목표:** 영역 캡처와 영역 녹화의 선택 오버레이가 생성될 때 EzShot 메인 창 잔상이 스냅샷 배경에 포함되는 문제를 줄인다. 메인 창 숨김이 완료된 뒤 DWM 합성 큐가 안정화된 상태에서만 `CaptureOverlayWindow`를 생성한다.

**아키텍처:** `AreaSelectionService`가 선택 오버레이 생성 전 전처리를 단일 책임으로 가진다. 순서는 `AppWindow.Hide()` 호출, Win32 `IsWindowVisible` 기반 숨김 완료 확인, `DwmFlush()` 성공 확인, 짧은 합성 안정화 대기, 두 번째 `DwmFlush()` 성공 확인, `CaptureOverlayWindow` 생성이다. `CaptureOverlayWindow`의 스냅샷 기반 렌더링 구조와 `RecordingOverlayWindow`의 녹화 테두리 구조는 변경하지 않는다.

**기술 스택:** C#/.NET 8, WinUI 3, Windows App SDK, Win32 `IsWindowVisible`, DWM `DwmFlush`, xUnit 문자열 회귀 테스트

---

## 원인

현재 `AreaSelectionService`는 메인 창 숨김 상태를 기다린 뒤 `DwmFlush()`를 호출하지만 반환값을 무시한다. `DwmFlush()`가 실패하거나, 숨김 상태 비트는 내려갔지만 데스크톱 합성 결과가 아직 다음 프레임에 반영되기 전이면 `CaptureOverlayWindow` 생성자에서 찍는 전체 화면 스냅샷에 메인 창의 마지막 프레임이 포함될 수 있다.

Microsoft 문서 기준으로 `DwmFlush()`는 성공 시 `S_OK`를 반환하고 실패 시 `HRESULT` 오류 코드를 반환한다. 따라서 반환값을 검증하지 않는 것은 현재 구조에서 실패를 조용히 통과시키는 문제다.

## 범위

- Modify: `tests/EzShot.Core.Tests/App/CaptureOverlayWindowVisualTests.cs`
- Modify: `src/EzShot.App/Services/AreaSelectionService.cs`
- Keep: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml`
- Keep: `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs`
- Keep: `src/EzShot.App/Overlays/RecordingOverlayWindow.xaml`
- Keep: `src/EzShot.App/Overlays/RecordingOverlayWindow.xaml.cs`

## Task 1: 합성 안정화 요구사항을 테스트로 고정

- [x] `AreaSelectionService_Hides_Main_Window_Before_Creating_Overlay`가 숨김 처리 이후 `WaitForDesktopCompositionToSettleAsync()`를 호출하고, 그 뒤에 `CaptureOverlayWindow`를 생성하는 순서를 검증하도록 변경한다.
- [x] `AreaSelectionService_Checks_DwmFlush_Result_Before_Overlay_Creation` 테스트를 추가해 `DwmFlush()` 반환값 검사, 실패 시 예외, 짧은 안정화 대기, 두 번의 flush 순서를 검증한다.
- [x] 기존 `AreaSelectionService_Does_Not_Depend_On_Fixed_Snapshot_Delay`는 `120ms` 고정 지연에 의존하지 않는다는 검증을 유지한다.

## Task 2: 선택 서비스의 합성 안정화 구현

- [x] `CompositionSettleDelayMilliseconds = 100` 상수를 추가한다.
- [x] `HideMainWindowForAreaSelectionAsync()`에서 `WaitForWindowToBecomeHiddenAsync()` 이후 `WaitForDesktopCompositionToSettleAsync()`를 호출한다.
- [x] `WaitForDesktopCompositionToSettleAsync()`는 `FlushDesktopComposition()`, `Task.Delay(CompositionSettleDelayMilliseconds)`, `FlushDesktopComposition()` 순서로 실행한다.
- [x] `FlushDesktopComposition()`는 `DwmFlush()` 반환값이 `0`이 아니면 `InvalidOperationException`을 던진다.

## Task 3: 검증

- [x] 추가한 테스트가 구현 전 실패하는지 확인한다.
- [x] 구현 후 `CaptureOverlayWindowVisualTests`를 통과시킨다.
- [x] `CaptureOverlayWindowVisualTests|RecordingOverlayWindowVisualTests` 필터 테스트를 통과시킨다.
- [x] 전체 `EzShot.Core.Tests`를 통과시킨다.
- [x] 솔루션 빌드를 통과시킨다.

## 수동 확인 항목

1. `녹화` 탭에서 `영역 녹화`를 누른다.
2. 영역 선택 오버레이가 뜬 직후 메인 창의 글자나 버튼 잔상이 스냅샷 배경에 남지 않는지 확인한다.
3. 선택 영역 안은 실제 화면 스냅샷이 보이고, 바깥쪽은 기존 흰색 반투명 마스크로 보이는지 확인한다.
4. `캡처` 탭의 `직접 지정`도 같은 선택 오버레이 흐름으로 정상 동작하는지 확인한다.
