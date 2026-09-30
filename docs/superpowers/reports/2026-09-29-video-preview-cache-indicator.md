# 영상 미리보기 프레임 캐시 표시

## 동작

시간 눈금 바로 아래에 높이 3 DIP의 초록색 바를 추가했다. 현재 편집본과 선택한 미리보기 화질에서 렌더가 완료되어 메모리에 남아 있는 영상 프레임만 표시한다. 연속 프레임은 하나의 구간으로 합치고 미완성 프레임 사이의 빈틈은 유지한다.

메모리 압력과 재생 주변 시간창 변경으로 퇴거한 프레임은 다음 표시 갱신에서 사라진다. 편집본 재구성 시 이전 표시는 즉시 지우고, 새 계획에서도 유효한 캐시가 남아 있다면 다시 표시한다. 화질 변경·빈 프로젝트·창 종료도 반영한다. 원본 탭의 시간은 편집 시간축과 다르므로 원본 탭에서는 바를 숨긴다.

이 바는 현재 재사용 가능한 영상 프레임의 범위다. 오디오 준비 상태나 과거 렌더 이력, 디스크 캐시를 나타내지 않는다. 전체 영상을 미리 렌더하도록 기존 렌더 범위나 메모리 예산을 확대하지 않았다.

## 구현

- `VideoPreviewFrameCache.GetSnapshot`: 같은 잠금에서 계획·변경 번호·완성 프레임 구간을 읽는다. 변경 번호가 같으면 구간 배열을 만들지 않는다. 픽셀 복사·읽기 임대·캐시 적중 통계·LRU 순서에는 영향을 주지 않는다.
- `VideoEditorWindow.CacheIndicator.cs`: 기존 표시 타이머를 사용해 초당 최대 다섯 번 갱신하며 현재 공급자의 계획과 같은 스냅샷만 전달한다. 첫 미디어 준비와 소스 교체는 즉시 반영한다.
- `VideoTimelineControl.CacheIndicator.cs`: 클립·파형과 별도의 입력을 받지 않는 표시 층에서 녹색 사각형을 재사용한다. 캐시 변화로 시간축 전체를 다시 만들지 않는다. 확대와 가로·세로 스크롤에는 시간 눈금과 같은 좌표계를 사용하고 가시 영역만 표시한다.

UI 스레드에서 불필요한 반복 작업을 줄이는 방향은 Microsoft의 [UI 스레드 응답성 지침](https://learn.microsoft.com/en-us/windows/apps/develop/performance/keep-ui-thread-responsive)을 참고했다. 기존 프레임 공급과 출력·저장 API는 유지했다.

## 검증

- 제품 Release 빌드: 경고 0, 오류 0.
- 영상 Core 검사 202개 통과. 신규 검사에서 연속 구간 병합, 미완성 프레임 제외, 분수 프레임률, 퇴거, 부분 편집 무효화, 이전 계획 결과 거부, 화질 변경, 캐시 정리, 사용 통계 보존을 확인했다.
- 제품 파일 566개의 해시가 동일한 별도 숨김 편집창 검사 205단계 통과. 네 화질의 실제 프레임 공급자와 표시 연결, 원본 탭 숨김, 표시 초기화, 시간축 확대·스크롤 정렬, 사각형과 기존 클립·파형 요소 재사용을 확인했다.
- 화면 캡처에서 시간 눈금 아래 초록색 바를 확인했다. 사용자 앱을 조작하거나 검사 창을 전경으로 가져오지 않았다. 숨김 XAML 캡처에는 네이티브 영상 표면이 포함되지 않으므로 영상 자체의 표시 품질은 이 캡처의 검증 대상이 아니다.
- 전체 재생 FPS의 전후 벤치마크는 수행하지 않았다. 이번 변경은 캐시 시각화이며 디코딩 성능을 개선하는 변경은 아니다.

검증 자료:

- `artifacts/validation/video-cache-indicator/build.log`
- `artifacts/validation/video-cache-indicator/core-tests/video-cache-indicator.trx`
- `artifacts/validation/video-cache-indicator-ui-final/results.json`
- `artifacts/validation/video-cache-indicator-ui-final/execution.json`
- `artifacts/validation/video-cache-indicator-ui-final/video-cache-indicator.png`

검사 코드의 `Path` 이름 충돌을 수정한 뒤 숨김 검사 프로젝트를 다시 빌드해 최종 검사를 통과했다. 제품 코드에 진단 로그는 추가하지 않았다.

## 실행

최신 개발 앱: `E:/DEV/DEV_RND/EzShot/artifacts/dev/EzShot-video-cache-indicator/EzShot.App.exe`

```powershell
Start-Process 'E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-video-cache-indicator\EzShot.App.exe'
```

제품 DLL SHA256: `7FB4DEEB9487F0A6EDEB7DCE7D2A91E9BCB88569F364F261652D41D773B399CF`.

실행 중인 앱과 이전 개발 빌드는 보존했다. 설치 파일 및 설치된 앱은 갱신하지 않았다.
