# EzShot 문서 정리

이 문서는 `docs/` 아래의 기존 Markdown 문서를 빠르게 찾기 위한 인덱스입니다. 원본 문서는 보존하고, 현재 기준으로 어떤 문서를 먼저 봐야 하는지만 정리합니다.

작업 완료 기준: 2026-09-08 사용자 요청에 따라 앞으로 제품 구현·수정 작업은 관련 검사와 Release 빌드에 이어 `scripts/Build-SelfContainedInstaller.ps1`로 설치 파일과 대응 소스 묶음까지 생성합니다. 완료 응답에는 최신 설치 파일 위치와 빌드 결과를 함께 제공합니다. 실제 설치 실행은 별도 요청에 따릅니다.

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
