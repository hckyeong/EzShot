# Native C++ Migration Guide

## 전환 목표

현재 앱은 WinUI 3 + Windows App SDK + .NET Desktop Runtime + FFmpeg CLI 구조다. C++ 네이티브 전환의 목표는 다음과 같이 잡는 것이 현실적이다.

- .NET Desktop Runtime 의존성 제거
- 가능하면 Windows App Runtime 의존성도 줄이거나 제거
- 설치 용량과 설치 실패 지점 축소
- 캡처/녹화/오버레이처럼 Win32 API가 핵심인 영역을 직접 제어
- 현재 UX와 기능 흐름은 최대한 유지

## 유지해야 할 제품 결정

전환 중 바꾸면 사용자가 바로 체감하는 결정이다.

- 직접 지정/영역 캡처는 모드 진입 시점의 스냅샷을 잘라 결과를 만든다.
- 영역 선택 전 메인 창을 숨기고 DWM 안정화 대기 후 오버레이를 띄운다.
- 녹화 원본은 메모리가 아니라 임시 raw 파일 중심으로 다룬다.
- 저장 품질은 녹화 전이 아니라 저장 직전에 선택한다.
- 녹화 중지는 ESC다.
- 녹화 중 선택 영역 빨간 점멸 사각형은 유지한다.
- 캡처 기록은 앱 종료 전까지 접근 가능한 세션 메모리 기록이다.
- 캡처 성공 시 클립보드 자동 복사한다.
- 기록창과 편집창은 통합된 결과창 UX다.
- 닫기 버튼은 종료가 아니라 트레이 숨김이다.
- 실제 종료는 트레이 메뉴에서 수행한다.
- 중복 실행 시 새 인스턴스를 띄우지 않고 기존 인스턴스를 앞으로 가져온다.

## 권장 C++ 모듈 분리

현재 구조를 그대로 옮기면 `ImageEditorWindow`처럼 거대한 UI 클래스가 다시 생긴다. C++ 전환 시에는 아래처럼 명확히 나누는 편이 낫다.

```text
EzShotNative
  app/
    AppMain
    SingleInstance
    TrayController
    SettingsStore
    StartupRegistration

  capture/
    ScreenRect
    MonitorEnumerator
    ScreenCapture
    AreaSelectionController
    AreaSelectionOverlay
    UnitRegionDetector
    UnitRegionSelectionOverlay

  recording/
    RecordingController
    RecordingOverlay
    FfmpegCommandBuilder
    FfmpegProcess
    TempRecordingStore
    RecordingSaveModel
    RecordingSizeEstimator
    RecordingTrimRange

  editor/
    CaptureHistoryStore
    ImageEditDocument
    ImageEditOperation
    ImageEditRenderer
    ImageEditorController
    ToolStateMachine
    CropController
    TextEditController

  ui/
    MainWindow
    CapturePage
    RecordingPage
    SettingsPage
    RecordingSaveWindow
    RecordingProgressWindow
    ImageEditorWindow
```

## UI 기술 선택지

### 선택지 A: 순수 Win32 + Direct2D/DirectWrite

장점:

- Windows App Runtime 의존성 제거 가능
- 설치 구조가 가장 가벼워진다.
- 오버레이, topmost, hook, region, tray, hotkey 제어가 자연스럽다.

단점:

- UI 컴포넌트를 직접 많이 만들어야 한다.
- ComboBox, ListView, timeline, image viewer, editor toolbar 품질 구현 비용이 크다.

추천:

- 진짜로 가벼운 반디캠식 설치 용량을 목표로 한다면 이 방향이 가장 적합하다.

### 선택지 B: Win32 + WebView/HTML UI

장점:

- UI 개발 속도는 빠르다.
- 복잡한 toolbar/list/timeline 구현이 쉽다.

단점:

- WebView2 Runtime 의존성이 생긴다.
- 경량화 목표와 충돌할 수 있다.
- 캡처/녹화 오버레이는 결국 Win32 별도 구현이 필요하다.

### 선택지 C: C++/WinUI 3

장점:

- 현재 XAML UI를 일부 재사용하기 쉽다.
- Windows App SDK 기반 개발 경험 유지.

단점:

- Windows App Runtime 의존성은 남는다.
- C#에서 C++로 바꾸는 이점이 설치 독립성 측면에서 제한적이다.

결론:

네이티브 전환의 주 목적이 설치 용량과 런타임 의존성 축소라면 A안이 가장 일관된다. 단, 구현 기간은 가장 길다.

## Win32/API 매핑

현재 C# 구현에서 쓰는 API를 C++로 옮길 때의 대응이다.

캡처:

- 현재: `System.Drawing.Graphics.CopyFromScreen`
- C++ 후보:
  - GDI `BitBlt`
  - DXGI Desktop Duplication API
  - Windows Graphics Capture

권장:

- MVP 전환 초기에는 GDI `BitBlt`로 현재 동작을 맞춘다.
- 고성능/고DPI/다중 모니터 품질이 필요하면 Desktop Duplication 또는 Windows Graphics Capture로 확장한다.

모니터:

- 현재: `EnumDisplayMonitors`, `GetMonitorInfoW`
- C++: 동일 API 사용

영역 선택:

- 현재: WinUI Window + Win32 style 조작 + `DwmFlush`
- C++:
  - borderless popup window
  - `WS_EX_TOPMOST`
  - 필요 시 `WS_EX_TOOLWINDOW`
  - `DwmFlush`
  - custom cursor/crosshair 직접 렌더

녹화 오버레이:

- 현재:
  - `SetWindowRgn`
  - `CombineRgn(RGN_DIFF)`
  - `WM_NCHITTEST -> HTTRANSPARENT`
  - `HWND_TOPMOST`
  - `DwmSetWindowAttribute`
- C++: 동일 API 사용

단위영역:

- 현재:
  - `WH_MOUSE_LL`
  - `WH_KEYBOARD_LL`
  - `WindowFromPoint`
  - `GetAncestor(GA_ROOT)`
  - `DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS)`
- C++: 동일 API 사용

단축키:

- 현재: `RegisterHotKey`
- C++: 동일 API 사용
- `PrintScreen`: `VK_SNAPSHOT`

트레이:

- 현재: WinForms `NotifyIcon`
- C++:
  - `Shell_NotifyIcon`
  - `NOTIFYICONDATA`
  - popup menu with `TrackPopupMenu`

단일 인스턴스:

- 현재:
  - local mutex
  - named pipe
- C++:
  - `CreateMutexW`
  - `CreateNamedPipeW`/`CreateFileW`
  - 또는 `WM_COPYDATA`

시작프로그램:

- 현재: HKCU Run key
- C++: `RegSetValueExW`, `RegDeleteValueW`

파일 picker:

- 현재: Windows App SDK `FileSavePicker`
- C++ 후보:
  - `IFileSaveDialog`
  - `GetSaveFileNameW`

권장:

- 순수 Win32 전환이면 `IFileSaveDialog`가 더 현대적이다.

## 이미지 편집 전환

현재 편집 구조:

- source PNG bytes
- `ImageEditDocument` operations
- async rendered preview bitmap
- active drag operation은 overlay로 따로 표시
- 최종 저장/복사는 `ImageEditRenderService.RenderPng()`

C++ 권장:

- `ImageEditDocument`와 `ImageEditOperation`은 그대로 C++ value type으로 포팅한다.
- 렌더러는 GDI+ 또는 Direct2D로 시작한다.
- 텍스트는 DirectWrite를 권장한다.
- PNG decode/encode는 WIC를 권장한다.
- 화면 미리보기는 D2D bitmap + overlay layer로 구성한다.

주의할 점:

- 픽셀 지우개는 전체 이미지가 아니라 edit layer의 알파를 지우는 모델이다.
- 획 지우개는 operation hit test 후 operation 자체를 삭제한다.
- 도형/화살표는 저장 렌더와 미리보기 렌더가 같은 수학을 써야 한다.
- 자르기 Enter 적용 시 working image가 실제 crop PNG로 교체되고 document는 초기화된다.
- undo stack에는 crop 전 working image도 들어가야 한다.

## 녹화 전환

현재는 FFmpeg `gdigrab`을 사용한다. C++ 전환에서도 FFmpeg CLI를 유지하면 빠르게 기능 parity를 맞출 수 있다.

초기 권장:

- 녹화 backend는 FFmpeg CLI 유지
- 프로세스 실행/중지/진행률 파싱만 C++로 이식
- raw BGRA 임시 파일 구조 유지
- MP4/GIF 저장 인자 유지

장기 후보:

- Windows Graphics Capture + Media Foundation encoder
- DXGI Desktop Duplication + Media Foundation

주의:

- FFmpeg `gdigrab`은 간단하지만 성능/다중 GPU/고해상도에서 한계가 있을 수 있다.
- Media Foundation으로 바꾸면 FFmpeg 의존성을 줄일 수 있지만 GIF, palette 최적화, 트림 UX 구현 비용이 커진다.

## 단계별 전환 전략

1. C++ 도메인 모델 포팅
   - `ScreenRect`
   - `SelectionSession`
   - `RecordingTrimRange`
   - `RecordingSizeEstimator`
   - `RecordingSaveQualityFactory`
   - `FfmpegCommandBuilder`
   - `HotkeyGesture`
   - `ImageEditDocument`

2. Win32 앱 셸 구현
   - 메인 창
   - 트레이
   - 단일 인스턴스
   - 시작프로그램
   - 설정 JSON

3. 캡처/오버레이 구현
   - 모니터 열거
   - 가상 화면 캡처
   - 직접 지정/영역 선택
   - 스냅샷 crop 방식 검증
   - 단위영역 선택

4. 녹화 구현
   - FFmpeg path resolution
   - raw recording
   - ESC stop hook
   - recording overlay
   - save progress

5. 녹화 저장창 구현
   - preview generation
   - timeline/trimming
   - MP4/GIF options
   - save picker topmost suspend

6. 캡처 결과/편집창 구현
   - 기록 list
   - 이미지 viewport
   - edit operation model
   - render/cache/active preview
   - copy/save/delete shortcuts

7. 배포 정리
   - .NET/Windows App Runtime 제거 여부 확정
   - FFmpeg 내장 또는 winget 설치 정책 확정
   - Inno Setup 또는 WiX/MSIX 등 설치 방식 확정

## 네이티브 전환 시 우선 검증해야 할 UX

- 2560x1440과 3840x2160에서 창 크기와 글자/버튼 잘림 여부
- DPI 100/125/150/200%에서 캡처 좌표와 결과 좌표 일치
- 다중 모니터에서 음수 좌표 포함 가상 화면 캡처
- 캡처 오버레이가 다른 창 뒤에 가려지지 않는지
- 녹화 오버레이가 녹화 결과에 들어가지 않는지
- 녹화 중 ESC가 안정적으로 FFmpeg를 중지하는지
- 저장 picker 취소 후 저장창이 유지되는지
- PrintScreen 단축키 등록 실패/성공 UX
- 트레이 종료와 중복 실행 활성화

