# 영상 편집기 재생 바·배속 UI 정리

## 변경 범위

- 미리보기 아래의 긴 재생 위치 슬라이더를 제거했다. 재생·이전 프레임·다음 프레임 버튼과 현재/전체 시간 표시는 유지한다. 편집본 탐색은 타임라인 재생 선으로 수행한다.
- 전체 배속 입력, 1배로 복원 버튼, 선택 클립 길이·구간 표시, 구간 입력 버튼을 제거했다.
- 선택 클립 배속 입력을 선택·자르기 바로 오른쪽으로 이동했다. 직접 입력·숫자 드래그, 단일 선택 제한, 뒤쪽 클립 자동 이동, 실행 취소는 기존 동작을 유지한다. 1을 입력하면 선택 클립의 배속이 복원된다.
- 길이·유효 배속 안내는 입력칸 도움말에서 확인할 수 있다. 하단 옵션 줄과 삭제된 컨트롤의 이벤트를 제거하고 타임라인 최소 높이 계산을 조정했다.
- 기존 프로젝트에 저장된 전체 배속과 관련 미디어 계산은 유지한다. 기존 자동 검사에서는 삭제한 UI 대신 프로젝트 설정으로 이전 파일의 호환성을 검증한다.

## 빌드 및 검증

- Release x64 자체 포함 앱 빌드: 경고 0개, 오류 0개.
- 실행 파일: `artifacts/dev/EzShot-video-toolbar-cleanup/EzShot.App.exe`.
- 설치 파일은 갱신하지 않았다. 실행 중인 기존 앱을 종료하거나 수정하지 않았다.
- 빌드 로그: `artifacts/validation/video-toolbar-cleanup/build.log`.
- 숨김 WinUI 편집기 검사 186단계 통과. 선택 클립 배속 입력·뒤쪽 이동·실행 취소, 기본 단축키, 재생·탐색, 패널 높이·작은 창 배치를 확인했다.
- 숨김 XAML 화면에서 재생 위치 슬라이더·하단 옵션 줄 제거와 선택·자르기 옆 배속 입력 배치를 확인했다.
- 검사 결과: `artifacts/validation/video-toolbar-cleanup-ui/results.json`. 검사 실행본과 제품 파일 566개의 해시 일치를 확인했다.
- 화면: `artifacts/validation/video-toolbar-cleanup-ui/video-editor-layout.png`. 영상 출력 표면은 정적 XAML 캡처에 포함되지 않는다. 실제 마우스·키보드 조작과 청감 검수는 수행하지 않았다.
- 제품 DLL SHA-256: `8AAE28B72E15D8C6A76C84BB51DBD5D9C0ACFAE392D1F2DA884C50DAE49FC0C4`.

## 후속 요청: 분할·삭제 버튼 제거

- 도구 모음의 분할·삭제 버튼을 제거했다. 자르기 도구, Ctrl+K 분할, Delete 삭제는 유지한다.
- 삭제한 버튼의 활성 상태 갱신과 기존 검사 참조를 정리했다.
- 후속 개발 앱은 `artifacts/dev/EzShot-video-toolbar-minimal/EzShot.App.exe`이다. Release 빌드는 경고·오류 없이 완료했다.
- 숨김 편집기 186단계를 통과했으며 제품 파일 566개의 해시가 검사 실행본과 일치했다. 정적 XAML 캡처에서도 두 버튼이 제거된 것을 확인했다. 결과와 화면은 `artifacts/validation/video-toolbar-minimal-ui/`에 기록했다.
- 실행 중인 이전 개발 앱은 보존하며 설치 파일은 갱신하지 않는다.

## 실행

트레이에서 기존 앱을 종료한 뒤 다음 명령으로 실행한다.

```powershell
& 'E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-video-toolbar-minimal\EzShot.App.exe'
```
