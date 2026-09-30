# 타임라인 전체 영역의 자르기 가이드선

작성일: 2026-09-28

## 확인과 변경

기존 자르기 안내는 캔버스의 포인터 이동 이벤트에서만 갱신했고, 마우스 아래 실제 클립을 찾지 못하면 숨겼다. 표시 높이도 해당 클립의 트랙 한 줄로 제한했다. 이번 요청에 따라 안내 범위를 타임라인 전체로 넓혔다.

- C 자르기 모드에서 눈금·영상·오디오·트랙 사이 여백·클립이 없는 시간 위에 마우스를 올리면 클릭 없이 노란 세로 가이드선을 표시한다.
- 선은 현재 표시된 타임라인의 전체 높이를 가로지르며 마우스 가로 위치를 따른다. 재생 선 근처에서는 기존 8 DIP 스냅을 적용한다.
- 클립 위에서는 실제 자르기 요청과 같은 시간 계산을 사용한다. 빈 구간에 가이드가 보이더라도 자를 클립을 임의로 생성하거나 다른 트랙의 영상을 자르지 않는다.
- 스크롤 영역의 포인터 진입·이동·이탈을 받아 캔버스 밖 여백에서도 갱신한다. 자식 요소 사이를 오갈 때는 유지하고 헤더·스크롤바·타임라인 밖에서는 숨긴다.
- 마우스가 타임라인에 있는 상태에서 C로 전환하면 저장한 포인터 위치에 즉시 표시한다. 선택 모드에서는 숨기며 편집 취소·창 해제 때 위치도 정리한다.

변경 파일은 `VideoTimelineControl.cs`, `VideoTimelineControl.Snapping.cs`와 관련 숨김 검사이다. 분할 모델·저장 형식은 변경하지 않았다. 처리된 하위 요소 이벤트도 받는 등록 방식은 [Microsoft의 포인터 이벤트 문서](https://github.com/MicrosoftDocs/winapps-winrt-api/blob/docs/microsoft.ui.xaml/uielement_pointermoved.md)를 참고했다.

## 검증

Release x64 자체 포함 개발 빌드와 숨김 앱 검사 143단계를 통과했다. 눈금·영상·오디오·트랙 여백·마지막 클립 이후 시간, 전체 표시 높이, 도구 전환, 헤더·바깥 이탈, 프로젝트 무변경을 확인했다. 기존 분할 시각 스냅·자동 저장·실행 취소·트랙 이동·창 수명 검사도 통과했다.

숨김 XAML 캡처에서 노란 선이 영상과 오디오, 다음 트랙까지 이어지는 것을 확인했다. 제품 DLL·PRI·XBF 566개의 검사 복사 전후 해시가 일치했다. 실제 사용자 화면의 물리 마우스·키보드 입력은 조작하지 않았으며, 포인터 좌표 처리와 렌더링 경로를 숨김 창에서 호출한 검증이다.

- 빌드 로그: `artifacts/validation/video-cut-guide-build.log`
- 숨김 검사: `artifacts/validation/video-cut-guide-ui-01/results.json`
- 제품 동일성: `artifacts/validation/video-cut-guide-ui-01/execution.json`
- 안내선 캡처: `artifacts/validation/video-cut-guide-ui-01/video-cut-guide.png`

## 실행

개발 앱은 `artifacts/dev/EzShot-video-cut-guide/EzShot.App.exe`이다. 이전 트랙 간 이동 기능도 포함한다. 설치 파일은 이번에 갱신하지 않았다. 기존 앱을 트레이에서 종료한 뒤 실행한다.

```powershell
& "E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-video-cut-guide\EzShot.App.exe"
```
