# 캡처 전환 애니메이션 제거

작성일: 2026-12-02

## 확인과 변경

캡처 버튼·단축키는 `capture_visibility`로 앱 창을 숨긴 뒤 `select_region`으로 선택 화면을 표시한다. 이 경로에 CSS 축소 효과나 앱의 최소화 호출은 없다. Tauri의 창 가시성 변경은 Windows의 창 표시·숨김 처리로 연결되며 DWM 전환을 끄는 설정은 적용하지 않고 있었다. 실제 사용 화면의 애니메이션은 자동 관찰하지 않았다.

캡처 전에 해당 EzShot 창의 `DWMWA_TRANSITIONS_FORCEDISABLED`를 켠다. 설정과 숨김을 UI 스레드에서 순서대로 적용한다. 캡처 완료·취소 후에는 전환 없이 원래 창을 표시하고 일반 창 전환 설정으로 되돌린다. 복원 중 하나가 실패해도 다른 창의 복원과 설정 복구를 계속한다.

영역 선택창도 최초 표시 전에 전환 애니메이션을 끄므로 선택 화면이 확대·축소되며 나타나지 않게 한다. Windows 전체의 애니메이션 설정이나 다른 프로그램은 변경하지 않는다.

실제 앱 창을 숨겼을 때의 100ms 화면 안정화 대기, 동결 화면 준비, 화면에 앱이 찍히지 않도록 하는 순서는 유지한다. 애니메이션 제거가 선택창·스냅샷 생성 비용까지 없애는 것은 아니다. 앞서 구현한 초기 Esc 처리도 포함한다.

## 확인

- Rust 릴리스 설정 컴파일 검사 통과.
- TypeScript 검사와 프런트엔드 제품 빌드 통과.
- 포터블 릴리스 빌드와 배포 제외 파일 검사 통과. 게시 실행파일 SHA-256이 컴파일 결과와 일치한다.
- 실행파일: `artifacts/dev/EzShot-tauri-rust-instant-capture/EzShot.App.exe`. 빌드 해시: `artifacts/validation/capture-window-transitions/build-result.json`.
- 사용자 화면이나 키보드는 자동 조작하지 않았다.

## 근거

[Microsoft DWM 창 속성 문서](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute)는 `DWMWA_TRANSITIONS_FORCEDISABLED`를 해당 창의 전환 효과를 제어하는 BOOL 속성으로 정의한다. 이 속성을 이용해 캡처에 필요한 앱 창만 제어했다.
