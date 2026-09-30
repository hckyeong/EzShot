# 영상 편집 도구 배치 정리

작성일: 2026-09-25

상태: 구현·개발 EXE 빌드·백그라운드 검증 완료.

## 변경

- X·Y, 너비·높이·크기(%) 입력칸과 해당 입력 전용 처리 코드를 제거했다.
- 비율 유지·원본 크기를 캔버스 정보·배율·화면 맞춤과 같은 상단 도구 줄로 옮겼다.
- 아래 재생 버튼 줄과 12 DIP 간격을 두었다. 재생 위치 슬라이더도 별도 줄로 분리한다.
- 좁은 창에서는 기존 옵션 묶음 단위 줄바꿈을 사용한다.
- 영상 이동·모서리 크기 조절·비율 유지·원본 크기 복원·공간 스냅은 기존 동작을 유지한다. 입력칸을 안내하던 문구는 손잡이 조작 안내로 변경했다.

## 검증

개발 EXE 빌드와 숨김 앱 110단계 검사를 통과했다. 제품 파일 566개의 복사 전후 해시가 일치했다. 기존 자동 검사에서 삭제한 수치 입력에만 의존하던 항목은 제거하고, 배치 캡처는 선택 영상의 옵션을 표시한 상태로 수행했다.

숨김 XAML 캡처에서 수치 입력 제거, 비율 유지·원본 크기의 상단 정렬, 재생 줄 간격을 직접 확인했다. 사용자 화면·포커스와 실행 중인 앱은 조작하지 않았다. 물리 마우스 조작과 캡처에 포함되지 않는 네이티브 영상 표면은 이번 시각 검수 범위에서 제외한다.

[빌드 로그](../../../artifacts/validation/video-toolbar-build.log) · [숨김 앱 결과](../../../artifacts/validation/video-toolbar-ui-01/results.json) · [실행·파일 확인](../../../artifacts/validation/video-toolbar-ui-01/execution.json) · [실제 UI 배치 캡처](../../../artifacts/validation/video-toolbar-ui-01/video-editor-layout.png)

## 실행

설치 파일은 갱신하지 않고 새 개발 폴더에 빌드했다. 기존 EzShot 종료 후 실행한다.

```powershell
& "E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-video-toolbar\EzShot.App.exe"
```
