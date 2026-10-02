# EzShot 문서 정리

2026-10-02 15:57 최신 설치·정리: 녹화 인코더 선택·기억 변경을 포함한 **`artifacts/installer/EzShotSetup.exe`**를 새로 만들었습니다. 대응 소스는 같은 폴더의 `EzShot-Source.zip`입니다. 이전 개발 빌드 3개, 누적 설치·검증·스테이징 및 중간 빌드 파일 17,725개(약 22.06 GiB)를 정리했습니다. 실행 중인 최신 개발 폴더와 정식 게시 폴더, 도구 체인, 소스·문서는 유지합니다. 과거 검증 산출물 경로는 정리됐으며 당시 검증 요약은 문서에 남깁니다. [최신 설치 식별·정리 기록](superpowers/reports/2026-09-28-installer-current-build.md)의 마지막 항목이 현재 배포 기준입니다.

2026-10-02 녹화 인코더 선택·기억 구현: MKV를 유지하고 **NVIDIA → AMD → Intel QSV → MF 소프트웨어** 순서의 실제 저장·디코딩 검사와 성공값 영구 저장을 연결했습니다. 다음 녹화는 기억값으로 직접 시작하며 해상도·FPS·프로필 변경만으로 재검사하지 않습니다. 관련 검사 354개, 숨김 UI 21항목, 실제 FFmpeg 합성 검사 9시나리오를 통과했습니다. **최신 개발 실행 파일은 `artifacts/dev/EzShot-recording-encoder-memory/EzShot.App.exe`입니다.** 설치 파일은 갱신하지 않았으며 Intel 문제 PC의 실녹화 검수는 남아 있습니다. [구현·검증 보고서](superpowers/reports/2026-10-02-recording-encoder-selection-memory.md)와 [계획서](superpowers/plans/2026-10-02-recording-encoder-selection-memory.md)를 참조합니다.

2026-10-02 설치 빌드: 정상 표시를 확인한 `EzShot-unit-region-remote` 개발 빌드를 그대로 자체 포함 설치 파일로 묶었습니다. **최신 설치 파일은 `artifacts/installer/EzShotSetup.exe`**, 대응 소스는 `artifacts/installer/EzShot-Source.zip`입니다. 설치 구성 검사 28개와 개발·게시 파일 835개 동일성을 확인했습니다. 파란 단위영역의 기본 표시·촬영 전 종료 대기가 포함됐으며, 원격 화면에서 빨간 녹화선이 제외되는 기존 동작도 유지됩니다. 설치 프로그램 자체는 실행하지 않았습니다. [설치 식별·검증 기록](superpowers/reports/2026-09-28-installer-current-build.md)의 2026-10-02 항목을 참조합니다.

2026-10-02 단위영역 원격 표시 1차 구현: 파란 선택 창의 캡처 제외 속성을 제거하고 선택 창 종료·합성 반영 뒤 촬영하도록 연결했습니다. **개발 실행 파일은 `artifacts/dev/EzShot-unit-region-remote/EzShot.App.exe`입니다.** 관련 회귀 검사 94개와 화면 밖 실제 창·XAML 픽셀·종료 대기 17개 항목을 확인했습니다. 실제 Parsec 표시와 첫 캡처 픽셀은 미검수이며 빨간 녹화선은 해결되지 않았습니다. 설치 파일은 갱신하지 않았습니다. [구현·검증 보고서](superpowers/reports/2026-10-02-unit-region-remote-visibility-implementation.md)를 참조합니다. 아래 안내 테두리 기록은 각 이전 단계의 이력입니다.

2026-10-02 안내 테두리 수정 계획: 단위영역 선택 창의 캡처 제외 속성을 제거하고 창 종료·합성 반영 뒤에 촬영하도록 하는 [수정 계획서](superpowers/plans/2026-10-02-capture-outline-remote-visibility-fix.md)를 작성했습니다. 원격 표시와 첫 촬영 픽셀 검증을 완료 기준으로 삼고, 빨간 녹화 안내선은 별도 캡처 경로 검증 단계로 다룹니다. 구현 전 계획입니다.

2026-10-02 녹화 테두리와 원격 화면 검토: Windows 캡처 제외 속성이 원격 화면 전송에도 적용될 수 있어 Parsec에서 안내 테두리가 보이지 않는 현상을 설명할 수 있습니다. ShareX·OBS·FFmpeg 공식 소스의 방식과 현재 `gdigrab`의 제약, 대상 창 캡처 대안 및 원인 구분 기준을 [검토 보고서](superpowers/reports/2026-10-02-capture-excluded-outline-review.md)에 정리했습니다. 제품 코드는 변경하지 않았습니다.

이 문서는 `docs/` 아래의 기존 Markdown 문서를 빠르게 찾기 위한 인덱스입니다. 원본 문서는 보존하고, 현재 기준으로 어떤 문서를 먼저 봐야 하는지만 정리합니다.

2026-10-02 단위영역 테두리: 선택 영역 안쪽에 파란 테두리를 표시하고 Windows 캡처 제외 속성을 적용했습니다. **녹화 표시 수정까지 포함한 최신 개발 앱은 `artifacts/dev/EzShot-unit-region-border/EzShot.App.exe`입니다.** 관련 검사 68개와 숨김 제품 창의 경계·캡처 제외·표시 배치 검사가 통과했습니다. 실제 선택 클릭과 캡처 파일의 픽셀 비교는 미검수이며 설치 파일은 갱신하지 않았습니다. [단위영역 수정·검증 기록](superpowers/reports/2026-10-02-unit-region-border-inside-capture-exclusion.md)을 참조합니다.

2026-10-02 녹화 테두리: 빨간 안내 테두리를 녹화 영역 안쪽 6픽셀에 배치하고 Windows 캡처 제외 속성을 적용했습니다. **이번 수정의 개발 앱은 `artifacts/dev/EzShot-recording-border/EzShot.App.exe`입니다.** 관련 검사 46개와 숨김 제품 창의 경계·캡처 제외 설정 검사가 통과했습니다. 실제 녹화 파일의 제외 여부는 미검수이며 설치 파일은 갱신하지 않았습니다. [수정 내용과 검증 범위](superpowers/reports/2026-10-02-recording-border-inside-capture-exclusion.md)를 참조합니다.

2026-10-01 설치 빌드: 영상·효과 조각 클립보드와 이동 안내 보정까지 포함한 현재 작업 트리를 `artifacts/installer/EzShotSetup.exe`로 새로 생성했습니다. 설치용 앱의 숨김 검사와 설치 구성 검사 28개가 통과했고 게시 파일 835개를 해시로 확인했습니다. 대응 소스는 `artifacts/installer/EzShot-Source.zip`입니다. 실제 설치와 실행 중인 개발 앱 종료는 하지 않았습니다. [설치 빌드·검증 기록](superpowers/reports/2026-09-28-installer-current-build.md)의 2026-10-01 항목을 참조합니다. 아래의 설치 미갱신 설명은 각 개발 작업 당시 이력입니다.

영상·효과 조각 클립보드: **Ctrl+C 복사, Ctrl+X 잘라내기, Ctrl+V 붙여넣기**와 타임라인의 `편집` 메뉴를 추가했습니다. 선택한 조각만 현재 재생 위치의 새 레이어로 붙이고 원본 구간·배속·배치·효과 속성을 보존합니다. 텍스트 입력 중에는 텍스트 단축키를 우선합니다. 복사본은 같은 편집창에서 사용하며 창을 닫으면 해제됩니다. **최신 개발 앱은 `artifacts/dev/EzShot-video-layer-clipboard/EzShot.App.exe`입니다.** Release 빌드 경고·오류 0개, 모델 검사 11개와 숨김 편집창의 단축키·이력·입력 보호를 통과했습니다. [상세 동작과 검증 범위](superpowers/reports/2026-09-30-video-effects-layer-ui-revision.md)를 참조합니다. 설치 파일은 갱신하지 않았습니다.

효과 이동 예정 막대 수정: 단독 효과를 아래로 옮길 때 원래 빈 행이 제거되는 높이를 안내에도 반영합니다. 이동 시작 시각은 확정과 같은 출력 프레임에 맞춰 가로 오차도 제거했습니다. 숨김 제품 검사 7가지에서 세로 위치·시작·끝과 현재 재생 시각 유지를 확인했습니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-effect-drag-preview/EzShot.App.exe`이며 위 최신 개발 앱에도 포함됩니다. Release 빌드 경고·오류 0개이며 설치 파일은 갱신하지 않았습니다. [원인과 검증 기록](superpowers/reports/2026-09-30-video-effects-layer-ui-revision.md)을 참조합니다.

재생 위치 유지: 구간 밖 소스·효과 선택, 영상 삽입, 텍스트 재편집으로 재생 선이 자동 이동하지 않습니다. 정지 상태의 캔버스 조작도 현재 시간을 미리보기 FPS 경계로 바꾸지 않습니다. 직접 탐색·프레임 이동·정상 재생은 유지하며, 삭제·트림 등으로 전체 길이가 짧아지는 경우의 끝 범위 보정은 기존대로입니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-keep-playhead/EzShot.App.exe`이며 위 최신 개발 앱에도 포함됩니다. 설치 파일은 갱신하지 않았습니다.

재생 위치 검증: Release 빌드 경고·오류 0개. 숨김 제품 창에서 소스·효과 선택·비활성 텍스트 수정, 영상 삽입·실행 취소·다시 실행, 원본 보기에서 편집본 복귀, 미리보기 원본·24·10 FPS의 조작·화면 이동에서 현재 시간 유지를 확인했습니다. 직접 탐색·프레임 이동과 기존 텍스트 더블클릭, 6가지 FPS·시간 조건에서 일곱 효과의 생성 시간 및 실제 사각형·텍스트 픽셀도 통과했습니다. 결과는 `artifacts/validation/video-keep-playhead-probe/results.json`이며 물리 입력은 주입하지 않았습니다.

타임라인 더블클릭 구분: 왼쪽 효과 이름 영역에서만 접고 펼칩니다. 텍스트 효과 막대는 해당 조각의 내용을 캔버스에서 수정합니다. 당시 포함됐던 효과 시작으로 자동 이동은 위 재생 위치 유지 변경으로 제거됐습니다. 다른 효과 막대·빈 구간·접힌 요약 막대는 더블클릭으로 접거나 펼치지 않습니다. 표시 토글과 컷·드래그 동작을 유지합니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-timeline-text-edit/EzShot.App.exe`이며 위 최신 개발 앱에도 포함됩니다. 설치 파일은 갱신하지 않았습니다.

타임라인 재편집 검증: Release 빌드 경고·오류 0개. 숨김 제품 창에서 이름 영역 접기·요약 이름 펼치기, 막대 요청을 통한 텍스트 수정과 자동 시각 이동, 같은 트랙 조각의 독립 수정·실행 취소, 입력 제외 영역과 기존 캔버스 재편집을 확인했습니다. 결과는 `artifacts/validation/video-timeline-text-edit-probe/results.json`이며 물리 마우스 입력은 주입하지 않았습니다.

영상 텍스트 재편집: 선택 모드 또는 텍스트 도구에서 캔버스의 기존 텍스트를 더블클릭하면 내용을 직접 수정합니다. 텍스트 도구에서도 기존 글자는 선택·이동을 우선하며 빈 공간에서 새 텍스트를 생성합니다. Enter 확정·Shift+Enter 줄바꿈·Esc 취소와 효과의 식별자·트랙·표시 시간을 유지합니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-text-doubleclick/EzShot.App.exe`이며 위 최신 개발 앱에도 포함됩니다. 설치 파일은 갱신하지 않았습니다.

텍스트 재편집 검증: Release 빌드 경고·오류 0개. 숨김 WinUI 창에서 첫 클릭·두 번째 클릭 처리와 재편집 진입, 여러 줄 내용 확정, 한 번의 실행 취소, 취소, 기존 글자 이동, 빈 공간 신규 생성, 겹친 도형·숨김·표시 구간 밖·다른 도구의 입력 보호를 확인했습니다. 결과는 `artifacts/validation/video-text-doubleclick-probe/results.json`입니다. 사용자 화면을 방해하지 않도록 물리 마우스 더블클릭은 주입하지 않았습니다.

영상 효과 시작 시각: 새 효과 생성 전에 미리보기 표시 시각을 고정하고, 프로젝트 기준 한 프레임 앞에서 시작하도록 변경했습니다. 시작점은 0초로 제한하며 기존 끝 시각 계산을 유지합니다. 기존 저장 효과는 변경하지 않습니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-effect-start/EzShot.App.exe`이며 위 최신 개발 앱에도 포함됩니다. 설치 파일은 갱신하지 않았습니다.

시작 시각 검증: Release 빌드 경고·오류 0개. 숨김 창에서 0초·첫 프레임·중간·끝 시각과 출력 24·30·60·30000/1001 FPS, 미리보기 원본·24·10 FPS를 조합한 6조건에서 일곱 효과의 생성 시각을 확인했습니다. 각 조건의 확정 사각형과 텍스트는 제품 프레임 공급자의 실제 픽셀로도 표시를 확인했습니다. 결과는 `artifacts/validation/video-effect-start-probe/results.json`입니다. 효과를 만든 뒤 표시 시각을 앞쪽 프레임에 맞추던 순서를 수정했으며 렌더러의 기존 효과 활성 경계는 변경하지 않았습니다.

영상 효과 활성 표시: 그리기 버튼과 목록의 선택 도구, 모자이크·흐림 버튼은 활성 상태에서 파란 테마 강조색을 표시합니다. 마우스 올림·누름에도 강조색을 유지하고 해제하면 기본 테마로 돌아갑니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-active-tools/EzShot.App.exe`이며 위 최신 개발 앱에도 포함됩니다. 설치 파일은 갱신하지 않았습니다.

활성 표시 검증: Release 빌드 경고·오류 0개. 숨김 제품 창에서 일곱 도구의 활성 스타일·해제 복귀와 기본·마우스 올림·누름 상태 21개 캡처를 확인했습니다. 그리기·모자이크 화면을 직접 검수했으며 결과는 `artifacts/validation/video-active-tools-probe/results.json`에 보존했습니다. 초기 검사에서 확인한 내부 기본 스타일 조회 오류는 해당 참조를 제거하여 해결했습니다. 이번 검증은 버튼 표시 범위이며 아래에 기록한 별도 창 수명 문제는 해결 범위에 포함되지 않습니다.

영상 효과 연속 그리기: 사각형·원·직선·화살표·텍스트·모자이크·흐림은 한 번 확정해도 도구가 유지됩니다. Esc, 같은 도구 재선택 또는 선택 버튼으로 해제하며, 텍스트는 다음 입력 내용을 비웁니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-sticky-tools/EzShot.App.exe`이며 위 최신 개발 앱에도 포함됩니다. 설치 파일은 갱신하지 않았습니다.

연속 그리기 검증: Release 빌드 경고·오류 0개. 숨김 검사 두 차례에서 여섯 도구의 연속 생성, 같은 버튼·Esc·선택 버튼 해제, 텍스트 도구 유지·다음 내용 초기화 및 기존 효과 재편집을 확인했습니다. 전체 검사에서는 1차 창 종료 중 프로세스 핸들 오류와 닫기 시간 초과, 2차 창 반복 생성 중 미리보기 준비 시간 초과가 발생했으므로 전체 통과로 판정하지 않습니다. 결과는 `artifacts/validation/video-sticky-tools-ui-01/results.json`, `artifacts/validation/video-sticky-tools-ui-02/results.json`에 보존했습니다. 이번 변경에서는 디코더·창 수명 처리 코드를 수정하지 않았습니다.

영상 캔버스 조작 성능 개선: [계획](superpowers/plans/2026-09-30-video-canvas-interaction-performance.md)에 따라 조작 중 공급 보류, 원본 프레임 재사용, 변경 타일·필터 영역 합성, 표시 자원과 가이드 재사용을 구현했습니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-interaction/EzShot.App.exe`이며 위 최신 개발 앱에도 포함됩니다. 큰 영역의 중첩 필터는 아직 성능 목표에 미달합니다. 조건별 측정과 남은 범위는 [구현·검증 보고서](superpowers/reports/2026-09-30-video-canvas-interaction-performance.md)를 참조하세요. 설치 파일은 갱신하지 않았습니다.

타임라인 조작 UI 변경: 선택 클립 배속은 타임라인 아래에 유지하고 효과 접기 버튼은 제거했습니다. 효과 행이나 이름을 더블클릭하면 한 줄로 접히고, 요약 줄을 더블클릭하면 펼쳐집니다. 컷 도구에서는 효과 막대의 자르기가 우선하며 효과 이름과 요약 줄에서는 접기·펼치기를 사용할 수 있습니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-effects-doubleclick/EzShot.App.exe`였으며 위 최신 개발 앱에도 포함됩니다. [동작과 검증](superpowers/reports/2026-09-30-video-effects-layer-ui-revision.md)을 참조합니다. 설치 파일은 갱신하지 않았습니다.

영상 목록의 새 소스를 기존 트랙에 처음부터 삽입할 수 있도록 수정했습니다. 행 내부의 빈 공간·클립 끝에는 같은 트랙으로, 행 경계나 효과 행에는 새 영상 레이어로 들어갑니다. 스냅·자동 저장·한 번의 실행 취소를 유지합니다. **최신 개발 앱은 `artifacts/dev/EzShot-video-track-insert/EzShot.App.exe`입니다.** [동작과 검증](superpowers/reports/2026-09-28-video-track-move.md)을 참조합니다. 설치 파일은 갱신하지 않았습니다.

영상 효과 후속 개편: [실시간 표시·혼합 레이어·UI 수정 계획](superpowers/plans/2026-09-30-video-effects-layer-ui-revision.md)에 따라 영상·효과의 공통 위아래 순서, 효과 한 줄 요약 접기, 통합 그리기 목록, 드래그 중 실제 합성 표시를 반영했습니다. 도형을 그리는 동안만 선택 장식을 숨기며 확정 뒤 사각형 크기와 직선·화살표 양 끝점을 다시 조절합니다. RAM은 `설정 → RAM 캐시`, FPS는 미리보기 해상도 옆으로 이동했습니다. 효과 행·막대·글자를 28·20·11로 축소했고 효과 표시·타원 영역·복제·삭제 버튼과 캔버스 배율 숫자를 제거했습니다. 효과 설정은 캔버스 최상단의 어두운 테마 설정 바로 옮겼습니다. 캔버스 조작 줄은 재생·배율·미리보기/FPS 순서로 묶고 세로 구분선을 넣었습니다. 같은 원본의 분할 조각도 컷 단위로 선택 테두리를 표시합니다. **최신 개발 앱은 `artifacts/dev/EzShot-video-cut-selection/EzShot.App.exe`입니다.** 설치 파일은 갱신하지 않았습니다. [후속 구현·검증 보고서](superpowers/reports/2026-09-30-video-effects-layer-ui-revision.md)를 참조합니다.

영상 독립 효과 트랙 최초 구현: [도형·효과 타임라인 구현 계획](superpowers/plans/2026-09-30-video-independent-effects-timeline.md)에 따라 사각형·원·직선·화살표·텍스트·모자이크·흐림과 배경색을 추가했습니다. **효과 막대 28 DIP·행 36 DIP**에서 독립 시간·컷·스냅·이동·트림·순서를 편집하며 미리보기와 MP4/GIF 출력에 함께 적용합니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-effects/EzShot.App.exe`입니다. 검사 결과와 성능·확인 범위는 [최초 구현 보고서](superpowers/reports/2026-09-30-video-independent-effects-implementation.md)를 참조합니다.

영상 삽입 도구 선행 검토: 도형·화살표·원·텍스트·배경색 및 모자이크·흐림의 재사용 범위와 렌더·캐시 영향은 [추가 검토서](superpowers/reports/2026-09-30-video-insertion-tools-review.md)에 보존합니다. 해당 검토의 클립 종속 효과 권고는 위 독립 효과 트랙 계획으로 대체됐습니다.

영상 미리보기 FPS 이전 변경: 상단에서 원본·60·30·24·15·10을 선택하거나 1~120을 직접 입력할 수 있습니다. 렌더·캐시·재생기에 동일한 FPS 상한을 적용하고 내보내기 FPS와 영상 길이를 유지합니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-preview-fps/EzShot.App.exe`였으며 위 최신 개발 앱에도 포함됩니다. Core 251개·설정 26개·숨김 UI 226단계를 통과했습니다. 설치 파일은 갱신하지 않았습니다. [구현·검증 기록](superpowers/reports/2026-09-29-video-preview-fps.md)을 참조합니다.

영상 RAM 누적 캐시 구현: [상단 RAM 비율 설정·공유 예산·연속 렌더·편집창 종료 해제](superpowers/plans/2026-09-29-video-preview-ram-budget-accumulation.md)를 구현했습니다. 상단 기본 20% 입력·저장, 물리·커밋 여유를 고려한 공통 예산, 위치 이동 후 캐시 보존, 128개를 넘는 연속 렌더와 종료 후 실제 메모리 반환을 지원합니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-ram-cache/EzShot.App.exe`였으며 위 최신 개발 앱에도 포함됩니다. Core 241개·설정 18개·숨김 UI 207단계, 약 25.44GiB 캐시 종료 3회와 20회 반복 반환 검사를 통과했습니다. 설치 파일은 변경하지 않았습니다. 대량 종료의 수집 지연과 검증 범위는 [구현 보고서](superpowers/reports/2026-09-29-video-preview-ram-budget-implementation.md)를 따릅니다.

영상 캐시 표시 이전 변경: 시간 눈금 아래에 렌더 완료되어 메모리에 남은 프레임 구간을 초록색 바로 표시합니다. 퇴거·편집·화질 변경을 반영하며 캐시 표시 갱신은 클립·파형 전체를 다시 그리지 않습니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-cache-indicator/EzShot.App.exe`였으며 위 최신 개발 앱에도 포함됩니다. Release 빌드, 영상 Core 202개와 숨김 편집기 205단계를 통과했습니다. 설치 파일은 갱신하지 않았습니다. [구현·검증 기록](superpowers/reports/2026-09-29-video-preview-cache-indicator.md)을 참조합니다.

영상 캔버스 자르기 변경: 기존 타임라인 자르기를 **컷**으로 바꾸고 별도 **자르기** 토글을 추가했습니다. 켜진 상태의 테두리 조절은 영상 배율을 유지하며 원본 영역만 자릅니다. 원본 범위 복원·실행 취소·자동 저장·내보내기를 지원합니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-canvas-crop/EzShot.App.exe`였으며 위 최신 개발 앱에도 포함됩니다. Release 빌드, Core 198개와 후속 자르기 전용 22개, Infrastructure 86개, 숨김 편집기 195단계를 통과했습니다. 실제 미리보기 네 화질과 내보내기 두 배율의 원본 영역 픽셀을 대조했습니다. 설치 파일은 갱신하지 않았습니다. [구현·검증 기록](superpowers/reports/2026-09-29-video-canvas-crop.md)을 참조합니다.

영상 편집 UI 정리: 긴 재생 위치 바, 전체 배속·복원 버튼·구간 입력·하단 옵션 줄을 제거하고 선택 클립 배속 입력을 도구 모음으로 이동했습니다. 후속 요청으로 분할·삭제 버튼도 제거했으며 Ctrl+K·Delete 단축키는 유지합니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-toolbar-minimal/EzShot.App.exe`였고 위 최신 자르기 빌드에도 포함됩니다. [변경·검증 기록](superpowers/reports/2026-09-29-video-toolbar-cleanup.md)을 참조합니다.

영상 미리보기 구현: [백그라운드 렌더·메모리 캐시 계획](superpowers/plans/2026-09-29-video-preview-background-frame-cache.md)을 구현했습니다. 비동기 파이프, 바이트 제한 LRU, 주변 구간 선행 렌더·중복 요청 통합, 부분 무효화·버퍼 수명 관리를 적용했습니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-preview-cache/EzShot.App.exe`였으며 위 최신 UI 빌드에도 포함됩니다. 기존 문제 영상의 1/1 재생 세 번 모두 초기 2초 이후 버퍼링 0회였고 Core 177개·숨김 편집기 186단계·고해상도 원본 42조건을 확인했습니다. 설치 파일은 갱신하지 않았습니다. 메모리 예산·측정 조건·남은 한계는 [구현 보고서](superpowers/reports/2026-09-29-video-preview-background-frame-cache-implementation.md)를 따릅니다.

영상 목록 삭제 이전 변경: 목록에서 선택 후 Delete를 누르면 확인창·휴지통 없이 앱 보관 영상과 연결 오디오를 영구 정리합니다. 외부 파일은 목록에서만 제거하고 현재 편집·실행 취소/다시 실행·보관 프로젝트·출력에 필요한 원본은 보호합니다. 당시 개발 앱은 `artifacts/dev/EzShot-video-list-delete/EzShot.App.exe`였습니다. 저장소 검사 31개와 숨김 앱 186단계를 통과했으며 설치 파일은 갱신하지 않았습니다. [동작·검증 기록](superpowers/reports/2026-09-29-video-library-delete-shortcut.md)을 참조합니다. 이 변경은 위 최신 미리보기 개발 앱에도 포함되어 있습니다.

영상 편집 최신 구현: 클립별 배속·같은 트랙 뒤쪽 자동 이동, 1/1·1/2·1/4·1/8 미리보기, 캔버스 복수 선택·그룹 이동/크기 조절, 상세 파형·기본 접힘·음소거 수평선을 적용했습니다. **최신 개발 앱은 `artifacts/dev/EzShot-video-enhancements/EzShot.App.exe`입니다.** 설치 파일은 갱신하지 않았습니다. 관련 검사 278개·숨김 앱 180단계와 실제 디코더 24조합 측정 결과는 [구현 보고서](superpowers/reports/2026-09-29-video-editor-enhancements.md)를 참조합니다.

설계와 변경 범위는 [클립별 배속 계획](superpowers/plans/2026-09-29-video-per-clip-speed.md), [미리보기·복수 선택·파형 계획](superpowers/plans/2026-09-29-video-preview-selection-waveform.md)에 기록했습니다. 구현 검증에서 확인한 음향 경계 오차를 줄이기 위해 개별×전체 실효 배속을 한 번 적용한 뒤 혼합하는 방식으로 오디오 설계를 보완했습니다.

영상 크기 조절 최신 변경: 각 변 중앙 핸들은 비율 유지·Shift와 관계없이 너비 또는 높이만 조절합니다. 모서리와 중앙 핸들 모두 주변 영상의 경계·중심 스냅과 Ctrl 임시 해제, Alt 중심 조절을 지원합니다. 개발 앱은 `artifacts/dev/EzShot-video-resize-handles/EzShot.App.exe`이며 설치 파일은 갱신하지 않았습니다. 단위 검사 116개·숨김 앱 147단계와 범위는 [손잡이·크기 스냅 보고서](superpowers/reports/2026-09-28-video-resize-handles-snapping.md)를 참조합니다.

자르기 가이드 최신 변경: C 자르기에서 클립·오디오·빈 구간을 포함한 타임라인 전체에 마우스를 올리면 전체 높이의 가이드선이 표시됩니다. 재생 시각 스냅을 유지하고 타임라인 밖에서는 숨깁니다. 개발 앱은 `artifacts/dev/EzShot-video-cut-guide/EzShot.App.exe`이며 설치 파일은 갱신하지 않았습니다. 숨김 앱 143단계와 배치 확인 결과는 [가이드선 보고서](superpowers/reports/2026-09-28-video-cut-guide-hover.md)를 참조합니다.

클립 위아래 이동 최신 변경: 영상·연결 오디오를 기존 트랙으로 옮기거나 트랙 사이 경계에 놓아 별도 트랙으로 분리할 수 있습니다. 목적 트랙의 빈 구간 안내, 분할 조각의 독립 배치, 자동 저장·실행 취소를 지원합니다. 개발 앱은 `artifacts/dev/EzShot-video-track-move/EzShot.App.exe`이며 설치 파일은 갱신하지 않았습니다. 단위 검사 86개·숨김 앱 141단계와 검증 범위는 [트랙 이동 보고서](superpowers/reports/2026-09-28-video-track-move.md)를 참조합니다.

첫 캡처 자동 배치 최신 변경: 캡처 완료 시 타임라인이 비어 있으면 방금 캡처한 전체 영상을 0초에 배치하고 편집본을 표시합니다. 기존 클립이 있으면 현재 편집을 유지하고 목록에만 추가합니다. 이 변경을 포함한 최신 설치 파일은 `artifacts/installer/EzShotSetup.exe`, 대응 소스는 `artifacts/installer/EzShot-Source.zip`입니다. 개발 앱은 `artifacts/dev/EzShot-video-first-capture/EzShot.App.exe`입니다. 숨김 검사 130단계와 동작 범위는 [기능 보고서](superpowers/reports/2026-09-28-video-first-capture-auto-insert.md), 최신 설치 식별·검증은 [설치 보고서](superpowers/reports/2026-09-28-installer-first-capture.md)를 참조합니다. 실제 설치는 실행하지 않았습니다.

2026-09-28 앞선 설치 빌드: 미리보기·타임라인 높이 조절, 재생 선·자르기 시간 스냅, 영상 편집 기본 단축키까지 설치 EXE에 포함했습니다. 당시 설치 구성 검사 28개와 숨김 영상 편집기 검사 125단계를 통과했습니다. 아래 설치 미갱신 설명은 각 작업 당시의 기록이며, [앞선 설치 보고서](superpowers/reports/2026-09-28-installer-current-build.md)의 파일은 위 첫 캡처 자동 배치 설치본으로 갱신됐습니다.

영상 단축키 최신 변경: Space 재생·일시정지, C 자르기, V 선택, Ctrl+K 분할, Ctrl+Z 실행 취소, Ctrl+Shift+Z 다시 실행을 자식 컨트롤보다 먼저 처리합니다. 입력칸·메뉴의 자체 키는 보호하고 도움말에 키 조합을 표시합니다. 개발 EXE는 `artifacts/dev/EzShot-video-shortcuts/EzShot.App.exe`이며 설치 파일은 갱신하지 않았습니다. 숨김 앱 125단계 검증과 범위는 [기본 단축키 보고서](superpowers/reports/2026-09-27-video-default-shortcuts.md)를 참조합니다.

시간 스냅 최신 변경: 재생 선의 클릭·드래그를 모든 트랙의 실제 클립 경계에 맞추고, C 자르기는 현재 시각에 붙은 예정선과 정확한 시각 분할을 제공합니다. 기존 스냅 버튼으로 함께 전환합니다. 개발 EXE는 `artifacts/dev/EzShot-video-time-snap/EzShot.App.exe`이며 아래 설치 파일에는 이번 변경이 포함되지 않습니다. 단위 57개·숨김 앱 122단계 검증은 [재생 선·자르기 스냅 보고서](superpowers/reports/2026-09-27-video-playhead-razor-snapping.md)를 참조합니다.

미리보기·타임라인 높이 조절 최신 변경: 미리보기 바로 아래 손잡이를 위아래로 끌어 두 패널의 높이를 나눕니다. 최소 높이와 기존 배율·편집 상태를 유지하며, 작은 창에서는 필요한 만큼만 스크롤합니다. 개발 EXE는 `artifacts/dev/EzShot-video-panel-height/EzShot.App.exe`이고 아래 설치 파일에는 이번 변경이 포함되지 않습니다. 숨김 앱 119단계 검증과 배치 캡처는 [높이 조절 보고서](superpowers/reports/2026-09-25-video-panel-height.md)를 참조합니다.

2026-09-25 설치 빌드 완료: 현재까지의 영상·이미지 편집 및 Windows 세션 정리 변경을 설치 EXE로 묶었습니다. 최신 배포 경로는 `artifacts/installer/EzShotSetup.exe`, 실행 앱은 `artifacts/publish/EzShot-win-x64-portable/EzShot.App.exe`입니다. 이전 빌드 69개 폴더를 정리했으며 아래 개발 EXE 경로와 설치 미갱신 설명은 각 작업 당시의 이력입니다. 이미지 반복 창 생성 검사의 메모리 부족 재현을 포함한 검증 범위와 이전 빌드 정리는 [설치 빌드 보고서](superpowers/reports/2026-09-25-installer-build-cleanup.md)를 따릅니다.

Windows 세션 정리 최신 변경: Windows 종료·재시작 뒤 첫 EzShot 실행에서 영상 목록·자동 저장 편집·앱 관리 녹화본·캐시를 정리합니다. 같은 Windows에서의 영상 작업은 유지하며 외부 원본·직접 저장 결과·설정은 보존합니다. 최초 적용은 기존 작업을 유지하고 다음 부팅부터 정리합니다. **최신 개발 EXE는 `artifacts/dev/EzShot-windows-session/EzShot.App.exe`입니다.** 이미지 목록은 기존 메모리 전용 동작을 유지합니다. 이전 문서의 재부팅 후 영구 보관 정책보다 이 기준이 우선합니다. [동작·검증 기록](superpowers/reports/2026-09-25-windows-session-workspace.md)을 참조합니다.

영상 화면 이동 최신 변경: 캔버스 바깥 여백을 왼쪽 버튼으로 드래그하면 보기 위치만 이동합니다. 영상 좌표·크기·배율·선택은 유지하며 모서리 손잡이가 우선합니다. **최신 개발 EXE는 `artifacts/dev/EzShot-video-canvas-pan/EzShot.App.exe`입니다.** 아래 빌드 경로는 이전 단계입니다. [동작·검증 기록](superpowers/reports/2026-09-25-video-canvas-background-pan.md)을 참조합니다.

영상 편집 UI 최신 변경: X·Y·너비·높이·크기 입력을 제거하고 비율 유지·원본 크기를 화면 맞춤 옆 상단 줄로 옮겼습니다. 재생 버튼 줄과 12 DIP 간격을 확보했습니다. **최신 개발 EXE는 `artifacts/dev/EzShot-video-toolbar/EzShot.App.exe`입니다.** 아래 빌드는 이전 단계이며 설치 파일은 갱신하지 않았습니다. [변경·검증 기록](superpowers/reports/2026-09-25-video-editor-toolbar.md)을 참조합니다.

영상 영역 정렬 스냅 최신 변경: 영상 이동 시 다른 활성 영상과 캔버스의 가장자리·중심에 가볍게 붙고 안내선을 표시합니다. 화면 기준 6 DIP 흡착·10 DIP 해제, Ctrl 임시 해제와 Shift 축 고정을 적용했습니다. **최신 개발 EXE는 `artifacts/dev/EzShot-video-spatial-snap/EzShot.App.exe`입니다.** [구현·검증 기록](superpowers/reports/2026-09-25-video-placement-snapping.md)을 참조합니다. 아래 다중 트랙 빌드 경로는 이전 단계이며 설치 파일은 갱신하지 않았습니다.

다중 영상 합성 최신 구현: [동시 재생·자동 캔버스·영상 크기 조절 계획](superpowers/plans/2026-09-23-video-multitrack-auto-canvas.md)을 서브에이전트 3명과 분담해 구현했습니다. 새 영상마다 독립 트랙을 추가하고, 화면 드롭·이동·모서리/수치 크기 조절·전체 바운드 자동 확장과 축소·순서·음소거를 제공합니다. 공통 시계의 FFmpeg 미리보기와 원본 기반 MP4/GIF 출력을 연결했습니다. 관련 단위 검사 104개, 숨김 앱 109단계, 실제 재생 픽셀 12조합, 출력·오디오 42조건이 통과했습니다. **최신 개발 EXE는 `artifacts/dev/EzShot-video-multitrack/EzShot.App.exe`이며 설치 파일은 갱신하지 않았습니다.** 상세 결과와 미검수 범위는 [다중 트랙 구현 보고서](superpowers/reports/2026-09-23-video-multitrack-implementation.md)를 따릅니다.

영상 목록·단일 타임라인 이전 단계: `codex/video-timeline-editor` 브랜치에서 구현 전 상태를 `a23533d`로 보관하고 디스크 영상 목록·이동·분할·트림·자동 저장·MP4/GIF 출력을 연결했습니다. 소스별 색상·빈 구간·양끝 스냅·시간 눈금 가독성을 이후에 추가했습니다. 당시 관련 단위 검사 62개, 숨김 제품 검사 112단계와 눈금 배치 22조건을 확인했으며 당시 개발 경로는 `artifacts/dev/EzShot-video-ruler/EzShot.App.exe`였습니다. 현재 실행본은 위 다중 트랙 경로를 사용합니다. [이전 구현 결과](superpowers/reports/2026-09-23-video-timeline-implementation.md)와 [초기 계획](superpowers/plans/2026-09-23-video-library-timeline-cut-editor.md)을 보존합니다.

영상 목록·저장 구조 후속 검토: [2026-09-23 검토서](superpowers/reports/2026-09-23-video-library-storage-review.md)에 현재 디스크 임시 녹화 구조, 원본 보관소·목록·타임라인의 분리, 재생 위치 중심 메모리 제한과 오디오·삭제 정책 변경 지점을 기록했습니다. 구체적인 UI·동작과 구현 순서는 위 최신 계획서를 따릅니다.

영상 컷 편집 도입 검토: [2026-09-23 검토서](superpowers/reports/2026-09-23-video-cut-editing-review.md)에 현재 단일 트림 구조, FFmpeg·LosslessCut·MLT·libopenshot 비교, 라이선스·미리보기 제약과 권장 범위를 기록했습니다. 검토 단계이며 제품 코드는 변경하지 않았습니다.

이전 개발 변경: 도구 색상, 배경·그라데이션 색상 선택창과 효과 색상 입력기에 이미지 스포이드를 추가했습니다. 당시 개발 실행 파일은 `artifacts/dev/EzShot-eyedropper/EzShot.App.exe`이며 스포이드 변경은 위 영상 개발 빌드에도 포함됩니다. 설치 파일에는 아직 포함되지 않았습니다. [스포이드 동작·검증 기록](superpowers/reports/2026-09-14-editor-eyedropper.md)을 참조합니다. 아래의 설치·배포 경로는 이전 설치 빌드 기준입니다.

최신 편집 변경: 이미지 전환 시 확인창 없이 현재 편집을 자동 확정하고, 캡처 원본과 확정 결과를 따로 보관합니다. 다시 열면 확정 이미지에서 계속 편집하며 초기화는 캡처 원본으로 돌아갑니다. 이 기능은 최신 설치 파일에도 포함됐습니다. [동작·검증 기록](superpowers/reports/2026-09-14-editor-history-auto-commit.md)을 참조합니다.

최신 설치 파일: 2026-09-14 이미지 전환 자동 확정과 Esc 종료 수정을 포함해 `artifacts/installer/EzShotSetup.exe`를 빌드했습니다. 대응 소스는 `artifacts/installer/EzShot-Source.zip`입니다. 설치 입력 앱의 숨김 검사 1,301단계와 파일 해시 검증을 통과했습니다. 이전 빌드·검사용 출력 83개 폴더를 정리했고 현재 실행 경로는 `artifacts/publish/EzShot-win-x64-portable/EzShot.App.exe`로 통일했습니다. [설치 빌드·정리 기록](superpowers/reports/2026-09-14-installer-history-and-build-cleanup.md)을 참조합니다.

선택 모드 Esc 종료: 다른 도구에서는 Esc로 선택 모드에 돌아오고, 선택 모드에서 다시 누르면 편집창을 닫습니다. 인라인 입력·팝업·진행 중 드래그의 취소와 키 반복 보호는 유지하면서 일반 속성 입력의 단축키 차단보다 Esc를 먼저 처리합니다. 현재 실행 파일은 `artifacts/publish/EzShot-win-x64-portable/EzShot.App.exe`이며 [수정·검증 결과](superpowers/reports/2026-09-14-editor-escape-focus-fix.md)를 참조합니다.

주석·삽입 및 강조·가리기 최적화: [12개 도구의 계획](superpowers/plans/2026-09-11-editor-annotation-emphasis-performance.md)에 따라 주석 부분 표시·영역 효과의 계산과 표시 분리·주변 어둡게 배경 재사용을 구현했습니다. 엔진 730개·관련 Core 59개·최종 숨김 1,268단계 검사가 통과했습니다. 정식 24개 조건의 전후 최종 픽셀이 일치하며, 대표 4K·8장 조건의 12종 반복 표시 완료 p95는 94.5~99.8% 단축됐습니다. 일반 주석의 첫 준비·확정 지연 증가와 기존 빠른 경로의 10% 성능 회귀 기준 확인 미완료를 포함한 한계는 [구현 결과](superpowers/reports/2026-09-11-editor-annotation-emphasis-performance.md)에 기록했습니다. 현재 개발 앱은 `artifacts/publish/EzShot-win-x64-portable/EzShot.App.exe`입니다.

작업 완료 기준: 설치 파일과 대응 소스 묶음은 자동 생성하지 않고 사용자가 명시적으로 요청할 때 빌드합니다. 2026-09-14 요청에 따른 현재 설치 빌드는 완료했습니다. 제품 구현·수정 시 관련 검사와 필요한 앱 빌드는 수행하며, 실행 방법은 PowerShell 명령으로 안내합니다. 이 지침은 2026-09-08의 설치 파일까지 자동 빌드하라는 요청보다 우선합니다. 실제 설치 실행은 별도 요청에 따릅니다.

화면 검증 기준: 사용자 작업 화면을 방해하지 않도록 백그라운드 또는 뒤에 있는 창에서 확인합니다. 검수 창을 전경으로 띄우거나 활성화·복원하지 않으며 사용자 마우스·키보드 포커스를 가져오지 않습니다. 자동 검사·빌드와 포커스를 바꾸지 않는 읽기 전용 화면 확인을 우선하고, 전경 조작이 필요한 확인은 수행했다고 주장하지 말고 미검수 범위로 기록합니다.

최신 숫자 입력: 선 굵기·글자 크기까지 직접 입력·드래그 가능한 숫자 입력으로 통일했습니다. 일반·배경·효과의 모든 숫자 입력에서 클릭 시 나타나는 증감 버튼은 숨겼습니다. 계산·관련 검사 59개, 숨김 WinUI 67개 시나리오·753개 단계를 통과했습니다. 실제 포인터 캡처와 물리 입력 검수는 미실시이며 [숫자 드래그 구현 결과](superpowers/reports/2026-09-10-editor-number-drag.md)에 확인 범위와 실행 명령을 기록했습니다.

최신 옵션 배치: 배경·효과 분류의 옵션과 설명을 상단에서 이미지 오른쪽의 기존 설정 패널로 옮겼습니다. 일반 도구의 상단 자동 줄바꿈은 유지하고 배경·효과 설정은 세로 배치·스크롤과 하단 적용·취소를 사용합니다. 편집기 관련 검사 43개와 숨김 WinUI 63개 시나리오·731개 단계를 통과했습니다. [옵션 패널 통합 결과](superpowers/reports/2026-09-10-editor-effects-panel-options.md)를 참조합니다.

최신 편집기 충돌 수정: 영역 강조·흐림·모자이크·확대의 소수 픽셀 영역 처리와 자르기·중간 구간 제거의 임시 선택 주석 합성에서 재현된 종료를 수정했습니다. 구간 선택 후 방향 변경 시 적용 실패도 재현·수정했습니다. 엔진 532개·Core 편집기 관련 43개 검사, 숨김 WinUI 63개 시나리오·731개 단계가 통과했고 정상 표본 26개의 수정 전후 픽셀이 일치했습니다. 실제 변경·검증 한계는 [충돌 수정 결과](superpowers/reports/2026-09-10-editor-drag-transform-crash-fix-implementation.md), 수정 전 근거는 [드래그·변형 종료 분석](superpowers/reports/2026-09-10-editor-drag-transform-crash-analysis.md)을 참조합니다.

최신 충돌 수정 계획: [드래그·변형 충돌 수정 계획](superpowers/plans/2026-09-10-editor-drag-transform-crash-fix.md)의 미세 효과 영역 유효성 통일, 선택 오버레이와 이미지 합성 분리, 입력 단계별 렌더링·숨김 WinUI·연속 변형 검사와 진단 정리를 완료했습니다. 사용자 요청에 따라 서브에이전트 세 명과 분담했습니다.

캡처 목록 드래그 합성과 네 방향 자동 확장은 현재 개발 수정본과 최신 설치 파일에 포함됩니다. 해당 기능의 [구현 결과와 검증 범위](superpowers/reports/2026-09-11-capture-list-drag-composite.md)를 참조합니다.

현재 개발 폴더의 앱 실행 파일: 충돌 수정·배경 옵션 이동·숫자 드래그 조절·주석 표시 최적화를 포함한 자체 포함 개발 앱은 `artifacts/publish/EzShot-win-x64-portable/EzShot.App.exe`입니다. 기존 게시 폴더와 별도로 Release x64 게시를 완료했습니다. 도구/명령 30개·효과 230개·공통 합성·편집 이력·PNG 출력의 연결 범위는 유지합니다. 실제 한글 입력·모니터 DPI 검수는 미실시이며, 1·1.25·1.5·2배의 좌표 변환과 선택 안내 수치는 숨김 검사로 확인했습니다. 트레이에서 기존 앱을 완전히 종료한 후 최신 경로로 실행해야 합니다. 현재 실행 명령은 [Esc 포커스 수정](superpowers/reports/2026-09-14-editor-escape-focus-fix.md), 최초 연결표와 구현 이력은 [엔진 연결 보고서](superpowers/reports/2026-09-10-sharex-editor-engine-implementation.md)에 있습니다.

별도 앱 빌드 시 `OutputPath`와 `OutDir`을 모두 같은 출력 폴더로 지정하고 대상 프레임워크·런타임의 경로 덧붙이기를 끕니다. `OutDir`만 바꾼 이전 빌드에서는 기본 `bin` 폴더의 XBF도 갱신되는 것을 확인했습니다. 최신 옵션 정정 빌드는 실행 중인 기본 빌드의 DLL·PRI·XBF 해시가 모두 보존됨을 확인했으며 설치 파일은 생성하지 않았습니다.

최신 편집기 구조: ShareX의 편집 상태·도구·이력·효과로 내부를 교체하고 EzShot의 WinUI 통합 결과창을 유지한다. 형광펜·지우개 차이는 ShareX 방식으로 수용한다. 주석 합성은 공통 Skia 합성기로 이식했으며 .NET 10에서 빌드한다. Avalonia 창이나 기존 편집 엔진을 병행하지 않는다. [변경계획서](superpowers/plans/2026-09-10-sharex-editor-engine-ezshot-winui-migration.md)는 `codex/sharex-editor-migration-plan` 브랜치에서 관리한다.

편집기 지침: 선택만 고정·분류별 드롭다운을 유지한다. 기본 및 추가 옵션은 같은 행에서 시작하되 창 너비가 부족하면 이름·입력칸 묶음 단위로 다음 줄에 배치한다. 명시적 요청 시 설치 빌드, 백그라운드 검수, 실행 중 앱 보호, 명시적 요청 시에만 서브에이전트 사용, 계획 파일과 핵심 보고 원칙을 따른다. 실제 엔진 연결표는 구현 보고서에 작성했으며 HTML은 최초 시안으로 보존한다.

최신 편집기 UI: 상단에는 선택과 5개 분류를 표시하고 도구/명령 30개를 중복 없이 제공한다. 그리기는 펜·사각형·원형·직선·화살표 순서이며 텍스트는 주석·삽입에 있다. 각 메뉴는 세로 목록이고 속성·추가 옵션은 너비가 부족하면 자동 줄바꿈한다. 자동 줄바꿈의 관련 검사 43개와 앱 게시를 완료했다. 엔진 연결 시 확인한 무효 옵션 두 개는 제거하고 배경색·선택 주석 순서·한글 인라인 입력·실제 효과 매개변수를 연결했다. [UI 상세계획](superpowers/plans/2026-09-10-sharex-editor-ezshot-ui-plan.md), [최초 비교 HTML](mockups/ezshot-sharex-editor.html), [UI 우선 단계 이력](superpowers/reports/2026-09-10-image-editor-ui-first-implementation.md)을 구분해 참조한다. 이 UI 우선 단계의 설치물은 이력이며 현재 설치 파일은 상단의 최신 배포 기록을 따른다.

최신 GIF 변경: 전체·구간·배속 저장에서 디더링을 꺼 회색 배경의 규칙적인 격자를 제거한다. 관련 자동 검사 68개, 실제 GIF 변환 6건과 Release 빌드를 통과했다. 최신 설치물과 검증 결과는 [GIF 디더링 끄기](superpowers/plans/2026-09-08-gif-dithering-disabled.md)에 기록한다.

최신 녹화 저장 변경: 정상 종료한 시스템 오디오의 실제 기록량이 0이면 영상만 저장한다. 실제 무음 샘플은 유지하며 녹음 오류를 무음으로 처리하지 않는다. 자동 검사 861개와 실제 MP4 변환 9건, Release 빌드를 통과했다. 최신 배포 결과는 [빈 WAV의 영상 전용 저장](superpowers/plans/2026-09-08-empty-system-audio-video-only.md)에 기록한다.

최신 표시 변경: 사용자 후속 요청에 따라 상세 메시지 토글과 진단 영역을 주석 처리해 화면에서 제외했습니다. 표시·복사·자동 노출 코드는 복원 안내와 함께 보관했습니다. 관련 검사 61개와 Release 빌드를 통과했으며 설치 파일·대응 소스 검증 결과는 [상세 진단 UI 주석 보관](superpowers/plans/2026-09-08-scroll-capture-diagnostics-hidden.md)에 기록합니다.

최근 갱신: 2026-09-08. 전체 픽셀 동일 종료를 본문 이동·정지 검증으로 대체하고 마지막 1행 이동까지 반영하도록 수정했습니다. 애매한 후보는 마지막 확정 원시 화면을 유지한 채 휠 없이 한 번 확인합니다. Core 695개·ScrollTarget 78개 검사와 Release x64 빌드를 통과했습니다. 최신 기준은 [본문 이동·종료 구현 결과](superpowers/reports/2026-09-08-scroll-capture-body-motion-and-end-implementation.md)이며 설치 파일과 대응 소스를 생성해 해시 일치를 확인했습니다. 실제 설치와 사용자 페이지 검수는 수행하지 않았습니다.

이전 [복수 구간·부분 블록 계획](superpowers/plans/2026-09-08-scroll-capture-multi-region-block-matching.md)에 따른 기본 ShareX 행 매칭·보완 경로는 기존 공개 API 호환 경로에 보존했습니다. 당시 Core 669개·ScrollTarget 68개 검사와 630쌍 검증, 이전 설치물은 [복수 구간 구현 결과](superpowers/reports/2026-09-08-scroll-capture-multi-region-block-matching-implementation.md)에 기록되어 있습니다.

기존 [ShareX 이식 계획](superpowers/plans/2026-09-08-scroll-capture-sharex-migration.md)에 따른 기본 행 매칭·누적 합성과 종료 시 PNG 한 장 생성은 유지합니다. 원본 픽셀 대조·GPL 고지와 대응 소스 제공의 이력은 [이식 구현 결과](superpowers/reports/2026-09-08-scroll-capture-sharex-migration-implementation.md)에 보존합니다.

후속 수정: 이전 빌드에서 남긴 선택 안내판도 제거해 선택부터 촬영까지 테두리 외 안내창이 나타나지 않도록 변경했습니다. 작은 컨트롤에서는 전체 창으로 바로 확대하지 않고 가장 가까운 큰 부모 패널을 선택하며, 같은 경계에서는 창을 다시 배치하지 않습니다. Core 627개·ScrollTarget 57개 검사가 통과했습니다. [선택 안내판 제거·단위영역 전환 수정](superpowers/reports/2026-09-08-scroll-capture-selection-outline-fix.md)이 최신 표시·선택 기준입니다.

설치 종료 확인: 실행 중인 설치본이 있으면 설치 준비 화면에서 종료 여부를 묻고, 동의하면 설치 프로그램이 직접 종료한 뒤 설치합니다. 시작 단계의 수동 종료 차단을 제거하고 종료 거부 시에는 설치를 진행하지 않도록 했습니다. [설치 중 실행 앱 종료 확인](superpowers/reports/2026-09-08-installer-running-app-close-confirmation.md)이 최신 설치 기준입니다.

영상 편집 배속은 소수 직접 입력 방식으로 구현했습니다. Core 535개·Infrastructure 83개 검사와 Release 빌드를 통과했습니다. 실제 변환의 필수 비1배 49건을 통과했으나, 추가 0.3배 오디오 동기 한계와 미완료 화면 검수는 [배속 구현 보고서](superpowers/reports/2026-09-07-video-editor-playback-speed-implementation.md)에 기록했습니다. 배속 변경을 포함한 새 설치는 진행하지 않았습니다.

## 먼저 볼 문서

| 구분 | 문서 | 용도 |
| --- | --- | --- |
| 최신 숫자 입력 조절 | [숫자 드래그 구현 결과](superpowers/reports/2026-09-10-editor-number-drag.md) | 일반·효과 숫자의 좌우·상하 조절, 직접 입력·범위 유지, 계산·숨김 검사와 최신 실행 파일 |
| 최신 배경·효과 옵션 배치 | [옵션 패널 통합 결과](superpowers/reports/2026-09-10-editor-effects-panel-options.md) | 오른쪽 설정 패널에 옵션·설명 통합, 기존 검사·숨김 WinUI 검증과 최신 실행 파일 |
| 최신 이미지 편집기 충돌 수정 | [충돌 수정 결과 보고서](superpowers/reports/2026-09-10-editor-drag-transform-crash-fix-implementation.md) | 6개 도구 충돌·방향 변경 적용 수정, 엔진 532개·UI 관련 43개·숨김 WinUI 63개 시나리오 검증, 최신 실행 파일 |
| 이미지 편집기 충돌 수정 계획 | [드래그·변형 충돌 수정 계획](superpowers/plans/2026-09-10-editor-drag-transform-crash-fix.md) | 구현 완료. 미세 효과·선택 표시·출력·이력·숨김 WinUI 검사와 완료 기준 |
| 최신 이미지 편집 엔진 구현 | [엔진 연결 구현 보고서](superpowers/reports/2026-09-10-sharex-editor-engine-implementation.md) | 도구 30개·효과 230개 연결표, 자동 검사·메모리·긴 이미지·별도 실행 앱과 미검수 범위 |
| 최신 이미지 편집기 UI 구현 | [UI 우선 구현 보고서](superpowers/reports/2026-09-10-image-editor-ui-first-implementation.md) | 도구/명령 30개·속성·효과 설정 화면, 엔진 미연결 범위, 검사·Release·설치물 |
| 최신 이미지 편집기 교체 계획 | [2026-09-10-sharex-editor-engine-ezshot-winui-migration.md](superpowers/plans/2026-09-10-sharex-editor-engine-ezshot-winui-migration.md) | ShareX 엔진·EzShot WinUI, 렌더링 이식·기능 범위·검증·설치 배포 기준 |
| 이미지 편집기 UI 계획·예상 화면 | [UI 상세계획](superpowers/plans/2026-09-10-sharex-editor-ezshot-ui-plan.md) · [최초 HTML 시안](mockups/ezshot-sharex-editor.html) | 최신 도구/명령 30개·분류 5개 드롭다운·기본 및 추가 옵션 한 줄, 효과·기록 전환 규칙. HTML은 후속 배치 수정 전 이력 |
| 최신 GIF 저장·설치물 | [2026-09-08-gif-dithering-disabled.md](superpowers/plans/2026-09-08-gif-dithering-disabled.md) | 전체·트림·배속 저장의 디더링 끔·실제 픽셀 확인·최신 설치물 |
| 최신 녹화 저장·설치물 | [2026-09-08-empty-system-audio-video-only.md](superpowers/plans/2026-09-08-empty-system-audio-video-only.md) | 빈 오디오 제외·무음 데이터 유지·실제 MP4 변환·최신 설치물 |
| 최신 진단 표시·설치물 | [2026-09-08-scroll-capture-diagnostics-hidden.md](superpowers/plans/2026-09-08-scroll-capture-diagnostics-hidden.md) | 토글·상세 메시지 주석 보관·복원 위치·최신 설치물 |
| 이전 진단 토글 | [2026-09-08-scroll-capture-diagnostics-toggle.md](superpowers/plans/2026-09-08-scroll-capture-diagnostics-toggle.md) | 주석 해제 시 복원되는 토글 표시·자동 노출 제어 |
| 최신 본문 이동·종료 구현 | [2026-09-08-scroll-capture-body-motion-and-end-implementation.md](superpowers/reports/2026-09-08-scroll-capture-body-motion-and-end-implementation.md) | 애니메이션 종료·마지막 짧은 이동·무입력 확인·773개 검사·최신 설치물 |
| 최신 본문 이동·종료 계획 | [2026-09-08-scroll-capture-body-motion-and-end.md](superpowers/plans/2026-09-08-scroll-capture-body-motion-and-end.md) | 검토서에 따른 변경 계약·수정 범위·완료 조건 |
| 최신 종료·짧은 이동 검토 | [2026-09-08-scroll-capture-animation-end-short-movement-review.md](superpowers/reports/2026-09-08-scroll-capture-animation-end-short-movement-review.md) | 전체 동일 종료의 대체 기준·마지막 이동 누락 경로·원시 이동과 누적 검증 분리·제품 변경 전 |
| 최신 스크롤 보완 계획 | [2026-09-08-scroll-capture-multi-region-block-matching.md](superpowers/plans/2026-09-08-scroll-capture-multi-region-block-matching.md) | 복수 구간·부분 블록 설계, 실제 확정값·완료 상태 |
| 최신 스크롤 구현 결과 | [2026-09-08-scroll-capture-multi-region-block-matching-implementation.md](superpowers/reports/2026-09-08-scroll-capture-multi-region-block-matching-implementation.md) | 기본 실패 보완·고정 패널 연속 연결·737개 검사·630쌍 정답·Release 성능·미검수 범위 |
| 최신 선택·안내 수정 | [2026-09-08-scroll-capture-selection-outline-fix.md](superpowers/reports/2026-09-08-scroll-capture-selection-outline-fix.md) | 선택 안내판까지 제거·부모 패널 탐색·동일 테두리 재배치 제거·684개 검사 |
| 이전 표시 변경·원인 분석 | [2026-09-08-scroll-capture-guide-removal-selection-analysis.md](superpowers/reports/2026-09-08-scroll-capture-guide-removal-selection-analysis.md) | 촬영 안내창 제거·95개 검사·작은 자식 창과 전체 창의 선택 전환 정책 |
| 기본 스크롤 이식 계획 | [2026-09-08-scroll-capture-sharex-migration.md](superpowers/plans/2026-09-08-scroll-capture-sharex-migration.md) | 원본 코드 이식 계약·작업 분담·검증·배포 조건 |
| 기본 스크롤 이식 결과 | [2026-09-08-scroll-capture-sharex-migration-implementation.md](superpowers/reports/2026-09-08-scroll-capture-sharex-migration-implementation.md) | 기본 엔진 이식 당시 756개 검사·PNG 대조·처리 비용·사용자 검수 |
| 이전 스크롤 이식 검토 | [2026-09-08-scroll-capture-sharex-migration-review.md](superpowers/reports/2026-09-08-scroll-capture-sharex-migration-review.md) | ShareX 원본 행 비교·누적 합성의 이식 가능성, 연결 범위, 의존성·GPL 조건. 후속 이식 완료 |
| 이전 스크롤 변경 계획 | [2026-09-08-scroll-capture-strip-matching-single-png.md](superpowers/plans/2026-09-08-scroll-capture-strip-matching-single-png.md) | 좁은 띠 비교, 애니메이션 안정화 제거, 영역 높이 기반 스크롤, 정상·부분 PNG 생성과 실제 파일 검증 |
| 최신 스크롤 원인 감사 | [2026-09-08-scroll-capture-processing-root-cause.md](superpowers/reports/2026-09-08-scroll-capture-processing-root-cause.md) | 최신 설치본의 비교 시간 초과·반복 할당·실제 4K 측정 |
| 스크롤 오픈소스 전체 검토 | [2026-09-08-scroll-capture-open-source-full-review.md](superpowers/reports/2026-09-08-scroll-capture-open-source-full-review.md) | 선택부터 PNG 출력까지 세 프로젝트의 실제 구현과 한계 대조 |
| 현재 인수인계 | [2026-06-18-ezshot-handoff.md](2026-06-18-ezshot-handoff.md) | 당시 구현 상태, 검증 결과, 배포 구조 요약 |
| 배포 전 점검 | [2026-06-29-pre-release-readiness-report.md](superpowers/reports/2026-06-29-pre-release-readiness-report.md) | installer/portable 독립성, FFmpeg, 서명, 취약점 점검 |
| 최신 녹화 개선 계획 | [2026-07-02-recording-quality-resource-optimization.md](superpowers/plans/2026-07-02-recording-quality-resource-optimization.md) | 고모션 녹화 품질, GPU/CPU/용량 균형 개선 계획 |
| 영상 편집 배속 계획 | [2026-09-07-video-editor-playback-speed.md](superpowers/plans/2026-09-07-video-editor-playback-speed.md) | 소수 배속 직접 입력, 미리보기와 MP4·GIF 저장·오디오 동기화·출력 길이·용량·진행률 반영 |
| 영상 편집 배속 구현 결과 | [2026-09-07-video-editor-playback-speed-implementation.md](superpowers/reports/2026-09-07-video-editor-playback-speed-implementation.md) | 구현 내용, 자동 검사·실제 변환 결과, 미완료 화면 검수와 오디오 한계 |
| 최신 스크롤 선택 변경 계획 | [2026-09-07-unit-region-scroll-capture.md](superpowers/plans/2026-09-07-unit-region-scroll-capture.md) | 드래그 선택을 기존 단위영역 클릭 선택으로 전환하고 선택 대상·입력 위치를 유지하는 계획 |
| 최신 스크롤 흐름·엔진 개선 계획 | [2026-09-07-scroll-capture-unit-region-flow-correction.md](superpowers/plans/2026-09-07-scroll-capture-unit-region-flow-correction.md) | 단위영역 클릭 흐름 유지. 오픈소스 참고 수집 주기·원시 프레임·종료 확인·진단 개선과 후속 검증 기준 |
| 최신 스크롤 순차 수집 구현 결과 | [2026-09-07-scroll-capture-sequential-engine-implementation.md](superpowers/reports/2026-09-07-scroll-capture-sequential-engine-implementation.md) | 원시 픽셀·재촬영·종료 확인, 700개 검사, 실측 비용·자원 한계·설치 파일·사용자 검수 범위 |
| 스크롤 흐름 복원 구현 결과 | [2026-09-07-scroll-capture-unit-region-flow-implementation.md](superpowers/reports/2026-09-07-scroll-capture-unit-region-flow-implementation.md) | 기존 단위영역 선택 연결, 단계별 진단·복사, 자동 검사와 설치 파일, 사용자 검수 대기 항목 |
| 이전 스크롤 UX 확장 계획 | [2026-09-07-scroll-capture-alcapture-ux.md](superpowers/plans/2026-09-07-scroll-capture-alcapture-ux.md) | 본문 판별·진행 안내 구현 및 오류 조사 이력. 선택 흐름은 최신 복원 계획 우선 |

## 진행 중 또는 차기 계획

| 문서 | 상태 | 내용 |
| --- | --- | --- |
| [2026-09-10-editor-drag-transform-crash-fix.md](superpowers/plans/2026-09-10-editor-drag-transform-crash-fix.md) | 구현·검증·앱 게시 완료 | 6개 도구 충돌·구간 제거 방향 변경 수정, 엔진 532개·편집기 관련 43개·숨김 WinUI 63개 시나리오 통과. 설치 파일은 미생성 |
| [2026-09-10-sharex-editor-engine-ezshot-winui-migration.md](superpowers/plans/2026-09-10-sharex-editor-engine-ezshot-winui-migration.md) | 실제 WinUI 우선 구현·엔진 연결 전 | 새 도구 분류·속성·효과 설정 화면을 먼저 구성. ShareX 편집 엔진 연결은 후속 단계 |
| [2026-09-08-scroll-capture-multi-region-block-matching.md](superpowers/plans/2026-09-08-scroll-capture-multi-region-block-matching.md) | 구현·737개 자동 검사·Release 빌드 완료, 실제 화면 미검수 | 기본 행 연결 실패의 복수 구간 보완, 고정·변화 블록 국소 제외, 별도 630쌍에서 오연결·행 오차 0 |
| [2026-09-08-scroll-capture-sharex-migration.md](superpowers/plans/2026-09-08-scroll-capture-sharex-migration.md) | 구현·자동 검사 완료, 사용자 검수 대기 | ShareX 누적 행 매칭·단일 PNG·추정 연결 표시·GPL 및 소스 제공 |
| [2026-09-08-scroll-capture-strip-matching-single-png.md](superpowers/plans/2026-09-08-scroll-capture-strip-matching-single-png.md) | 하단 변화 중단 수정·회귀 검사 완료, 사용자 재검수 대기 | 최종 PNG 생성을 우선하는 경량 비교·수집 구조. 애니메이션은 촬영 순간 그대로 허용. 이전 엔진 계획의 비교·안정화·중단 후 결과 정책을 대체 |
| [2026-09-07-video-editor-playback-speed.md](superpowers/plans/2026-09-07-video-editor-playback-speed.md) | 구현·자동 검사·Release 빌드 완료, 화면 검수 미완료 | 소수 직접 입력과 미리보기·저장 연결. 필수 변환 49건 통과, 추가 0.3배 오디오 오차 및 미완료 검수는 보고서 참조. 새 설치 미실행 |
| [2026-09-07-scroll-capture-unit-region-flow-correction.md](superpowers/plans/2026-09-07-scroll-capture-unit-region-flow-correction.md) | 후속 순차 수집 구현·자동 검사 완료, 사용자 검수 대기 | 기존 단위영역 클릭 흐름을 유지한 원시 픽셀·재촬영·종료 확인. 자동 검사 700개 통과. 빌드와 성능·자원 자료는 최신 구현 보고서 참조 |
| [2026-09-07-scroll-capture-alcapture-ux.md](superpowers/plans/2026-09-07-scroll-capture-alcapture-ux.md) | 주요 UX 구현·설치 완료·기능 검수 미완료 | 본문 판별·클릭 확정·비활성 진행 안내 구현. 자체 표본 자동 캡처·PNG 저장 및 최신 설치 파일 815개 해시 일치·설치본 실행 확인. 전경 오류 원인, 커서·모서리 반복 품질, Chrome·Edge 검수는 [구현 보고서](superpowers/reports/2026-09-07-scroll-capture-alcapture-ux-implementation.md) 참조 |
| [2026-09-07-unit-region-scroll-capture.md](superpowers/plans/2026-09-07-unit-region-scroll-capture.md) | 구현 완료·브라우저 검수 대기 | 단위영역 클릭 선택과 대상·입력 위치 유지 구현. 전체 테스트 576개 및 Release 빌드 통과. 네이티브 긴 화면 PNG 생성·저장 확인, 가장자리 반복과 기존 고정 하단 오류는 별도 검토 |
| [2026-07-13-browser-scroll-capture.md](superpowers/plans/2026-07-13-browser-scroll-capture.md) | 구현 완료·수동 검수 대기 | 선택한 현재 화면부터 아래로 스크롤하며 동영상 영역을 허용하고, 겹침을 검출해 긴 PNG로 합성하는 계획과 검증 결과 |
| [2026-07-02-recording-quality-resource-optimization.md](superpowers/plans/2026-07-02-recording-quality-resource-optimization.md) | 계획/구현 전 | 녹화 인코딩 프로필, 인코더 자동 선택, FFmpeg 실패 진단 기록을 추가하는 계획 |

## 설계 문서

| 문서 | 내용 |
| --- | --- |
| [2026-06-17-ezshot-mvp-design.md](superpowers/specs/2026-06-17-ezshot-mvp-design.md) | EzShot MVP 범위, 캡처/녹화 흐름, 단축키, 예외 처리 |
| [2026-06-18-ezshot-monitor-quality-hotkeys-design.md](superpowers/specs/2026-06-18-ezshot-monitor-quality-hotkeys-design.md) | 모니터 선택, 원본 FPS, 저장 품질, 전역 단축키 설계 |
| [2026-06-18-recording-save-preview-design.md](superpowers/specs/2026-06-18-recording-save-preview-design.md) | 녹화 저장창 미리보기 UX와 구조 |
| [2026-06-19-unit-region-simplification-design.md](superpowers/specs/2026-06-19-unit-region-simplification-design.md) | 단위영역 선택 단순화 방향 |
| [2026-06-23-integrated-capture-result-window-design.md](superpowers/specs/2026-06-23-integrated-capture-result-window-design.md) | 통합 캡처 결과창 설계 |

## 주요 구현 이력

### MVP와 기본 구조

| 문서 | 내용 |
| --- | --- |
| [2026-06-17-ezshot-mvp-implementation.md](superpowers/plans/2026-06-17-ezshot-mvp-implementation.md) | WinUI 3 앱, 캡처, 녹화, 단축키, 트레이, FFmpeg 기반 MVP |
| [2026-06-19-review-followup-stability.md](superpowers/plans/2026-06-19-review-followup-stability.md) | 리뷰 후 창 생명주기, Win32 호출, 저장창 안정성 보완 |
| [2026-06-23-single-instance-activation.md](superpowers/plans/2026-06-23-single-instance-activation.md) | 중복 실행 방지와 기존 창 활성화 |
| [2026-06-24-adaptive-window-sizing.md](superpowers/plans/2026-06-24-adaptive-window-sizing.md) | 창 크기 자동 조정 |

### 캡처와 오버레이

| 문서 | 내용 |
| --- | --- |
| [2026-06-18-area-selection-composition-settle.md](superpowers/plans/2026-06-18-area-selection-composition-settle.md) | 영역 선택 합성 안정화 |
| [2026-06-18-capture-overlay-snapshot-removal.md](superpowers/plans/2026-06-18-capture-overlay-snapshot-removal.md) | 스냅샷 배경 제거 시도 이력 |
| [2026-06-18-capture-overlay-snapshot-restore.md](superpowers/plans/2026-06-18-capture-overlay-snapshot-restore.md) | 스냅샷 기반 오버레이 복구 |
| [2026-06-28-capture-overlay-topmost-activation.md](superpowers/plans/2026-06-28-capture-overlay-topmost-activation.md) | 단축키 캡처 시 오버레이가 다른 창 뒤에 가려지는 문제 완화 |
| [2026-06-28-capture-selection-clamp.md](superpowers/plans/2026-06-28-capture-selection-clamp.md) | 화면 끝 밖으로 벗어난 선택 좌표 clamp |
| [2026-06-29-printscreen-start-menu-capture.md](superpowers/plans/2026-06-29-printscreen-start-menu-capture.md) | PrintScreen 충돌과 시작 메뉴 캡처 초기 분석 |
| [2026-06-29-printscreen-hook-start-menu-overlay.md](superpowers/plans/2026-06-29-printscreen-hook-start-menu-overlay.md) | PrintScreen 우선 처리와 시작 메뉴 오버레이 처리 |
| [2026-06-30-start-menu-snapshot-dismiss-overlay.md](superpowers/plans/2026-06-30-start-menu-snapshot-dismiss-overlay.md) | 시작 메뉴 포함 스냅샷 후 Shell flyout 닫기 |
| [2026-06-30-start-menu-visible-shell-dismissal.md](superpowers/plans/2026-06-30-start-menu-visible-shell-dismissal.md) | foreground가 아니어도 보이는 시작 메뉴를 감지해 닫기 |
| [2026-07-13-browser-scroll-capture.md](superpowers/plans/2026-07-13-browser-scroll-capture.md) | 브라우저 본문 자동 스크롤, 프레임 겹침 검출, 긴 PNG 합성 |

### 캡처 결과창과 이미지 편집

| 문서 | 내용 |
| --- | --- |
| [2026-06-23-integrated-capture-result-window.md](superpowers/plans/2026-06-23-integrated-capture-result-window.md) | 캡처 결과창 통합 |
| [2026-06-23-capture-image-editor.md](superpowers/plans/2026-06-23-capture-image-editor.md) | 캡처 이미지 편집기 기본 구현 |
| [2026-06-23-capture-image-editor-full.md](superpowers/plans/2026-06-23-capture-image-editor-full.md) | 이미지 편집기 확장 구현 |
| [2026-06-23-image-editor-ergonomics.md](superpowers/plans/2026-06-23-image-editor-ergonomics.md) | 편집기 사용성 보완 |
| [2026-06-24-crop-enter-focus-reentry.md](superpowers/plans/2026-06-24-crop-enter-focus-reentry.md) | crop/Enter/focus 재진입 문제 보완 |
| [2026-06-24-editor-escape-selection-popups.md](superpowers/plans/2026-06-24-editor-escape-selection-popups.md) | 편집창 선택 팝업에서 Escape 우선 처리 |
| [2026-06-25-editor-render-preview-unification.md](superpowers/plans/2026-06-25-editor-render-preview-unification.md) | 편집 미리보기 렌더 경로 통합 |
| [2026-06-26-editor-editable-text-default-eraser.md](superpowers/plans/2026-06-26-editor-editable-text-default-eraser.md) | 기본 지우개와 텍스트 편집 구조 검토 및 롤백 이력 |
| [2026-06-29-selected-capture-save.md](superpowers/plans/2026-06-29-selected-capture-save.md) | 최근 캡처 복수 선택과 선택 항목 다중 저장 |

### 녹화와 영상 저장

| 문서 | 내용 |
| --- | --- |
| [2026-06-18-recording-save-preview.md](superpowers/plans/2026-06-18-recording-save-preview.md) | 녹화 저장창 미리보기 생성 |
| [2026-06-19-recording-trim-editor.md](superpowers/plans/2026-06-19-recording-trim-editor.md) | 녹화 저장창 트림 편집 |
| [2026-06-19-integrated-trim-player-controls.md](superpowers/plans/2026-06-19-integrated-trim-player-controls.md) | 플레이어 컨트롤과 트림 UI 통합 |
| [2026-06-19-recording-save-progress.md](superpowers/plans/2026-06-19-recording-save-progress.md) | MP4/GIF 저장 진행률 표시 |
| [2026-06-19-unit-region-capture-recording.md](superpowers/plans/2026-06-19-unit-region-capture-recording.md) | 단위영역 캡처/녹화 |
| [2026-06-19-unit-region-simplification.md](superpowers/plans/2026-06-19-unit-region-simplification.md) | 단위영역 선택 단순화 구현 |
| [2026-06-28-system-audio-recording.md](superpowers/plans/2026-06-28-system-audio-recording.md) | 시스템 오디오 녹음 |
| [2026-06-29-realtime-encoded-recording.md](superpowers/plans/2026-06-29-realtime-encoded-recording.md) | raw 임시 파일을 H.264 MKV 실시간 인코딩으로 전환 |
| [2026-06-30-external-mp4-edit-save.md](superpowers/plans/2026-06-30-external-mp4-edit-save.md) | 기존 MP4를 녹화 저장창 편집 기능으로 열고 저장 |

### 설정, 단축키, 창 UX

| 문서 | 내용 |
| --- | --- |
| [2026-06-18-ezshot-monitor-quality-hotkeys.md](superpowers/plans/2026-06-18-ezshot-monitor-quality-hotkeys.md) | 모니터 선택, 원본 FPS, 저장 품질, 단축키 구현 |
| [2026-06-18-independent-save-windows.md](superpowers/plans/2026-06-18-independent-save-windows.md) | 캡처 기록창과 녹화 저장창을 독립 Window로 전환 |

### 배포와 설치

| 문서 | 내용 |
| --- | --- |
| [2026-06-20-lightweight-lgpl-ffmpeg-installer.md](superpowers/plans/2026-06-20-lightweight-lgpl-ffmpeg-installer.md) | LGPL FFmpeg 포함 경량 installer 계획 |
| [2026-06-26-self-contained-installer.md](superpowers/plans/2026-06-26-self-contained-installer.md) | .NET, Windows App SDK Runtime, FFmpeg를 설치 폴더에 포함하는 installer 구조 |
| [2026-06-29-pre-release-readiness-report.md](superpowers/reports/2026-06-29-pre-release-readiness-report.md) | 배포 전 독립성, 서명, 취약점, installer 구조 점검 |

## 상태 기준

- `specs/`: 구현 전 설계 기준입니다. 현재 코드와 1:1로 일치하지 않을 수 있습니다.
- `plans/`: 구현 계획 또는 구현 이력입니다. 날짜가 늦은 문서가 같은 주제의 앞선 문서를 대체하는 경우가 있습니다.
- `reports/`: 배포 또는 리뷰 시점의 점검 결과입니다. 최신 배포 전에는 새 보고서로 다시 갱신해야 합니다.

## 중복 또는 대체 관계

| 최신 기준 | 이전/대체 문서 |
| --- | --- |
| [2026-09-08-scroll-capture-strip-matching-single-png.md](superpowers/plans/2026-09-08-scroll-capture-strip-matching-single-png.md) | [2026-09-07 흐름·엔진 계획](superpowers/plans/2026-09-07-scroll-capture-unit-region-flow-correction.md)의 비교·안정화·결과 정책을 대체. 기존 단위영역 선택·대상 검증은 유지 |
| [2026-09-07-scroll-capture-unit-region-flow-correction.md](superpowers/plans/2026-09-07-scroll-capture-unit-region-flow-correction.md) | [알캡처 UX 계획](superpowers/plans/2026-09-07-scroll-capture-alcapture-ux.md)의 별도 웹 본문 판별 필수 조건을 대체. 기존 단위영역 선택과 자동 캡처를 연결하고 단계별 진단을 표시 |
| [2026-09-07-scroll-capture-alcapture-ux.md](superpowers/plans/2026-09-07-scroll-capture-alcapture-ux.md) | [단위영역 스크롤 계획](superpowers/plans/2026-09-07-unit-region-scroll-capture.md)의 후속 수정 계획. 스크롤 전용 탐지·시작 전환·진행 안내를 확장하며 기존 구현 및 검수 이력은 보존 |
| [2026-09-07-unit-region-scroll-capture.md](superpowers/plans/2026-09-07-unit-region-scroll-capture.md) | [2026-07-13-browser-scroll-capture.md](superpowers/plans/2026-07-13-browser-scroll-capture.md)의 드래그 선택과 영역 중앙 대상 탐색만 대체. 기존 스크롤·합성 정책은 유지 |
| [2026-06-18-capture-overlay-snapshot-restore.md](superpowers/plans/2026-06-18-capture-overlay-snapshot-restore.md) | [2026-06-18-capture-overlay-snapshot-removal.md](superpowers/plans/2026-06-18-capture-overlay-snapshot-removal.md) |
| [2026-06-30-start-menu-visible-shell-dismissal.md](superpowers/plans/2026-06-30-start-menu-visible-shell-dismissal.md) | [2026-06-29-printscreen-start-menu-capture.md](superpowers/plans/2026-06-29-printscreen-start-menu-capture.md), [2026-06-29-printscreen-hook-start-menu-overlay.md](superpowers/plans/2026-06-29-printscreen-hook-start-menu-overlay.md), [2026-06-30-start-menu-snapshot-dismiss-overlay.md](superpowers/plans/2026-06-30-start-menu-snapshot-dismiss-overlay.md) |
| [2026-06-29-realtime-encoded-recording.md](superpowers/plans/2026-06-29-realtime-encoded-recording.md) | MVP 시점의 raw 녹화 구조 |
| [2026-06-30-external-mp4-edit-save.md](superpowers/plans/2026-06-30-external-mp4-edit-save.md) | 녹화 완료 파일만 저장창에서 다루던 이전 구조 |
| [2026-06-26-self-contained-installer.md](superpowers/plans/2026-06-26-self-contained-installer.md) | [2026-06-20-lightweight-lgpl-ffmpeg-installer.md](superpowers/plans/2026-06-20-lightweight-lgpl-ffmpeg-installer.md) |

## 다음 문서 작업 권장

- `2026-07-02-recording-quality-resource-optimization.md` 구현 후, 새 배포 전 점검 보고서를 `docs/superpowers/reports/`에 추가합니다.
- Windows Graphics Capture 또는 Desktop Duplication으로 실제 캡처 백엔드를 바꾸기 전에는 별도 계획서를 작성합니다.
- 오래된 계획서는 삭제하지 않고, 이 인덱스의 대체 관계만 갱신합니다.

합성 기능 계획: [캡처 목록 드래그 합성과 자동 캔버스 확장](superpowers/plans/2026-09-11-capture-list-drag-composite.md). 목록 드래그 입력 분리, 네 방향 자동 확장, 원본 해상도·편집 배율 유지 및 단일 실행 취소를 정의합니다. 사용자 요청으로 구현했으며 검증 범위는 대응 구현 보고서를 참조합니다.

편집 보조키 조사: [포토샵 보조키와 EzShot 적용 후보](superpowers/reports/2026-09-11-editor-modifier-keys-research.md). Shift 비율·각도 제한, Alt 중심 기준, 조합 동작과 후속 기능을 조사했습니다. 아직 구현하지 않았습니다.

편집 보조키 구현: [그리기·변형 보조키 적용 결과](superpowers/reports/2026-09-11-editor-modifier-keys-implementation.md). Shift·Alt 조합, 비율·중심 크기 조절, 각도 제한과 방향키 이동을 추가했습니다.

고해상도 편집 성능 검토: [병목 근거와 단계별 개선안](superpowers/reports/2026-09-11-editor-high-resolution-performance-review.md). 원본 전체 합성·표시 복사·효과 재계산·이미지 이력 복제를 검토하고, 원본 출력 품질을 유지하는 표시용 최적화 우선순위를 정리했습니다. 제품 코드 수정 전 검토입니다.

여러 이미지 이동 병목 실측: [선택 상태별 이동 경로와 보간 비용](superpowers/reports/2026-09-11-editor-multi-image-drag-bottleneck.md). 실행 중인 제품 DLL을 이용한 숨김 검사 5조건과 보간 대조 실험에서 전체 재합성·반복 보간의 비용을 확인했습니다. 후속 요청으로 실제 편집창에서도 이미지 1장·4장의 마우스 드래그를 수행하고 원본으로 복원했습니다. 실제 화면 FPS는 미측정이며 제품 코드는 수정하지 않았습니다.

여러 이미지 이동 성능 개선: [계획](superpowers/plans/2026-09-11-editor-multi-image-drag-performance.md)에 따라 공통 이미지 이동 미리보기, 정지 장면 재사용, PNG 왕복 제거, 위치 이력, 내용 버전별 합성 및 BGRA 직접 전달을 구현했습니다. 4K·1080p 이미지 8장의 숨김 반복 이동과 UI 큐 완료 중앙값은 317.670→0.131ms, 내부 확정은 1372.718→339.917ms였고 5개 조건의 최종 픽셀이 일치했습니다. 실제 화면 FPS는 미측정이며 처음 캐시 준비와 놓기 때의 원본 합성 비용은 남습니다. [구현 결과·검증 범위·실행 명령](superpowers/reports/2026-09-11-editor-multi-image-drag-performance.md)을 참조합니다. 설치 파일은 생성하지 않았습니다.

펜·도형 그리기 성능 개선: [개선 후보](superpowers/plans/2026-09-11-editor-drawing-performance.md) 중 사용자가 선택한 1·2번의 [정지 장면 분리·타일 부분 갱신 계획](superpowers/plans/2026-09-11-editor-drawing-preview-partial-update.md)을 구현했습니다. 4K·이미지 8장·펜 1,000점의 숨김 반복 갱신 중앙값은 약 313~317ms에서 0.91~1.16ms로 줄었으며 원본 출력 픽셀이 일치했습니다. 653개 엔진·59개 관련 검사와 109개 숨김 시나리오가 통과했습니다. 실제 FPS는 미측정이며 긴 곡선 계산·이력 복제·최종 원본 합성 비용은 남습니다. [구현 결과·표시 차이·메모리 관측·실행 파일](superpowers/reports/2026-09-11-editor-drawing-performance.md)을 참조합니다. 설치 파일은 생성하지 않았습니다.
