# 녹화 중 Esc 누락 경로 수정

작성일: 2026-12-04

## 확인한 상태와 원인

실행 중인 앱 경로는 `artifacts/dev/EzShot-video-drag-fast/EzShot.App.exe`였다. 이전 수정이 없는 설치본을 실행한 상태는 아니었다.

1. 기존 시작 흐름은 Esc 훅 활성화 → 영역 확인 → 녹화 테두리 생성 → 녹화 시작 순서다. 영역 확인 또는 테두리 생성 응답을 기다리는 동안 Esc가 들어오면 종료 처리에서 훅을 해제하지만, 대기하던 시작 함수는 이어서 녹화를 시작했다. 같은 검사에서 수정 전에는 두 경우 모두 취소 뒤 녹화 시작이 1회 발생했다.
2. 일반 작업 큐에 있는 `recording.start`보다 우선 제어 큐의 `recording.stop`이 먼저 처리되면, 아직 시작되지 않은 녹화에 대한 중지는 빈 결과를 반환하고 대기 중인 시작이 나중에 실행될 수 있었다.
3. 입력 훅은 Tauri 창 처리 스레드에 설치돼 있었고, 중지는 숨겨진 메인 웹뷰에 이벤트를 보낸 뒤 JavaScript가 엔진에 전달했다. Microsoft는 저수준 훅이 제한 시간 내 처리되지 않으면 알림 없이 제거될 수 있으며 전용 스레드에서 실행할 것을 안내한다. 사용자 실행에서 실제 훅 제거 자체를 관측한 것은 아니지만, 기존 구조에 이 지연 의존성이 있었다.

## 변경

- Esc·PrintScreen 훅을 전용 Windows 메시지 스레드로 이동했다. 창 생성·표시나 웹뷰 처리 지연과 입력 감지를 분리했다. 해당 스레드에서 훅을 등록·해제하며 앱 종료 때 작업자를 회수한다.
- Esc는 웹뷰를 거치지 않고 Rust 엔진의 중지·취소 제어 큐에 직접 전달한다. 화면에는 처리 결과만 통지한다. 기존 눌림·반복·키 뗌 소비와 PrintScreen 기능은 유지한다.
- 촬영마다 세션 식별자를 부여한다. Esc가 취소한 세션의 늦은 시작은 네이티브 경계에서 거부하며, 이전 세션의 중지·정리 응답은 다음 세션을 취소하지 않는다.
- 시작 검증과 요청 전송의 순서를 잠금으로 묶되 응답 대기는 잠금 밖에서 수행한다. 호스트 입력 단계에서 녹화 중지보다 앞서 들어온 대기·준비 중 녹화 시작 요청도 취소한다.
- UI도 각 준비 단계의 취소 여부를 확인한다. 취소 뒤 늦게 생성된 테두리는 정리하며, 이전 정리가 완료되기 전에는 다음 촬영을 시작하지 않는다.
- 일반 미리보기 등의 요청이 중지 요청 자리를 모두 차지하지 않도록 네이티브 앱의 요청 상한에도 제어용 두 자리를 남겼다.
- 스크롤 캡처 Esc는 별도 대상으로 구분해 기존 `capture.cancel`에 연결했다.

## 검증

- 수정 전 소스를 같은 격리 브라우저 검사에 연결: 영역 확인 대기·테두리 생성 대기 중 취소 후 잘못된 녹화 시작 재현.
- 수정 후 같은 검사: 영역 확인 대기·테두리 생성 대기·실행 중 중지 3개 통과.
- Rust 앱 검사 17개 통과. Esc 반복·키 뗌, PrintScreen 분리, 전용 메시지 스레드 처리와 종료, 취소된 세션의 재시작 차단, 이전 세션 격리를 포함한다.
- Rust 호스트 프로토콜 검사 2개 통과. 6개 일반 작업자를 모두 대기시킨 상태에서 녹화 시작과 중지를 순서대로 넣고, 중지가 처리된 뒤 일반 큐를 풀어도 녹화 시작이 실행되지 않음을 확인했다. EOF에 따른 취소와 구별하기 위해 시작 응답을 확인한 후에만 입력을 닫았다.
- 프론트엔드 형식 검사와 배포용 Rust/Tauri·호스트 빌드, 포터블 게시 검사를 통과했다. 최종 산출물은 아래 포터블 폴더에 있다.
- 사용자 키보드·마우스, 실제 녹화 화면, 실행 중인 편집 내용은 조작하지 않았다. 다른 앱을 전면에 놓고 물리 Esc를 누르는 실사용 검사는 이번 자동 검사 범위가 아니다.

재현 명령:
```powershell
node tests/EzShot.DesktopHost.Tests/recording-escape-browser.mjs --baseline
node tests/EzShot.DesktopHost.Tests/recording-escape-browser.mjs
```
첫 명령은 이전 소스의 실패를 확인하므로 오류 종료가 정상이다.

## 수정본

`E:/DEV/EzShot/artifacts/dev/EzShot-recording-escape-thread/EzShot.App.exe`

포터블 폴더 전체가 필요하다. 현재 실행 중인 이전 앱·설치본·공개 릴리스는 교체하지 않았다. 전날의 영상 드래그 성능 개선도 포함한다.

## 공식 근거

- [Microsoft: LowLevelKeyboardProc](https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelkeyboardproc) — 훅의 시간 제한·자동 해제 및 전용 스레드 권고.


## 후속 실사용 재현: 클릭 전 Esc 누락

이전의 준비 취소·입력 전용 스레드 수정만으로는 사용자 환경의 클릭 전 Esc 누락이 해결되지 않았다. 2026-12-04 오전 사용자가 `EzShot-recording-escape-thread` 실행본에서 재현했고, 창을 조작하지 않는 관찰로 다음을 확인했다.

- 첫 관찰에서 녹화 시작 후 활성 창이 EzShot 프로세스의 테두리 창으로 바뀌었다. 첫 Esc의 키 상태 변화 이후에도 녹화가 이어졌고, 다른 창으로 전환된 뒤 저장이 끝났다.
- 두 번째 관찰에서는 실제 창 제목이 `EzShot 녹화 영역 표시`임을 확인했다. 08:58:15.004에 이 창이 활성화됐고, 08:58:27.474에 다른 창으로 전환됐다. 전환 전 Esc는 앱의 저수준 훅 콜백에서 관측되지 않았고, 전환 뒤 08:58:29.397의 Esc는 즉시 소비됐다. 영상 편집창 활성화는 08:58:29.528이었다.
- 실제 실행 파일의 훅 콜백 진입·복귀를 관찰했으며 입력이나 반환값을 바꾸지 않았다. 이 관찰만으로 Windows 내부 입력 경로의 모든 단계를 확정하지는 않는다.

### 확인된 활성화 원인과 수정

배포에 사용한 Tauri 2.13.0 → Tao 0.38.0의 일반 `show()` 경로는 `ShowWindow(SW_SHOW)`를 사용한다. 이 동작은 창을 활성화한다. 기존에는 창을 생성한 뒤 `set_focusable(false)`를 적용했으므로 초기 WebView2의 `MoveFocus`도 차단하지 못했다. 최상위 복구 자체는 이미 `SWP_NOACTIVATE`였지만 최초 생성·표시 경로에는 같은 보장이 없었다.

- 테두리 생성 시 `focused(false)`와 `focusable(false)`를 모두 설정한다. 창과 WebView2의 초기 포커스 요청을 막고 생성 시점부터 비활성 창 속성을 적용한다.
- 일반 `show()`를 제거한다. UI 스레드에서 최상위 감시를 연결하면서 `SetWindowPos`의 `SWP_SHOWWINDOW | SWP_NOACTIVATE`로 표시한다.
- 이후 최상위 복구는 기존과 같이 포커스를 변경하지 않는다. 마우스 통과·캡처 제외·크기·위치와 Esc 중지 경로는 유지한다.
- 무조건 다른 창을 활성화하거나 주기적으로 키 상태를 조회하는 우회 코드는 추가하지 않는다.

### 검증 및 산출물

- Rust 앱 검사 17개 통과. 실제 Windows 창을 화면 밖에 만들고 숨김 → 최초 표시 → 최상위 복구 → 감시 해제를 검사했다. 최초 표시 직후에도 활성·전경 창이 되지 않음을 확인했다.
- 준비 중 취소 2개와 실행 중 중지 1개 브라우저 회귀 검사 통과.
- 수정본 물리 Esc 실사용 검증은 빌드 후 별도로 확인한다. 자동 검사 결과로 이를 대신하지 않는다.
- 테스트 실행 파일: `E:/DEV/EzShot/artifacts/dev/EzShot-recording-escape-noactivate/EzShot.App.exe`.

공식 근거:

- [Tauri 창의 초기 포커스와 포커스 허용 설정](https://docs.rs/tauri/latest/tauri/webview/struct.WebviewWindowBuilder.html)
- [Microsoft ShowWindow의 SW_SHOW 활성화 동작](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-showwindow)
- [Microsoft SetWindowPos의 비활성 표시 플래그](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowpos)
