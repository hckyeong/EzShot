# 배경·효과 옵션의 오른쪽 패널 통합 결과

작성일: 2026-09-10  
상태: 구현·기존 검사·숨김 WinUI 검사·앱 게시 완료  
계획: [UI 변경계획 15절](../plans/2026-09-10-sharex-editor-ezshot-ui-plan.md#15-배경효과-옵션의-오른쪽-패널-통합)

## 변경

상단에 있던 배경·효과 옵션과 설명을 이미지 오른쪽의 기존 설정 패널로 옮겼다. 배경의 종류·배경색·보조 색상, 여백, 모서리 반경, 그림자의 흐림·불투명도는 이름 아래에 입력칸을 두고 패널 폭에 맞춰 배치한다.

배경·효과를 선택하면 상단 옵션 행을 숨기고, 일반 도구로 전환하면 기존 자동 줄바꿈 옵션 행을 다시 표시한다. 효과 목록의 검색·목록·개별 설정은 유지한다. 목록이 없는 도구에서는 목록 행의 높이를 없애고 설정을 위에서부터 보여 준다. 긴 설정은 패널 내부에서 세로로 스크롤하며 적용·취소 버튼은 아래에 둔다.

옵션 생성 위치와 설정 공간 배분만 변경했다. 기존 엔진 옵션·값 보존·미리보기·적용·취소 경로를 사용한다. 제품 수정 파일은 `src/EzShot.App/Views/ImageEditorWindow.Ui.cs`와 `src/EzShot.App/Views/ImageEditorWindow.xaml`이다. 기존 다른 작업의 미커밋 변경은 보존했다.

## 검증

| 항목 | 결과 |
| --- | --- |
| 기존 편집기 관련 검사 | 43개 통과, 실패·건너뜀 0 |
| 기존 숨김 WinUI 검사 | 30개 도구를 포함한 63개 시나리오·731개 단계 통과, 종료 코드 0 |
| 검사 대상 동일성 | 게시본과 검사 폴더의 DLL·PRI·XBF 565개 해시 일치 |
| 앱 게시 | Release x64 자체 포함 게시 성공 |
| 기존 게시본 보호 | 이전 충돌 수정본·ShareX 연결본·UI 전용본의 DLL·PRI·편집창 XBF 9개 해시 모두 보존 |

새로운 배치 전용 검사는 추가하지 않았다. 기존 숨김 검사는 실제 제품 DLL·XAML과 UI 큐에서 도구·적용·취소·이력 경로를 확인한다. 실제 전경 화면의 시각 검수, 물리 입력, 색상 선택 팝업과 모든 효과 매개변수 조합을 검사한 것은 아니다. 사용자 창을 활성화하거나 기존 앱을 종료하지 않았다. 임시 디버그 코드·로그를 추가하지 않았다.

결과는 `output/editor-effects-panel-20260910/`의 `editor-ui.trx`, `app-publish.log`, `protected-before.json`, `protected-after.json`, `winui.log`에 있다. 숨김 검사 결과는 `artifacts/validation/editor-effects-panel-winui-01/`의 `results.json`, `execution.json`, `product-hashes.json`에 있다.

## 실행

기존 EzShot이 실행 중이면 트레이에서 종료한 뒤 새 경로로 실행한다.

```powershell
Start-Process -FilePath "E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-sharex-effects-panel\EzShot.App.exe"
```

설치 파일·대응 소스 ZIP은 생성하지 않았고 커밋·푸시도 수행하지 않았다.
