# 스크롤 촬영 안내창 제거와 단위영역 크기 변경 분석

작성일: 2026-09-08

## 요청과 변경 범위

사용자는 촬영 안내창 제거를 요청했으며, 단위영역 불안정 증상을 ‘마우스를 조금 움직이면 선택 영역 크기가 바뀜’으로 설명했다. 이번 수정은 촬영 중 진행 안내창을 제거하는 범위다. 단위영역 크기 변경은 원인을 분석하고 선택 정책은 수정하지 않는다. 설치와 화면 검수는 사용자가 수행한다.

`CapturePage.ExecuteScrollCaptureAsync`에서 `ScrollCaptureProgressWindow` 생성·표시·진행 알림·촬영 전후 숨김/복원 연결을 제거했다. 사용처가 없어진 안내창 XAML과 코드를 삭제했다. 세션은 선택 결과와 진단만 받아 바로 자동 촬영을 시작한다. Esc 취소, 단일 PNG 생성·기록, 결과창과 상세 진단은 기존 경로를 사용한다. 선택 단계의 안내판은 촬영 진행창과 별개이며 이번 수정 대상이 아니다.

이 변경은 과거 계획서의 ‘촬영마다 진행 안내창 숨김/복원’ 요구보다 우선하는 최신 사용자 요청이다. 안내용 콜백을 받는 공개 세션 옵션 API 자체는 호환을 위해 보존하며 실제 앱에서는 연결하지 않는다.

## 선택 크기가 바뀌는 코드상 원인

현재 스크롤 선택은 `SelectWithTargetAsync(diagnostics)` → `UnitRegionSelectionWindow` → `UnitRegionDetectionService.DetectTargetAtPoint`를 사용하며 UI Automation 본문 탐지기를 사용하지 않는다.

1. 처리되는 마우스 이동마다 `WindowFromPoint`로 해당 좌표의 HWND를 다시 찾는다.
2. 마우스 아래의 직접 창이 너비 96픽셀 이상이고 높이 48픽셀 이상이면 그 창 경계를 선택한다.
3. 작은 자식 창이거나 직접 후보를 만들지 못하면 최상위 루트 창을 선택한다.
4. `UpdateCurrentTarget`은 매번 새 결과를 `_currentTarget`에 대입한다. 기존 후보를 같은 계층으로 유지하거나 경계를 조금 넘었을 때 전환을 완화하는 정책은 없다.

예를 들어 큰 패널에서 작은 버튼 창으로 이동하면 선택이 ‘패널 크기’에서 ‘앱 전체 크기’로 바뀔 수 있다. 이 전환은 코드의 직접 창 우선·작은 자식의 루트 대체 정책에서 나온다. 현재 페이지에서 어느 두 HWND 사이를 오갔는지는 이동 시점 자료가 없어 특정하지 않았다. 따라서 이 설명은 확인한 코드 동작과 사용자 증상에 부합하는 원인이며, 실제 화면 재현 완료를 뜻하지 않는다.

Microsoft의 [WindowFromPoint 문서](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-windowfrompoint)는 지정한 좌표에 해당하는 창 핸들을 반환하고 숨김·비활성 창은 제외함을 명시한다. 실제 후보 경계는 프로젝트의 DWM 조회 또는 GetWindowRect 결과를 사용한다.

## 별도로 확인한 표시 재배치

진단이 붙은 스크롤 선택의 `RenderScrollGuidance`는 안내판 위치·배율 계산 중 `AppWindow.MoveAndResize(work)`로 창을 모니터 작업 영역까지 넓힌 뒤 `MoveAndResize(windowBounds)`로 최종 경계에 맞춘다. 같은 후보에서도 마우스 이동마다 이 두 호출과 `SetWindowRgn(..., true)`를 반복한다. 불필요한 창 재배치는 코드로 확인했으나 사용자가 설명한 후보 크기 전환과 동일한 원인이라고 단정하지 않는다.

[MoveAndResize 공식 문서](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.windowing.appwindow.moveandresize?view=windows-app-sdk-1.8)는 실제 창 위치·크기를 변경함을, [SetWindowRgn 공식 문서](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowrgn)는 마지막 인수가 true일 때 다시 그리는 동작을 명시한다.

후속 수정 시에는 큰 패널 선택을 유지할지 전체 창만 선택할지 요구를 정한 후 후보 전환 정책을 바꿔야 한다. 표시 경계가 같을 때의 불필요한 재배치는 탐지 정책과 별도로 다룰 수 있다. 이번 작업에서 두 정책을 추측으로 수정하지 않았다.

## 검증과 배포

기존 CapturePage 연결 검사에서 안내창 및 촬영 전후 안내 콜백이 연결되지 않고 진단·결과 기록이 유지됨을 확인했다. 관련 선택·진단·수집기 검사 95개가 통과했다. Release 게시 DLL의 메타데이터에서도 `ScrollCaptureProgressWindow` 형식이 없는 것을 확인했다. 앱 모듈 식별자는 `2cf0173a-0af9-4602-a5f4-97e09394f091`다. 검사 기록은 `output/scroll-guide-removal-qa/`에 있다. 자체 포함 설치 파일과 대응 소스 묶음 생성도 완료했다. 실제 설치 프로그램은 실행하지 않는다.

- 설치 파일: `artifacts/installer/EzShotSetup.exe` · 117,688,618바이트
- 설치 파일 SHA-256: `6EE423DC454E6847A37D020FEF9C932B715003E72D02F1C6DA3279AA32E0556F`
- 대응 소스: `artifacts/installer/EzShot-Source.zip` · 소스 288개와 해시·대응 빌드 정보
- 실제 설치·사용자 화면 검수는 미실행. 촬영 안내창이 나타나지 않고 PNG 한 장과 결과창이 생성되는지 사용자 검수를 요청한다.
