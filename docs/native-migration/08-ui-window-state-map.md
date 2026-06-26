# UI Window State Map

## 목적

이 문서는 C++ 네이티브 전환 작업자가 현재 EzShot의 창 구성, 표시 상태, topmost 정책, ESC 처리, 파일 picker owner 규칙을 빠르게 파악하도록 정리한다. 현재 구현은 WinUI 3 `Window` 위에 Win32 style, hook, region, DWM 처리를 섞어 사용하므로, C++ 전환 시 창별 상태 머신을 먼저 분리하는 것이 중요하다.

## 창 목록

| 창 | 현재 파일 | 역할 | 기본 표시 상태 |
| --- | --- | --- | --- |
| 메인 창 | `src/EzShot.App/MainWindow.xaml(.cs)` | 캡처, 녹화, 설정 탭 | 앱 시작 시 숨김 |
| 트레이 | `src/EzShot.App/Services/TrayService.cs` | 메인 창 표시, 종료 메뉴 | 항상 표시 |
| 영역 선택 오버레이 | `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml(.cs)` | 직접 지정/영역 캡처 선택 | 작업 중에만 표시 |
| 단위영역 선택 오버레이 | `src/EzShot.App/Overlays/UnitRegionSelectionWindow.xaml(.cs)` | 커서 위치의 HWND 후보 선택 | 작업 중에만 표시 |
| 녹화 오버레이 | `src/EzShot.App/Overlays/RecordingOverlayWindow.xaml(.cs)` | 녹화 영역 빨간 링 표시 | 녹화 중에만 표시 |
| 통합 편집 창 | `src/EzShot.App/Views/ImageEditorWindow.xaml(.cs)` | 캡처 기록과 이미지 편집 | 캡처 후 표시 |
| 녹화 저장 창 | `src/EzShot.App/Views/RecordingSaveDialog.xaml(.cs)` | 미리보기, 트림, MP4/GIF 저장 옵션 | 녹화 중지 후 표시 |
| 녹화 저장 진행 창 | `src/EzShot.App/Views/RecordingSaveProgressWindow.xaml(.cs)` | FFmpeg 저장 진행률 | 저장 중에만 표시 |
| 단축키 편집 창 | `src/EzShot.App/Views/HotkeyEditorDialog.xaml(.cs)` | 단축키 입력 | 설정에서만 표시 |
| 기록창 facade | `src/EzShot.App/Views/CaptureHistoryDialog.xaml.cs` | 기존 호출 호환용 위임 | 실제 UI 없음 |

## 전체 표시 정책

- 앱 시작 시 `App.OnLaunched`는 `MainWindow`를 생성하지만 즉시 `AppWindow.Hide()`를 호출한다.
- 트레이 더블클릭, 트레이 메뉴, 중복 실행 활성화 요청이 들어올 때만 메인 창을 표시한다.
- 메인 창 닫기 버튼은 앱 종료가 아니라 숨김 처리다.
- 실제 종료는 트레이 메뉴의 종료에서만 수행한다.
- 캡처나 녹화가 시작되면 메인 창, 통합 편집 창, 기존 기록 facade를 숨겨 결과물에 앱 UI가 들어가지 않게 한다.
- 캡처/녹화가 버튼에서 시작된 경우 작업 후 메인 창을 복귀시키고, 단축키에서 시작된 경우 기존 숨김 상태를 유지하는 정책이 있다.

## topmost와 owner 규칙

### 메인 창

- 일반 창으로 동작한다.
- 중복 실행 활성화 또는 트레이 호출 시 `AppWindow.Show(true)`와 `Activate()`를 사용한다.
- 캡처/녹화 전에는 명시적으로 숨기고, DWM 안정화 대기 후 오버레이를 띄운다.

### 캡처 오버레이

- 가상 화면 전체 bounds에 맞춘 borderless overlay다.
- 화면 스냅샷을 먼저 찍은 뒤 overlay를 띄운다.
- topmost 성격으로 표시되어 사용자가 영역을 선택할 수 있게 한다.
- 선택 완료 후 overlay가 닫히고, 스냅샷 PNG를 선택 영역으로 crop한다.

### 녹화 오버레이

- `SetWindowRgn`과 `CombineRgn(RGN_DIFF)`로 내부가 비어 있는 링 형태를 만든다.
- `WM_NCHITTEST`에서 `HTTRANSPARENT`를 반환해 마우스 클릭을 아래 창으로 통과시킨다.
- `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`를 적용한다.
- `HWND_TOPMOST`로 유지한다.
- 펄스는 16ms 타이머와 `progress * progress * (3 - 2 * progress)` ease-in/ease-out 보간으로 빨강과 어두운 빨강 사이를 오간다.

### 통합 편집 창

- 캡처 후 topmost로 표시한다.
- 파일 저장 picker 또는 폴더 picker를 열 때는 `SuspendTopmostForModalDialog()`로 topmost를 잠시 해제한다.
- picker 또는 modal dialog가 끝나면 topmost를 복구한다.
- 캡처/녹화 중에는 `HideForCaptureOrRecording()`으로 숨기고, 필요 시 작업 후 복귀한다.

### 녹화 저장 창

- 녹화 중지 후 독립 `Window`로 생성된다.
- 기본 크기는 기준 작업 영역에서 `1360x620`, 작은 작업 영역에서는 최소 `1160x560`이다.
- `OverlappedPresenter.IsAlwaysOnTop`을 사용해 먼저 떠 있는 창에 가려지지 않게 한다.
- 저장 위치 picker를 열 때는 topmost를 잠시 해제한다.
- `FileSavePicker` owner는 숨겨진 메인 창이 아니라 녹화 저장 창의 `AppWindow.Id`다.
- picker 취소 시 저장 창은 닫히지 않고 다시 활성화된다.

## ESC 처리 규칙

| 상황 | ESC 동작 |
| --- | --- |
| 영역 선택 오버레이 | 선택 취소 후 닫기 |
| 단위영역 선택 오버레이 | 선택 취소 후 닫기 |
| 녹화 중 | 전역 keyboard hook이 녹화 중지 요청 |
| 녹화 저장 창 | ESC로 닫지 않음, 취소 버튼만 닫기 |
| 통합 편집 창에서 콤보박스 열림 | 열린 선택창만 닫기 |
| 통합 편집 창에서 inline text 입력 중 | 텍스트 입력 취소 |
| 통합 편집 창에서 자르기 중 | 자르기 취소, 다음 ESC에서 창 닫기 가능 |
| 통합 편집 창에서 텍스트/도구 모드 | 기본 도구 상태로 복귀 |
| 통합 편집 창 일반 상태 | 창 닫기 |

통합 편집 창은 콤보박스 popup이 닫히는 과정에서 같은 ESC가 창 닫기로 이어지지 않도록 `_suppressNextEscapeCloseFromEditorSelectionPopup`와 popup open/closing 상태를 따로 둔다. C++ 전환 시에도 popup, inline text, crop, 일반 창 닫기를 한 이벤트에서 순서대로 처리해야 한다.

## 통합 편집 창 UI 구조

현재 레이아웃:

- 32px 타이틀바
- 120px 통합 툴바
- 중앙 작업 영역
- 하단 작업 버튼/상태 메시지

상단 툴바:

- 1행: 초기화, 실행 취소, 다시 실행
- 2행: 그리기 그룹, 도형 그룹, 지우개 그룹, 자르기, 텍스트, 색상, 선 굵기, 폰트 크기

툴 그룹:

- 그리기: 펜, 형광펜
- 도형: 사각형, 원형, 화살표
- 지우개: 픽셀 지우개, 획 지우개

편집 레이어:

```text
SourceImage
  + RenderedEditPreviewImage
  + CropPreviewImage
  + DrawingCanvas
  + CropHandleCanvas
  + EditorInputCanvas
      + InlineTextBox
```

의미:

- `SourceImage`는 현재 working PNG다.
- `RenderedEditPreviewImage`는 확정된 edit operation을 비동기로 합성한 preview PNG다.
- `DrawingCanvas`는 현재 드래그 중인 operation만 표시한다.
- `CropPreviewImage`와 `CropHandleCanvas`는 자르기 중에만 표시한다.
- `EditorInputCanvas`는 포인터 입력과 inline text box를 담당한다.

충돌 방지 포인트:

- 픽셀 지우개는 펜/형광펜처럼 point stroke로 쌓이고 edit layer의 알파를 지우는 operation이다.
- 획 지우개는 새 stroke를 만들지 않고 hit test로 기존 operation을 삭제한다.
- 도형 preview와 최종 renderer는 같은 좌표계와 같은 thickness 규칙을 사용해야 한다.
- 자르기를 Enter로 적용하면 working PNG 자체가 교체되고 document operation은 초기화된다.
- crop 전 working PNG는 undo stack에 들어가야 한다.

## 녹화 저장 창 UI 구조

현재 레이아웃:

- 네이티브 타이틀바와 같은 색으로 맞춘 상단 영역
- 좌측 `640x360` preview viewport
- preview 하단 overlay timeline
- 우측 저장 옵션 패널
- 하단 저장 위치 선택/취소 동작

저장 옵션:

- 출력 형식: MP4 또는 GIF
- 해상도 배율: `x1.0`, `x0.75`, `x0.5`
- 저장 FPS
- MP4 비트레이트 slider와 추천 비트레이트
- GIF 팔레트 색 수: 256, 128, 64
- 예상 용량

트림/재생:

- preview MP4는 FFmpeg로 비동기 생성된다.
- timeline에서 시작/끝 thumb로 저장 구간을 정한다.
- 재생 위치가 선택 구간 밖으로 나가면 구간 시작으로 돌아간다.
- 저장 진행 중에는 별도 progress window가 FFmpeg stderr의 `time=` 값을 파싱해 진행률을 표시한다.

## C++ 전환 시 권장 상태 분리

현재 C# 구현은 UI 클래스 안에 많은 상태가 모여 있다. C++에서는 아래처럼 나누는 것이 좋다.

```text
AppShell
  - MainWindow 표시/숨김
  - Tray
  - SingleInstance
  - Startup

CaptureSessionController
  - main/editor hide
  - DWM settle
  - overlay lifetime
  - snapshot crop

RecordingSessionController
  - raw recording process
  - ESC hook
  - recording overlay
  - save dialog handoff

RecordingSaveController
  - preview generation
  - timeline state
  - MP4/GIF options
  - picker owner/topmost suspend
  - progress window

ImageEditorController
  - selected history item
  - viewport zoom/pan
  - tool state
  - active drag preview
  - undo/redo
  - copy/save picker
```

## 전환자가 먼저 확인할 파일

- `src/EzShot.App/App.xaml.cs`
- `src/EzShot.App/MainWindow.xaml.cs`
- `src/EzShot.App/Services/TrayService.cs`
- `src/EzShot.App/Services/SingleInstanceService.cs`
- `src/EzShot.App/Services/AreaSelectionService.cs`
- `src/EzShot.App/Overlays/CaptureOverlayWindow.xaml.cs`
- `src/EzShot.App/Overlays/UnitRegionSelectionWindow.xaml.cs`
- `src/EzShot.App/Overlays/RecordingOverlayWindow.xaml.cs`
- `src/EzShot.App/Views/ImageEditorWindow.xaml`
- `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- `src/EzShot.App/Views/RecordingSaveDialog.xaml`
- `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
- `src/EzShot.App/Views/RecordingPage.xaml.cs`
- `src/EzShot.Core/ImageEditing/`
- `src/EzShot.Core/Recording/`
