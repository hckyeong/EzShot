# Architecture Map

## 솔루션 구조

루트 솔루션:

- `EzShot.sln`

프로젝트:

- `src/EzShot.Core/EzShot.Core.csproj`
- `src/EzShot.Infrastructure/EzShot.Infrastructure.csproj`
- `src/EzShot.App/EzShot.App.csproj`
- `tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj`
- `tests/EzShot.Infrastructure.Tests/EzShot.Infrastructure.Tests.csproj`

계층 의존성:

```text
EzShot.App
  -> EzShot.Core
  -> EzShot.Infrastructure

EzShot.Infrastructure
  -> EzShot.Core

EzShot.Core
  -> no app/infrastructure dependency
```

## EzShot.Core

역할:

- UI와 Win32에 직접 의존하지 않는 도메인 모델과 순수 로직
- C++ 전환 시 가장 먼저 그대로 포팅할 수 있는 영역

주요 네임스페이스:

- `EzShot.Core.Capture`
- `EzShot.Core.Display`
- `EzShot.Core.History`
- `EzShot.Core.ImageEditing`
- `EzShot.Core.Recording`
- `EzShot.Core.Settings`
- `EzShot.Core.Windowing`

주요 파일:

- `Capture/ScreenRect.cs`: 화면 좌표 사각형. 가상 화면 좌표를 정수 픽셀로 다룬다.
- `Capture/SelectionSession.cs`: 드래그 시작/업데이트/완료 상태.
- `Capture/UnitRegionCandidate.cs`: 단위영역 후보.
- `Display/DisplayMonitor.cs`: 모니터 이름, bounds, primary 여부.
- `Display/WindowPlacementPolicy.cs`: 창 위치 복원 시 화면 밖 방지.
- `History/ScreenshotHistoryItem.cs`: 캡처 기록 항목. PNG 바이트, 캡처 모드, 복사 여부, 시간.
- `History/SessionHistoryStore.cs`: 메모리 기반 최신순 기록 저장소.
- `ImageEditing/ImageEditDocument.cs`: 편집 operation, crop rect, undo/redo 스택.
- `ImageEditing/ImageEditOperation.cs`: 펜/도형/텍스트/지우개 operation.
- `ImageEditing/ImageEditTool.cs`: 편집 도구 enum.
- `Recording/FfmpegCommandBuilder.cs`: FFmpeg CLI 인자 생성.
- `Recording/RecordingSaveQualityFactory.cs`: 저장 해상도/FPS/비트레이트/GIF 품질 생성.
- `Recording/RecordingSizeEstimator.cs`: 예상 용량 계산.
- `Recording/RecordingTrimRange.cs`: 녹화 구간 자르기 범위.
- `Settings/AppSettings.cs`: 앱 설정 record.
- `Settings/HotkeyGesture.cs`: 단축키 표현과 PrintScreen normalization.
- `Windowing/AdaptiveWindowSizeCalculator.cs`: 해상도별 창 크기 계산.

## EzShot.Infrastructure

역할:

- 외부 프로세스, 설정 파일, Win32 전역 단축키 등 구현 세부 사항
- 도메인 모델을 실제 OS/프로세스 기능에 연결한다.

주요 파일:

- `Settings/JsonSettingsStore.cs`
  - `%LOCALAPPDATA%\EzShot\settings.json`에 설정 저장
  - null/legacy 설정 보정

- `Hotkeys/Win32HotkeyService.cs`
  - `RegisterHotKey`, `UnregisterHotKey`
  - `MOD_NOREPEAT`
  - A-Z, 0-9, PrintScreen (`VK_SNAPSHOT`) 지원

- `Recording/FfmpegScreenRecorder.cs`
  - FFmpeg 프로세스를 실행해서 `gdigrab` raw BGRA 녹화를 시작
  - 중지는 stdin에 `q` 전달
  - 5초 내 종료하지 않으면 process tree kill

- `Recording/FfmpegProcessRunner.cs`
  - FFmpeg 인코딩/변환 프로세스 실행
  - stderr의 `time=` 진행 정보를 파싱해 progress callback으로 전달

- `Recording/FfmpegProgressParser.cs`
  - FFmpeg stderr line에서 시간과 퍼센트 계산

- `Recording/RecordingPreviewService.cs`
  - raw video에서 저장창용 preview MP4 생성

- `Recording/TempRecordingStore.cs`
  - `%TEMP%\EzShot\Recordings` 아래 raw/preview 임시 파일 생성 및 안전 삭제
  - 지정된 temp 폴더 밖 파일 삭제를 막는다.

## EzShot.App

역할:

- WinUI 3 UI
- Win32 P/Invoke
- Windows App SDK windowing
- 실제 사용자 플로우 조립

주요 셸:

- `App.xaml.cs`
  - 단일 인스턴스 검사
  - 기존 인스턴스 활성화 요청
  - 설정 로드 후 `MainWindow` 생성
  - 초기 메인 창은 숨김

- `MainWindow.xaml`
  - Mica backdrop
  - 커스텀 titlebar
  - icon-only `NavigationView`

- `MainWindow.xaml.cs`
  - 전역 단축키 `WM_HOTKEY` 라우팅
  - 캡처/녹화/설정 페이지 전환
  - 닫기 버튼 숨김 처리
  - 트레이 서비스 연결
  - 단일 인스턴스 재실행 시 기존 창 표시

주요 서비스:

- `Services/AppServices.cs`
  - 앱 전역 singleton 역할
  - 설정, 히스토리, 클립보드, 스크린샷, 모니터, 시작프로그램, FFmpeg path, 임시 녹화 저장소 보유

- `Services/ScreenshotCaptureService.cs`
  - `System.Drawing.Graphics.CopyFromScreen`
  - 가상 화면 bounds
  - snapshot PNG에서 선택 영역 crop

- `Services/AreaSelectionService.cs`
  - 메인 창 숨김
  - `IsWindowVisible` polling
  - `DwmFlush`
  - 150ms composition settle delay
  - `CaptureOverlayWindow` 실행

- `Services/UnitRegionDetectionService.cs`
  - `WindowFromPoint`
  - `GetAncestor(GA_ROOT)`
  - `DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS)`
  - 자기 프로세스 창 제외

- `Services/UnitRegionSelectionService.cs`
  - 메인 창 숨김 후 `UnitRegionSelectionWindow` 실행

- `Services/DisplayMonitorService.cs`
  - `EnumDisplayMonitors`
  - `GetMonitorInfoW`

- `Services/ClipboardService.cs`
  - PNG 클립보드 복사

- `Services/ImageEditRenderService.cs`
  - `System.Drawing` 기반 최종 편집 PNG 렌더링
  - `Noto Sans` 텍스트 렌더링, 실패 시 `Segoe UI`

- `Services/HotkeyRegistrationManager.cs`
  - 설정에 있는 hotkey를 command id로 등록
  - `WM_HOTKEY` id와 `AppCommandKind` 매핑

- `Services/SingleInstanceService.cs`
  - `Local\EzShot.SingleInstance` mutex
  - `EzShot.SingleInstance.Activation` named pipe

- `Services/TrayService.cs`
  - WinForms `NotifyIcon`
  - 열기/종료 컨텍스트 메뉴

- `Services/StartupRegistrationService.cs`
  - `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\EzShot`

- `Services/WindowSizingPolicy.cs`
  - `DisplayArea` work area를 Core window sizing calculator에 전달

주요 오버레이:

- `Overlays/CaptureOverlayWindow.*`
  - 영역 선택용 전체 화면 topmost overlay
  - 영역 선택 시점의 스냅샷 이미지를 배경으로 표시
  - 흰색 투명 mask, 십자선, 파란 선택 사각형
  - DWM border/corner 제거

- `Overlays/RecordingOverlayWindow.*`
  - 녹화 중 빨간 pulsing rectangle
  - `SetWindowRgn`으로 내부를 비우고 외곽 ring만 표시
  - click-through, no activate, tool window

- `Overlays/UnitRegionSelectionWindow.*`
  - 단위영역 후보 외곽선 표시
  - low-level mouse/keyboard hook
  - 클릭 통과/후보 선택 intercept

주요 UI 창/페이지:

- `Views/CapturePage.*`: 캡처 명령 UI와 실행 플로우
- `Views/RecordingPage.*`: 녹화 명령, ESC stop, 저장창 준비/저장 실행
- `Views/RecordingSaveDialog.*`: 녹화 저장 전 미리보기, 트림, 품질 선택
- `Views/RecordingSaveProgressWindow.*`: 저장 진행률 표시
- `Views/ImageEditorWindow.*`: 통합 캡처 기록/이미지 편집 창
- `Views/SettingsPage.*`: FPS, 시작프로그램, 단축키 설정
- `Views/HotkeyEditorDialog.*`: 키보드 입력 기반 단축키 편집
- `Views/CaptureHistoryDialog.xaml.cs`: 현재는 `ImageEditorWindow`로 위임하는 facade
- `Views/HistoryPage.*`: 과거 별도 기록 화면 흔적. 현재 메인 흐름에서는 통합 편집창이 중심이다.

## 상태 저장 위치

- 설정: `%LOCALAPPDATA%\EzShot\settings.json`
- 캡처 기록: 메모리 only (`AppServices.History`)
- 마지막 캡처 영역: 메모리 only (`AppServices.LastCaptureRect`)
- 마지막 녹화 저장 폴더: 메모리 only (`AppServices.LastRecordingSaveDirectory`)
- 임시 raw/preview 녹화 파일: `%TEMP%\EzShot\Recordings`

## 이미지/영상 데이터 모델

캡처:

- PNG byte array 중심
- 캡처 후 `ScreenshotHistoryItem`으로 메모리 저장
- 클립보드도 PNG 바이트 기반

편집:

- working PNG bytes + `ImageEditDocument`
- 편집 operation은 벡터 모델로 보관
- 화면 미리보기는 렌더 캐시 bitmap + 현재 active operation overlay 조합
- 저장/복사 시 `ImageEditRenderService.RenderPng()`로 최종 PNG 생성

녹화:

- raw BGRA 파일
- source rect
- source FPS
- actual duration
- 저장 선택값 MP4/GIF quality + trim range
- 최종 저장은 FFmpeg CLI로 변환

