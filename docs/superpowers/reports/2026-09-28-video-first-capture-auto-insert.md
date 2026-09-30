# 첫 캡처 영상의 타임라인 자동 배치

작성일: 2026-09-28

## 동작

캡처가 정상 종료되어 영상 목록에 등록되면, 현재 타임라인이 비어 있는 경우 방금 캡처한 영상 전체를 0초부터 자동 배치한다. 연결 오디오와 원본 크기·프레임률을 기존 삽입 경로로 반영하고, 새 클립을 선택한 편집본 미리보기를 표시한다. 자동 저장과 한 번의 실행 취소를 지원한다.

기존 클립이 하나라도 있으면 새 캡처는 목록에만 추가하며 현재 타임라인·배율·재생 시각·이력을 유지한다. 클립을 모두 삭제하거나 새 편집을 시작해 타임라인을 비웠다면 다음 캡처를 다시 자동 배치한다. 일반 편집창 열기, 외부 영상 가져오기, 목록 클릭에서는 자동 배치하지 않는다. 빈 프로젝트를 닫았다 열어도 목록의 예전 영상을 임의로 넣지 않는다.

## 구현

- `RecordingPage.StopRecordingAsync`가 녹화 등록 후 자동 배치를 명시해서 편집창을 연다.
- `VideoEditorWindow.ShowAsync`는 선택 인자로 캡처 진입을 구분한다. 기존 호출은 일반 열기 동작을 유지한다.
- `PrepareToShowAsync`가 작업 복원을 먼저 마치고 편집 가능 상태와 빈 타임라인 여부를 검사한다. 자동 배치는 기존 `InsertVideoAsync`를 사용한다.
- 자동 배치된 상태에서도 수동 드래그를 요구하던 녹화 완료 안내를 수정했다.

## 검증과 한계

Release x64 자체 포함 개발 앱 빌드와 숨김 앱 검사 130단계를 통과했다. 첫 영상의 전체 구간·0초 시작·트랙·캔버스·프레임률·선택·저장, 같은 영상 중복 진입, 두 번째 캡처의 편집 보존, 저장 복원, 빈 프로젝트 재열기, 자동 배치 실행 취소를 확인했다. 기존 다중 트랙 편집·재생·단축키·스냅·패널 높이와 반복 창 수명 검사도 통과했다.

검사는 합성 영상이 등록된 별도 보관소에서 창 표시 준비 경로를 직접 호출했다. 실제 화면 녹화 시작·종료 및 전경 입력은 실행하지 않았다. 사용자 작업 화면과 보관소를 조작하지 않았으며 제품 DLL·PRI·XBF 566개의 검사 복사 전후 해시가 일치했다.

- 개발 앱: `artifacts/dev/EzShot-video-first-capture/EzShot.App.exe`.
- 빌드 로그: `artifacts/validation/video-first-capture-build.log`.
- 숨김 검사: `artifacts/validation/video-first-capture-ui-01/results.json`.
- 제품 동일성 검사: `artifacts/validation/video-first-capture-ui-01/execution.json`.
- 기능 구현 단계에서는 설치 파일을 갱신하지 않았으며, 후속 요청으로 [자동 배치 포함 설치 파일](2026-09-28-installer-first-capture.md)을 생성했다.

기존 EzShot을 트레이에서 종료한 뒤 개발 앱을 실행한다.

```powershell
& "E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-video-first-capture\EzShot.App.exe"
```
