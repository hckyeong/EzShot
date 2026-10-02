# 녹화 안내 테두리 안쪽 배치와 캡처 제외

작성일: 2026-10-02

## 원인과 수정

`RecordingOverlayWindow.CreateOuterBounds()`가 녹화 경계를 상하좌우 6픽셀씩 바깥으로 확장했다. 전체 모니터 녹화에서는 안내 테두리가 실제 화면 밖에 놓였다.

창 경계를 녹화 영역과 일치시키고, 창 영역에서 안쪽 사각형을 빼는 기존 방식으로 **영역 안쪽 6픽셀**에 빨간 테두리를 표시한다. 원본 녹화 좌표와 크기는 변경하지 않는다. 음수 좌표의 다른 모니터도 해당 좌표를 유지한다.

창을 표시하기 전에 `SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE)`를 설정한다. 이 속성은 창을 모니터에는 표시하고 지원하는 운영체제 캡처에서는 제외한다. [Microsoft 공식 문서](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity)는 녹화 조작 안내 창을 이 기능의 사용 사례로 설명한다. 앱의 최소 지원 Windows 빌드 22621은 이 속성을 지원한다.

설정 실패를 무시하지 않고 기존 녹화 시작 실패 흐름으로 전달한다. 구성 도중 실패한 창은 닫아 안내 창과 펄스 타이머가 남지 않게 한다. 입력 통과, 빨간 펄스, 녹화 종료·Esc 중지와 표시 창 닫기 방식은 유지한다.

## 검증 결과와 한계

- Release 앱 게시 성공. 컴파일 경고·오류 없음.
- `RecordingOverlayWindowVisualTests` 관련 기존 검사 포함 46개 통과.
- 화면 밖에 숨긴 실제 제품 창에서 캡처 제외 값 `0x11`을 운영체제로부터 확인했다.
- 실제 창 경계가 지정 영역과 일치하고, 네이티브 표시 영역이 6픽셀 테두리와 비어 있는 중앙으로 구성되는 점을 확인했다.
- 제품 경계 계산을 전체 모니터, 음수 좌표 모니터, 부분 영역, 작은 영역의 네 조건으로 확인했다.

실제 FFmpeg `gdigrab`의 픽셀 비교는 완료하지 않았다. 사용자 화면을 전환하지 않은 별도 검사 데스크톱에서는 WinUI의 `IsShownInSwitchers`가 지원되지 않았고, 샌드박스 안의 별도 화면 캡처는 접근 오류로 거부됐다. 사용자 입력 화면에서는 제품 창을 화면 밖에 숨긴 검사까지만 수행했다. 테두리가 실제 녹화 파일에서 제외되는지는 사용자 화면의 녹화 검수가 남는다. 이 한계를 통과로 표시하지 않는다.

검사 기록은 `artifacts/validation/recording-border-20261002/`에 있다. `offscreen-results.json`은 실제 제품 창 검사 결과, `recording-overlay.trx`는 46개 검사 결과이며 별도 화면의 실패 기록도 보존한다.

## 시험 실행 파일

이번 수정이 포함된 앱은 `artifacts/dev/EzShot-recording-border/EzShot.App.exe`다. FFmpeg와 고지 파일을 함께 제공한다. 설치 파일은 이번 작업에서 생성하지 않았다.
