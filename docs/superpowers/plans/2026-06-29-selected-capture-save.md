# Selected Capture Save Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 통합 캡처 결과창의 최근 캡처 목록에서 복수 선택을 유지하고, 복수 선택 상태에서 `Ctrl+S`를 누르면 선택한 캡처만 폴더에 여러 PNG 파일로 저장한다.

**Architecture:** `RecentCaptureListView`는 이미 `SelectionMode="Extended"`를 사용하므로 XAML 선택 모드는 유지한다. 문제는 선택 변경 후 `SetSourceItem()`이 목록 선택을 다시 단일 항목으로 복원하는 데 있으므로, 사용자 선택 변경 경로에서는 목록 선택을 건드리지 않고 중앙 편집 대상만 바꾼다. 키보드 저장 명령은 선택 항목이 2개 이상이면 선택 저장, 아니면 기존 단일 편집본 저장을 유지한다.

**Tech Stack:** C#/.NET 8, WinUI 3 `ListView.SelectedItems`, `FolderPicker`, xUnit 문자열 기반 WinUI 회귀 테스트

---

## 파일 구조

- Modify: `tests/EzShot.Core.Tests/App/ImageEditorWindowLayoutTests.cs`
  - 최근 캡처 목록이 Extended 선택을 유지하는지, 선택 변경 핸들러가 복수 선택을 단일 선택으로 복원하지 않는지, `Ctrl+S`가 선택 저장으로 분기하는지 테스트한다.
- Modify: `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
  - `SetSourceItem`에 목록 선택 복원 여부 옵션을 추가한다.
  - `RecentCaptureListView_SelectionChanged`에서는 복수 선택을 보존한다.
  - `SaveFromKeyboardShortcutAsync`, `SaveSelectedHistoryAsync`, `GetSelectedHistoryItems`를 추가하고 기존 `SaveAllHistoryAsync`의 폴더 저장 흐름을 재사용한다.

## 비범위

- `모두 저장` 버튼의 의미는 그대로 전체 히스토리 저장으로 유지한다.
- 단일 선택 또는 선택 없음 상태의 `Ctrl+S`는 기존처럼 현재 편집본 단일 파일 저장을 유지한다.
- 최근 캡처 목록 UI 레이아웃은 변경하지 않는다.

## Task 1: RED 테스트 추가

- [x] `ImageEditorWindowLayoutTests`에 최근 캡처 목록 `SelectionMode="Extended"`와 `SetSourceItem(entry.Item, restoreHistorySelection: false)` 계약을 추가한다.
- [x] `ImageEditorWindowLayoutTests`에 `Ctrl+S`가 `SaveFromKeyboardShortcutAsync()`를 호출하고, 이 메서드가 선택 항목 2개 이상이면 `SaveSelectedHistoryAsync()`로 분기하는 계약을 추가한다.
- [x] 새 테스트를 실행해 현재 구현에서 실패하는지 확인한다.

## Task 2: 구현

- [x] `SetSourceItem(ScreenshotHistoryItem sourceItem, bool restoreHistorySelection = true)`로 확장하고, `restoreHistorySelection`이 참일 때만 `RestoreHistorySelection(sourceItem.Id)`를 호출한다.
- [x] `RecentCaptureListView_SelectionChanged`에서 `SetSourceItem(entry.Item, restoreHistorySelection: false)`를 호출한다.
- [x] `GetSelectedHistoryItems()`를 추가해 `RecentCaptureListView.SelectedItems`를 `_recentCaptures` 표시 순서로 `ScreenshotHistoryItem[]`로 변환한다.
- [x] `SaveFromKeyboardShortcutAsync()`를 추가해 선택 항목이 2개 이상이면 `SaveSelectedHistoryAsync()`, 아니면 `SaveCurrentEditAsync()`를 호출한다.
- [x] `SaveSelectedHistoryAsync()`는 폴더 선택 후 선택된 캡처만 `GetHistorySavePngBytes(item)`로 저장한다.

## Task 3: 검증

- [x] 관련 `ImageEditorWindowLayoutTests` 필터 테스트를 통과시킨다.
- [x] 전체 `ImageEditorWindowLayoutTests`를 통과시킨다.
- [x] 전체 Core 테스트와 앱 빌드를 통과시킨다.

## 수동 확인 항목

1. 캡처 결과창 우측 최근 캡처 목록에서 `Ctrl` 클릭으로 여러 항목을 선택한다.
2. 여러 항목 선택이 유지되고 중앙 캔버스는 마지막으로 선택한 항목을 표시하는지 확인한다.
3. 여러 항목 선택 상태에서 `Ctrl+S`를 누른다.
4. 폴더 선택 창이 열리고, 선택한 항목만 여러 PNG 파일로 저장되는지 확인한다.
5. 단일 선택 상태에서 `Ctrl+S`는 기존처럼 현재 편집본 단일 파일 저장으로 동작하는지 확인한다.
