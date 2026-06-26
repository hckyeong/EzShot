# Feature Flows

## 앱 시작과 종료

실행 흐름:

```text
App.OnLaunched
  -> SingleInstanceService.TryStartPrimaryInstance
  -> 이미 실행 중이면 named pipe로 SHOW 요청 후 종료
  -> 설정 로드
  -> MainWindow 생성
  -> MainWindow는 초기 숨김
  -> TrayService 표시
```

종료 흐름:

```text
MainWindow close button
  -> AppWindow.Closing
  -> TrayService.IsExitRequested == false
  -> cancel close
  -> AppWindow.Hide()

Tray menu Exit
  -> IsExitRequested = true
  -> Window.Close()
  -> hotkey unregister
  -> history clear
  -> tray icon dispose
  -> mutex dispose
```

## 직접 지정/영역 캡처

중요 제품 결정:

직접 지정과 영역 캡처는 선택 완료 시점에 다시 화면을 캡처하지 않는다. 캡처 모드에 들어간 시점에 전체 가상 화면 스냅샷을 떠두고, 사용자가 선택한 좌표로 그 스냅샷을 잘라 최종 결과를 만든다.

흐름:

```text
CapturePage.ExecuteDirectCaptureAsync / ExecuteRegionCaptureAsync
  -> RunCaptureAsync
      -> busy guard
      -> buttons disabled
      -> CaptureHistoryDialog.HideForCaptureOrRecording()
      -> ImageEditorWindow.HideForCaptureOrRecording()
  -> AreaSelectionService.SelectAsync(initialRect?)
      -> HideMainWindowForAreaSelectionAsync()
          -> mainWindow.AppWindow.Hide()
          -> IsWindowVisible polling
          -> DwmFlush()
          -> Task.Delay(150ms)
          -> DwmFlush()
      -> new CaptureOverlayWindow(initialRect?)
          -> _snapshotBounds = virtual screen bounds
          -> _desktopSnapshotPng = CaptureRegionPng(_snapshotBounds)
          -> topmost frameless overlay
      -> user drag selection
      -> CaptureSelectionResult(selectedRect, snapshotBounds, snapshotPng)
  -> ScreenshotCaptureService.CropRegionFromSnapshotPng(...)
  -> Clipboard.CopyPngAsync(...)
  -> SessionHistoryStore.Add(...)
  -> CaptureHistoryDialog.OpenOrActivateAsync()
      -> ImageEditorWindow.OpenOrActivateLatestAsync()
```

핵심 좌표:

- `ScreenRect`는 물리 픽셀 기준이다.
- WinUI overlay는 `XamlRoot.RasterizationScale`로 DIP와 픽셀 좌표를 변환한다.
- `CaptureOverlayWindow`는 가상 화면 전체 bounds로 이동한다.
- 스냅샷 이미지 크기와 `snapshotBounds` 크기가 맞지 않으면 crop에서 예외를 던진다.

## 전체 화면/모니터 캡처

흐름:

```text
CapturePage.ExecuteFullScreenCaptureAsync
  -> RunCaptureAsync(hideMainWindowBeforeAction: true)
  -> ScreenshotCapture.CaptureFullScreenPng()
  -> AddHistoryAsync

CapturePage.ExecuteMonitorCaptureAsync
  -> selected DisplayMonitor.Bounds
  -> RunCaptureAsync(hideMainWindowBeforeAction: true)
  -> ScreenshotCapture.CaptureRegionPng(monitor.Bounds)
  -> AddHistoryAsync
```

차이점:

- 전체/모니터 캡처는 영역 선택 스냅샷 crop 방식이 아니라 최종 캡처 시점에 해당 영역을 직접 캡처한다.
- 메인 창은 캡처 전 숨긴다.

## 단위영역 캡처

흐름:

```text
CapturePage.ExecuteUnitRegionCaptureAsync
  -> RunCaptureAsync
  -> UnitRegionSelectionService.SelectAsync()
      -> AreaSelectionService.HideMainWindowForAreaSelectionAsync()
      -> UnitRegionSelectionWindow.SelectAsync()
          -> WH_MOUSE_LL hook
          -> WH_KEYBOARD_LL hook
          -> UnitRegionDetectionService.DetectAtCursor()
              -> GetCursorPos
              -> WindowFromPoint
              -> TryCreateWindowCandidate
              -> GetAncestor(GA_ROOT) fallback
              -> DwmGetWindowAttribute(EXTENDED_FRAME_BOUNDS)
              -> GetWindowRect fallback
              -> current process window 제외
          -> candidate outline 표시
          -> left click으로 선택
  -> ScreenshotCapture.CaptureRegionPng(candidate.Bounds)
  -> AddHistoryAsync
```

현재 단위영역은 HWND/window 중심의 단순 탐지다. UI Automation 기반 세부 요소 탐지는 제거된 상태로 보인다.

## 영역 녹화

흐름:

```text
RecordingPage.StartAreaRecordingAsync
  -> busy/session guard
  -> MainWindowVisibilityState.Capture(...)
  -> CaptureHistoryDialog.HideForCaptureOrRecording()
  -> ImageEditorWindow.HideForCaptureOrRecording()
  -> HideMainWindowForRecording()
  -> AreaSelectionService.SelectAsync()
  -> StartRecording(selectedRect, modeName)
      -> AppServices.CreateScreenRecorder()
      -> RecordingStore.CreateRawVideoPath()
      -> EnableRecordingEscapeStop()
      -> RecordingOverlayWindow(rect).ShowOverlay()
      -> FfmpegScreenRecorder.StartRawVideoRecording(...)
```

FFmpeg raw 녹화 인자:

```text
-y
-f gdigrab
-framerate {sourceFps}
-offset_x {rect.X}
-offset_y {rect.Y}
-video_size {rect.Width}x{rect.Height}
-draw_mouse 1
-i desktop
-pix_fmt bgra
-f rawvideo
{rawOutputPath}
```

녹화 오버레이:

- 빨간색 pulsing ring
- 내부는 `SetWindowRgn`으로 비운다.
- `WM_NCHITTEST`에서 `HTTRANSPARENT` 반환
- `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`
- `HWND_TOPMOST`

## 전체/모니터/단위영역 녹화

전체 녹화:

```text
StartFullScreenRecordingAsync
  -> main/history/editor 숨김
  -> Task.Delay(120ms)
  -> virtual screen bounds
  -> StartRecording(bounds)
```

모니터 녹화:

```text
StartMonitorRecordingAsync
  -> selected DisplayMonitor.Bounds
  -> main/history/editor 숨김
  -> Task.Delay(120ms)
  -> StartRecording(monitor.Bounds)
```

단위영역 녹화:

```text
StartUnitRegionRecordingAsync
  -> UnitRegionSelectionService.SelectAsync()
  -> StartRecording(candidate.Bounds)
```

## 녹화 중지와 저장

중지 흐름:

```text
ESC
  -> RecordingEscapeStopHook WH_KEYBOARD_LL
  -> TryStopRecordingFromEscape()
  -> DispatcherQueue.TryEnqueue(StopRecordingAsync)

StopRecordingAsync
  -> DisableRecordingEscapeStop()
  -> CloseRecordingOverlay()
  -> session.StopAsync()
      -> stdin "q"
      -> WaitForExitAsync
      -> timeout 시 Kill(entireProcessTree: true)
  -> RestoreMainWindowAfterRecording()
  -> PrepareRecordingSaveAsync(...)
```

저장 준비:

```text
PrepareRecordingSaveAsync
  -> duration 최소 100ms 검사
  -> RecordingSaveDialog 생성
      -> preview factory 전달
  -> dialog.ShowSaveWindowAsync()
  -> 사용자가 저장 위치 선택 클릭
  -> FileSavePicker
      -> dialog.SuspendTopmostForModalDialog()
      -> PickSaveFileAsync()
  -> 취소면 dialog 복구 후 loop continue
  -> 저장 선택이면 FFmpeg 인자 생성
```

최종 저장:

```text
FfmpegProcessRunner.RunAsync(arguments, actualDuration, progress)
  -> RecordingSaveProgressWindow 표시
  -> stderr time= 파싱
  -> progress percent 갱신
  -> 성공 시 raw/preview 삭제
  -> LastRecordingSaveDirectory 갱신
  -> 저장 폴더 열기
```

MP4 저장 인자:

```text
-f rawvideo
-pix_fmt bgra
-s {sourceWidth}x{sourceHeight}
-r {inputFrameRate}
-i {rawPath}
-c:v h264_mf
-b:v {selectedBitrate}
-r {outputFps}
-vf "trim=...,setpts=PTS-STARTPTS,scale=...,pad=ceil(iw/2)*2:ceil(ih/2)*2"
-pix_fmt yuv420p
{outputPath}
```

GIF 저장 인자:

```text
-f rawvideo
-pix_fmt bgra
-s {sourceWidth}x{sourceHeight}
-r {inputFrameRate}
-i {rawPath}
-filter_complex "trim=...,fps=...,scale=...,format=rgb24,split[s0][s1];[s0]palettegen=max_colors=...:reserve_transparent=0[p];[s1][p]paletteuse=dither=bayer:diff_mode=rectangle"
-gifflags +offsetting+transdiff
{outputPath}
```

## 이미지 편집 렌더링

편집 입력:

```text
ImageSurface_PointerPressed
  -> middle button: pan
  -> Text: inline text edit
  -> StrokeEraser: operation hit test remove
  -> Crop: crop handle drag
  -> others: active points start

PointerMoved
  -> active operation preview

PointerReleased
  -> ImageEditOperation 생성
  -> ImageEditDocument.AddOperation
  -> render preview invalidate
```

렌더링 모델:

```text
SourceImage
  + RenderedEditPreviewImage
      - committed edit operations를 비동기 PNG 렌더링 후 이미지로 표시
  + DrawingCanvas
      - 현재 드래그 중인 operation만 XAML preview로 표시
  + CropPreviewImage/CropHandleCanvas
      - 자르기 중 overlay
```

최종 복사/저장:

```text
RenderCurrentPng()
  -> ImageEditRenderService.RenderPng(_workingPngBytes, _document)
  -> Clipboard or FileSavePicker
  -> 성공 시 저장 폴더 열기
```

## 단축키

설정:

```text
SettingsPage.EditHotkeyAsync
  -> HotkeyEditorDialog
  -> AppSettings 업데이트
  -> JsonSettingsStore.SaveAsync
  -> MainWindow.RefreshGlobalHotkeys()
```

등록:

```text
HotkeyRegistrationManager.RegisterAll
  -> Win32HotkeyService.Register
      -> RegisterHotKey(hwnd, id, modifiers, virtualKey)

MainWindow.WindowSubclassProc
  -> WM_HOTKEY
  -> command id lookup
  -> ExecuteHotkeyCommandAsync
```

주의:

- `PrintScreen`은 `VK_SNAPSHOT`으로 등록한다.
- Windows 또는 다른 앱이 이미 점유한 조합은 `RegisterHotKey`가 실패할 수 있다.
- 현재 등록 실패를 사용자에게 상세 표시하지 않고 해당 명령만 등록되지 않는다.

