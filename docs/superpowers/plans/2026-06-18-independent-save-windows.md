# Independent Save Windows Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 캡처 기록창과 녹화 저장창을 메인 창 크기에 종속되지 않는 독립 창으로 전환한다.

**Architecture:** 기존 `HistoryPage`와 녹화 저장 UI/선택 로직은 유지하되 루트 타입을 `ContentDialog`에서 `Window`로 바꾼다. 저장창은 `TaskCompletionSource`로 저장/취소 결과를 호출부에 반환하고, 기록창은 이미 열려 있으면 기존 창을 활성화한다.

**Tech Stack:** C#/.NET 8, WinUI 3, Windows App SDK, xUnit 문자열 기반 앱 구조 테스트

---

### Task 1: 회귀 테스트 작성

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/CaptureHistoryDialogLayoutTests.cs`
- Modify: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] `CaptureHistoryDialog` 루트가 `Window`이고 `AppWindow.Resize(new SizeInt32(1040, 720))`를 사용하는 테스트를 작성한다.
- [ ] `CapturePage`가 `XamlRoot`와 `ShowAsync` 없이 `OpenOrActivateAsync`를 호출하는 테스트를 작성한다.
- [ ] `RecordingSaveDialog` 루트가 `Window`이고 독립 크기 `1120x620`을 가지며, 저장/취소 버튼이 창 내부에 있는 테스트를 작성한다.
- [ ] `RecordingPage`가 `ShowAsync`와 `ContentDialogResult` 없이 `ShowSaveWindowAsync` 결과를 사용하는 테스트를 작성한다.

### Task 2: 캡처 기록창 독립 Window 전환

**Files:**
- Modify: `src/EzShot.App/Views/CaptureHistoryDialog.xaml`
- Modify: `src/EzShot.App/Views/CaptureHistoryDialog.xaml.cs`
- Modify: `src/EzShot.App/Views/CapturePage.xaml.cs`

- [ ] `CaptureHistoryDialog`를 `Window` 루트로 바꾸고 `HistoryPage` 호스팅을 유지한다.
- [ ] `Closed`에서 정적 인스턴스를 해제하고, 이미 열려 있으면 `Activate()`만 수행한다.
- [ ] `CapturePage.OpenHistoryDialogAsync()`가 메인 창 `XamlRoot`를 요구하지 않도록 수정한다.

### Task 3: 녹화 저장창 독립 Window 전환

**Files:**
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml`
- Modify: `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`

- [ ] `RecordingSaveDialog`를 `Window` 루트로 바꾸고 기존 옵션/미리보기 UI를 유지한다.
- [ ] 저장 위치 선택/취소 버튼을 창 내부에 추가하고, `TaskCompletionSource<bool>`로 결과를 반환한다.
- [ ] 창 종료 시 미리보기 생성 취소와 플레이어 정리를 유지한다.
- [ ] `RecordingPage.PrepareRecordingSaveAsync()`가 `ShowSaveWindowAsync()`를 await하도록 변경한다.

### Task 4: 검증

**Files:**
- Verify only.

- [ ] `dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj`를 실행한다.
- [ ] `dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj`를 실행한다.
- [ ] `dotnet build EzShot.sln -p:OutputPath=C:\tmp\EzShotBuild\out\`를 실행한다.
