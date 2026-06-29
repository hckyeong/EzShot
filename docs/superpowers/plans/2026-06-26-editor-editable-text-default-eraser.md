# 편집기 기본 획 지우개 및 텍스트 즉시 커밋 롤백 계획

> **에이전트 작업 지침:** 이 계획을 실행할 때는 `superpowers:executing-plans` 흐름에 따라 단계별 체크리스트로 진행한다.

**목표:** 이미지 편집 창의 기본 도구는 획 지우개로 유지하고, 텍스트 도구는 기존처럼 입력 완료 시 즉시 `ImageEditDocument`에 텍스트 작업으로 커밋한다.

**아키텍처:** 텍스트 입력은 단일 `InlineTextBox`로 받고, Enter, 포커스 이탈, 저장, 복사, 렌더링 직전에 `CommitInlineTextEdit()`을 통해 `ImageEditOperation.Text`로 픽셀화 대상 문서에 반영한다. 저장 또는 복사 시점까지 편집 가능한 텍스트 박스 오버레이를 유지하는 구현은 사용자 요청으로 롤백했다.

**기술 스택:** C#/.NET 8, WinUI 3 `TextBox`/`Canvas`, 기존 `ImageEditDocument`, xUnit 정적 구조 테스트.

---

## 파일 구조

- 수정: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`
  - 기본 도구, 기존 `InlineTextBox` 즉시 커밋 계약, 텍스트 단축키 처리를 테스트한다.
- 수정: `src/EzShot.App/Views/ImageEditorWindow.xaml`
  - 지우개 선택 UI의 초기 선택을 획 지우개로 맞춘다.
- 수정: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
  - 기본 도구 상수는 유지하고, 텍스트 오버레이 목록과 렌더용 임시 문서 생성을 제거한다.

---

## Task 1: 기본 도구를 획 지우개로 변경

- [x] 실패 테스트 작성
  - `DefaultEditTool`이 `ImageEditTool.StrokeEraser`인지 검증한다.
  - 생성자, 초기화, 복원, Escape 도구 복귀가 `DefaultEditTool`을 쓰는지 검증한다.
  - `EraserToolSelector`의 `SelectedIndex`가 획 지우개 항목인지 검증한다.

- [x] 구현
  - `DefaultEditTool` 상수를 추가한다.
  - `_currentTool` 초기값과 기본 복귀 경로를 `DefaultEditTool`로 통일한다.
  - XAML의 `EraserToolSelector` 초기 선택을 획 지우개로 바꾼다.

- [x] 검증
  - 관련 테스트 통과.

## Task 2: 편집 가능한 텍스트 오버레이 구현 롤백

- [x] 실패 테스트 작성
  - `InlineTextBox_KeyDown`이 텍스트 단축키를 직접 처리하는지 검증한다.
  - `CommitInlineTextEdit()`가 `_document.AddOperation(ImageEditOperation.CreateText...)`를 호출하는지 검증한다.
  - 저장, 복사, 렌더링 경로가 `CommitInlineTextEdit()` 후 기존 `_document`를 렌더링하는지 검증한다.
  - `EditableTextOverlay`와 `CreateRenderDocumentWithEditableTextOverlays()`가 남아 있지 않은지 검증한다.

- [x] 구현
  - `_editableTextOverlays`, `_activeEditableTextOverlay`, `EditableTextOverlay` record를 제거했다.
  - 동적 `TextBox` 생성, 포커스 상태 관리, 오버레이 위치 갱신, 임시 렌더 문서 합성 경로를 제거했다.
  - `BeginInlineTextEdit()`를 기존 단일 `InlineTextBox` 표시 흐름으로 되돌렸다.
  - `CommitInlineTextEdit()`를 즉시 `ImageEditOperation.Text` 커밋 흐름으로 되돌렸다.

- [x] 검증
  - 관련 테스트 통과.

## Task 3: 전체 검증

- [x] `dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "ImageEditorWindow_InlineTextShortcutsCopyAndSaveEditedImage|ImageEditorWindow_RootKeyboardHandlerSkipsInlineTextEventsAlreadyHandledByTextBox|ImageEditorWindow_InvalidatesRenderedCacheWhenCommittedEditsChange|ImageEditorWindow_CommitsInlineTextImmediatelyWhenEditingEnds"`
- [x] `dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj`
- [x] `dotnet build src\EzShot.App\EzShot.App.csproj`
- [x] `dotnet test EzShot.sln`

## 검토 메모

- 기본 도구는 상수 하나로 통일되어 reset/restore/Escape 복귀 경로가 같은 기준을 사용한다.
- 텍스트는 편집 완료 시점에 `ImageEditDocument`에 즉시 커밋된다.
- 저장/복사 시점에는 기존 `ImageEditRenderService.DrawText` 경로를 재사용하므로 최종 PNG에는 기존 텍스트 렌더링 방식으로 픽셀화된다.
- 텍스트 박스 드래그 이동과 저장/복사 전까지 편집 가능한 오버레이 유지는 사용자 요청으로 롤백했다.
