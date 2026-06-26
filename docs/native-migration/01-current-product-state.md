# Current Product State

## 제품 포지션

EzShot은 Windows 전용 캡처/녹화 도구다. 알캡처의 직접 지정 캡처와 결과창, 반디캠의 화면 녹화/저장 흐름을 참고한 MVP에서 출발했으며, 현재는 캡처 결과 편집과 간단한 녹화 구간 자르기까지 포함한다.

현재 제품의 중심 가치는 다음 두 가지다.

- 빠르게 화면을 캡처하고 바로 클립보드/기록/편집으로 이어지는 흐름
- 화면을 녹화한 뒤 저장 직전에 필요한 구간과 품질만 선택해서 MP4 또는 GIF로 저장하는 흐름

## 메인 창

구현 파일:

- `src/EzShot.App/MainWindow.xaml`
- `src/EzShot.App/MainWindow.xaml.cs`
- `src/EzShot.App/Views/CapturePage.xaml`
- `src/EzShot.App/Views/RecordingPage.xaml`
- `src/EzShot.App/Views/SettingsPage.xaml`

현재 상태:

- 앱 시작 시 메인 창은 바로 표시하지 않고 트레이에 상주한다.
- 트레이 아이콘 더블클릭 또는 중복 실행 요청이 들어오면 기존 메인 창을 표시한다.
- 창 닫기 버튼은 종료가 아니라 숨김 처리다.
- 실제 종료는 트레이 우클릭 메뉴의 종료를 통해 수행한다.
- 좌측 네비게이션은 아이콘 전용 접힘 상태가 기본이다.
- 탭은 캡처, 녹화, 설정으로 구성된다.
- UI 폰트는 `Noto Sans, Segoe UI`로 지정되어 있다.
- 기준 해상도 2560x1440에서 정한 창 크기를 작업 영역 비율로 보정하는 `AdaptiveWindowSizeCalculator`가 있다.

## 캡처 화면

주요 버튼:

- 직접 지정
- 단위영역 캡처
- 영역 캡처
- 전체 화면 캡처
- 선택 모니터 캡처
- 기록 보기

현재 동작:

- 직접 지정과 영역 캡처는 영역 선택 창을 연다.
- 영역 선택 창은 메인 창이 숨겨지고 DWM 안정화 대기 후 생성된다.
- 영역 선택 창 생성 시점에 전체 가상 화면 스냅샷을 먼저 캡처한다.
- 사용자가 선택한 좌표를 기준으로 방금 찍은 스냅샷 PNG를 잘라 최종 캡처 결과로 사용한다.
- 즉, 직접 지정/영역 캡처 결과는 선택 완료 시점이 아니라 캡처 모드 진입 시점의 화면이다.
- 영역 캡처는 마지막 선택 영역을 초기 사각형으로 다시 보여주되, 매번 다시 조정할 수 있다.
- 캡처 성공 시 PNG는 클립보드에 자동 복사되고 세션 기록에 추가된다.
- 캡처 후 통합 결과/편집 창이 열리고 최신 캡처가 선택된다.
- 기록은 디스크에 영구 저장하지 않고 앱 종료 전까지 메모리에 유지된다.

## 녹화 화면

주요 버튼:

- 영역 녹화
- 단위영역 녹화
- 전체 화면 녹화
- 선택 모니터 녹화
- 저장폴더 열기

현재 동작:

- 녹화 대상 선택 후 FFmpeg `gdigrab`으로 원본 raw BGRA 영상을 임시 파일에 기록한다.
- 녹화 FPS는 설정 화면에서 녹화 전에 정한다.
- 품질, 해상도, 비트레이트, 저장 FPS는 녹화 중이 아니라 저장 직전에 정한다.
- 녹화 중에는 정지 버튼이 없고 ESC로 중지한다.
- 영역 녹화 중 선택 영역 외곽에 빨간색 점멸 사각형 오버레이를 유지한다.
- 오버레이는 클릭을 통과시키고, 선택 영역 내부는 비운 region 기반 링 형태다.
- 녹화 중 메인 창, 캡처 결과창, 이미지 편집창은 녹화 결과에 들어가지 않도록 숨긴다.
- 버튼으로 시작한 작업은 종료 후 메인 창이 복귀하고, 단축키로 시작한 작업은 기존 숨김 상태를 유지하는 정책이 있다.

## 녹화 저장 창

구현 파일:

- `src/EzShot.App/Views/RecordingSaveDialog.xaml`
- `src/EzShot.App/Views/RecordingSaveDialog.xaml.cs`
- `src/EzShot.App/Views/RecordingSaveProgressWindow.xaml`
- `src/EzShot.App/Views/RecordingSaveProgressWindow.xaml.cs`

현재 상태:

- 녹화 중지 후 별도 독립 창으로 열린다.
- 기본 크기는 기준 작업 영역에서 `1360x620`이고, 작은 작업 영역에서는 최소 `1160x560`까지 줄어든다.
- 네이티브 타이틀바 영역은 현재 배경색과 맞춘 형태로 통합되어 있다.
- ESC로 닫히지 않으며, 취소 버튼을 눌러야 닫힌다.
- 창 빈 영역 드래그로 이동할 수 있다.
- 닫힌 위치를 기억하고 다음에 다시 열 때 그 위치로 복귀한다.
- 저장 창 자체는 topmost로 표시되어 기존 창 뒤에 가려지지 않게 한다.
- 저장 파일 위치 선택 대화상자를 열 때는 topmost를 잠시 해제하고, 대화상자가 끝난 뒤 복구한다.
- 파일 저장 위치 선택에서 취소하면 저장 창은 닫히지 않고 다시 선택할 수 있다.

저장 옵션:

- MP4 또는 GIF
- 해상도 배율 `x1.0`, `x0.75`, `x0.5`
- 저장 FPS
- MP4 비트레이트 슬라이더와 추천 비트레이트
- GIF 팔레트 색 수 256/128/64
- 예상 용량 표시

미리보기/트림:

- FFmpeg로 별도 preview MP4를 비동기 생성한다.
- 좌측에는 `640x360` 고정 미리보기 viewport가 있고, 그 안에서 `Stretch=Uniform`으로 표시한다.
- 비율이 맞지 않으면 검은 여백이 생긴다.
- 플레이어 UI는 얇은 타임라인, 재생/일시정지 버튼, 현재/전체 시간 텍스트로 구성된다.
- 기본 반복 재생이다.
- 트림 시작/끝 thumb를 움직여 저장 구간을 정한다.
- 선택 구간 밖으로 재생 위치가 나가면 구간 시작으로 돌아가는 루프 정책이 있다.

## 통합 캡처 결과/이미지 편집 창

구현 파일:

- `src/EzShot.App/Views/ImageEditorWindow.xaml`
- `src/EzShot.App/Views/ImageEditorWindow.xaml.cs`
- `src/EzShot.App/Services/ImageEditRenderService.cs`
- `src/EzShot.Core/ImageEditing/*`

현재 상태:

- 기존 캡처 기록창은 `CaptureHistoryDialog` facade만 남고, 실제 UI는 `ImageEditorWindow`로 통합되었다.
- 우측에는 최근 캡처 목록이 있다.
- 중앙에는 현재 선택된 이미지 미리보기/편집 캔버스가 있다.
- 상단에는 `120px` 높이의 편집 도구가 2줄 구조로 배치된다.
- 첫 줄에는 초기화, 실행 취소, 다시 실행이 있다.
- 둘째 줄에는 그리기 그룹, 도형 그룹, 지우개 그룹, 자르기, 텍스트, 색상, 선 굵기, 폰트 크기가 있다.
- 하단에는 복사, 파일 저장, 닫기, 상태 메시지가 있다.
- 편집 창은 캡처/녹화가 시작될 때 숨겨지고 필요 시 다시 복귀한다.
- 편집 창은 topmost로 올라오며, 파일 picker 사용 중에는 topmost를 잠시 해제한다.

도구:

- 그리기 그룹: 펜, 형광펜
- 도형 그룹: 사각형, 원형, 화살표
- 지우개 그룹: 픽셀 지우개, 획 지우개
- 자르기
- 텍스트
- 색상
- 선 굵기
- 폰트 크기
- 실행 취소/다시 실행/초기화

입력/단축키:

- 마우스 휠: 이미지 확대/축소
- 미들 클릭 드래그: 이미지 이동
- `Ctrl+C`: 현재 편집 상태가 반영된 이미지 클립보드 복사
- `Ctrl+S`: 현재 편집 상태가 반영된 이미지 저장
- `Ctrl+Z`/`Ctrl+Y`: 편집 실행 취소/다시 실행
- `Delete`: 선택된 캡처 기록 삭제
- `Enter`: 자르기 모드에서 현재 자르기 적용
- `Esc`: 콤보박스 선택창 닫기, 텍스트/자르기/도구 모드 탈출, 최종적으로 창 닫기 순서

레이어 구조:

- `SourceImage`: 현재 working PNG
- `RenderedEditPreviewImage`: 확정된 편집 작업을 비동기 합성한 preview PNG
- `CropPreviewImage`: 자르기 중 실시간 미리보기
- `DrawingCanvas`: 현재 드래그 중인 편집 작업 preview
- `CropHandleCanvas`: 자르기 핸들
- `EditorInputCanvas`: 포인터 입력과 inline text editor

자르기:

- 드래그로 새 사각형을 만드는 방식이 아니라 기존 외곽선을 핸들로 조절하는 방식이다.
- 자르기 중에는 실시간 미리보기가 표시된다.
- Enter로 적용하면 실제 working PNG가 잘린 이미지로 교체되고 펜 모드로 돌아간다.
- 원본 working image는 undo stack에 보관되어 되돌릴 수 있다.

## 설정 화면

구현 파일:

- `src/EzShot.App/Views/SettingsPage.xaml`
- `src/EzShot.App/Views/SettingsPage.xaml.cs`
- `src/EzShot.Core/Settings/AppSettings.cs`
- `src/EzShot.Core/Settings/HotkeyGesture.cs`

설정 항목:

- 원본 녹화 FPS: 15, 24, 30, 60
- Windows 시작 시 실행
- 전역 단축키

단축키 대상:

- 직접 지정
- 영역 캡처
- 전체 화면 캡처
- 선택 모니터 캡처
- 단위영역 캡처
- 영역 녹화
- 단위영역 녹화
- 선택 모니터 녹화
- 캡처 기록

특이사항:

- 단축키 기본값은 모두 없음이다.
- 사용자가 직접 지정하는 방식이다.
- 중복 단축키는 저장하지 않는다.
- 키는 A-Z, 0-9, PrintScreen 계열 alias를 지원한다.
