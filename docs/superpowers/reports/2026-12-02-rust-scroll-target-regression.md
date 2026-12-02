# Rust 스크롤 캡처 대상 판정 회귀 수정

작성일: 2026-12-02

## 현상과 확인된 원인

사용자는 일반 Chrome 페이지와 GPT 대화에서 다음 메시지로 스크롤 캡처가 시작되지 않는다고 보고했다.

> SC-TARGET · 세로 스크롤을 지원하는 웹 문서 루트를 확인하지 못했습니다.

Rust 호스트의 `scroll.rs`는 첫 프레임을 촬영하기 전에 `Content::resolve`를 호출했다. 기존 `scroll_target.rs`는 표준 Windows 세로 스크롤바를 찾지 못하면 UI Automation으로 웹 문서를 다시 탐색했다. 그 문서가 `ScrollPattern` 제공, `VerticallyScrollable` 활성, 클래스 이름 `RootWebArea`의 세 조건을 모두 만족하지 않으면 위 오류를 반환했다. 내부 스크롤 컨테이너와 중첩 문서도 거부했다.

이 조건은 기존 기본 동작과 다르다. .NET의 실제 진입점인 `CapturePage.ExecuteScrollCaptureAsync`는 `SelectWithTargetAsync`의 결과를 `BrowserScrollCaptureService.CaptureAsync(selection, options)`로 전달한다. 서비스는 선택한 `selection.Candidate.Bounds`와 입력점을 그대로 사용하며 별도 웹 본문 판별을 요구하지 않는다.

[기존 흐름 교정 계획](../plans/2026-09-07-scroll-capture-unit-region-flow-correction.md)과 [구현 보고서](2026-09-07-scroll-capture-unit-region-flow-implementation.md)에도 웹 문서·스크롤 속성을 기본 경로의 필수 조건으로 사용하지 않는다고 명시되어 있다. Rust 이전 과정에서 이미 제거한 조건이 다시 도입된 회귀다.

Microsoft의 [Document 컨트롤 설명](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-supportdocumentcontroltype)에서도 Scroll 패턴 지원은 조건부다. [Scroll 패턴 인터페이스](https://learn.microsoft.com/en-us/windows/win32/api/uiautomationclient/nn-uiautomationclient-iuiautomationscrollpattern)는 스크롤 가능한 컨테이너를 표현한다. 웹 문서 루트에 이 패턴과 특정 클래스 이름이 반드시 함께 존재한다는 가정은 사용할 수 없다.

사용자 브라우저에서 세 조건 중 어떤 값이 달랐는지는 직접 조회하지 않았다. 확인된 원인은 오류 발생 분기와 기존 선택 계약의 불일치이며, 실제 페이지의 내부 속성값을 추정한 수정이 아니다.

## 수정 내용

제품 코드 변경은 `src/EzShot.RustHost/src/scroll_target.rs`에 한정했다.

- 선택한 단위영역 경계를 그대로 캡처 경계로 사용한다.
- UIA 웹 문서 탐색 및 표준 스크롤바 존재 여부를 시작 조건에서 제거한다.
- 클릭 위치가 선택 영역 내부에 있는지 확인한다.
- 선택 당시의 HWND, 최상위 HWND, 두 프로세스 ID, 경계와 입력점을 보존한다.
- 시작과 각 프레임 재검증에서 취소 및 실제 창의 신원·경계 변경을 검사한다.
- 전경, 휠 입력 대상, 실제 픽셀 이동, 겹침 일치, 종료 판정, 자원 상한은 기존 처리를 유지한다.

일단 UIA 검사를 시도하고 실패하면 임의의 영역으로 진행하는 대체 경로가 아니다. 기존 단위영역 선택 계약을 기본 경로로 복원한 것이다. 자동 웹 본문 분리나 모든 내부 스크롤 영역 지원을 새로 구현한 것으로 보지 않는다.

## 검증

관련 회귀 검사 4개가 통과했다.

1. 접근성 정보 없이 선택 경계 보존, 음수 모니터 좌표 및 경계 안쪽 클릭 허용.
2. 영역 밖 클릭, 오른쪽·아래쪽 배타적 경계, 0 또는 음수 크기 거부.
3. 창·프로세스·경계·입력점 변경 시 다음 프레임 재검증 거부.
4. 시작과 재검증에서 취소를 외부 창 조회보다 먼저 처리.

검사 명령:

```powershell
cargo test --locked --offline --manifest-path src/EzShot.RustHost/Cargo.toml --target x86_64-pc-windows-msvc scroll_target
```

TypeScript 검사, 프런트엔드 빌드, Tauri와 Rust 호스트의 릴리스 빌드 및 배포 제외 파일 검사가 통과했다. 게시한 호스트의 SHA-256이 이번 릴리스 빌드와 일치함을 확인했다.

별도 테스트용 빌드 위치: `artifacts/dev/EzShot-tauri-rust-scroll-target-fix/EzShot.App.exe`.

실제 Chrome·GPT 화면을 조작하거나 캡처하지 않았다. 따라서 이 보고서는 해당 시작 오류를 일으키던 조건의 제거와 코드 검증을 기록하며, 실제 페이지의 전체 스크롤·합성 성공을 검증한 결과로 해석하지 않는다. 기존 설치본, 공개 설치파일과 GitHub 릴리스는 변경하지 않았다.
