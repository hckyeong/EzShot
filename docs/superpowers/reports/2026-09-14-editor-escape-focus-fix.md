# 최신 설치본의 Esc 차단 수정

작성일: 2026-09-14

## 확인한 원인

9월 11일 설치본에서 선택 모드로 사각형을 선택하고 선 굵기 숫자 입력칸에 포커스를 둔 뒤 Esc를 보내면 창이 닫히지 않는 증상을 재현했다. 실제 `KeyDown` 이벤트의 키는 Escape, 반복 입력은 거짓, 도구는 Select, 드래그 상태는 거짓이었지만 종료 처리가 실행되지 않았다.

`EditorUiRoot_KeyDown`의 `IsUiPropertyInput` 검사가 Esc 종료 분기보다 먼저 반환하는 것이 확인된 원인이다. 이 검사는 입력기 자체뿐 아니라 속성 패널 안의 버튼·라벨과 현재 포커스까지 포함했다. 편집기 루트로 포커스를 옮긴 같은 설치본에서는 창이 닫혔다.

사용자는 이미지 영역을 클릭해도 닫히지 않는다고 보고했다. 물리 클릭 뒤의 해당 상태를 모두 재현한 것은 아니며, 이번에 실제 재현한 속성 포커스 차단과 구분한다. 앞선 응답에서 이전 개발본만 원인이라고 단정한 설명은 이 최신 설치본의 오류를 놓쳤다.

## 수정

일반 속성 입력의 단축키 보호보다 Esc 처리를 먼저 수행한다. 팝업 닫기·인라인 텍스트 취소는 계속 우선한다. 자식 입력기가 이미 처리한 이벤트는 먼저 반환하여 숫자 드래그 취소나 문자 입력 취소가 창 종료로 이어지지 않도록 한다. 다른 도구에서 선택 모드로 돌아오는 동작, 드래그 취소, 키 반복 보호는 유지한다.

제품 변경은 `ImageEditorWindow.Ui.cs`의 키 처리 함수 한 곳이다. 엔진·렌더링·이력·포커스 강제 이동·상시 진단 로그는 추가하지 않았다. WinUI의 키 처리 순서와 처리된 이벤트 계약은 [Microsoft 키보드 입력 문서](https://learn.microsoft.com/en-us/windows/apps/develop/input/keyboard-accelerators#input-event-priority)를 기준으로 확인했다.

## 검증

- 수정 전 설치본 DLL로 새 검사를 실행해 **선택 숫자 포커스** 조건의 실패를 확인했다.
- 수정 후 선택 기본, 선택 숫자 입력, 선택 속성 버튼, 도구 전환·Esc 반복, 효과 패널, 인라인 입력 취소의 6가지 실제 키 이벤트 검사가 통과했다.
- 각 검사는 전용 숨김 창에 속한 `InputSiteWindowClass`에만 키 누름·해제 메시지를 보낸다. 루트 `KeyDown` 도착과 실제 창 종료를 검사하고, 해당 프로세스가 전경을 가져오면 실패한다. 전역 `SendInput`이나 사용자 앱 입력은 사용하지 않는다.
- 기존 편집창 구조 검사 29개, Esc 6가지 조건을 포함한 숨김 편집기 총 1,280단계가 통과했다.
- 설치 입력으로 다시 게시한 DLL도 조사 프로세스에 해시를 대조해 복사한 뒤, 숫자 입력 포커스에서 Esc 한 번으로 실제 창이 닫히는 것을 확인했다. 기록은 `output/escape-investigation-20260914/results-published.json`이며 검사 프로세스의 전경 점유는 없었다.
- 실제 사용자 마우스·키보드·IME 조합 환경 전체를 검수한 결과는 아니다.

원시 자료는 `output/escape-fix-20260914/baseline/`, `final/`, `tests/`에 보존한다. 최초 원인 조사 기록은 `output/escape-investigation-20260914/results-properties.json`이다.

## 실행 및 설치

개발 실행 파일:

```powershell
& 'E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-escape-focus-fix\EzShot.App.exe'
```

설치 파일과 대응 소스를 기존 `artifacts/installer/EzShotSetup.exe`, `EzShot-Source.zip` 경로로 갱신했다. 실제 설치 실행이나 사용자의 실행 중 앱 종료는 수행하지 않았다. 빌드·대응 파일 검증 자료는 `output/escape-fix-20260914/installer.log`, `verification.json`에 기록한다.
