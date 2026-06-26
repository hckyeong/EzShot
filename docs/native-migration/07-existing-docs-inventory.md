# Existing Docs Inventory

## 목적

이 문서는 기존 `docs` 폴더에 이미 있는 문서들이 어떤 역할을 하는지 정리한다. C++ 전환 작업자는 새로 추가된 `docs/native-migration` 문서를 먼저 읽고, 필요한 맥락이 있을 때 기존 계획서를 참고하면 된다.

## 기존 handoff 문서

파일:

- `docs/2026-06-18-ezshot-handoff.md`

성격:

- 이전 단계 인수인계 문서다.
- 현재 콘솔 출력에서는 한글이 깨져 보일 수 있다.
- 최신 상태는 이 `docs/native-migration` 폴더가 더 직접적으로 반영한다.
- 그래도 통합 결과창, 편집, 녹화 저장창, GIF 최적화, 배포 흐름이 어떻게 누적되었는지 보는 데 도움이 된다.

## specs 문서

위치:

- `docs/superpowers/specs/`

현재 파일:

- `2026-06-17-ezshot-mvp-design.md`
- `2026-06-18-ezshot-monitor-quality-hotkeys-design.md`
- `2026-06-18-recording-save-preview-design.md`
- `2026-06-19-unit-region-simplification-design.md`
- `2026-06-23-integrated-capture-result-window-design.md`

성격:

- 기능 구현 전 제품/UX 방향을 잡은 문서다.
- 최종 구현과 100% 일치한다고 보면 안 된다.
- 기능 의도와 사용자 선택 이력을 파악하는 자료로 보는 것이 맞다.

읽는 순서:

1. `2026-06-17-ezshot-mvp-design.md`
2. `2026-06-18-ezshot-monitor-quality-hotkeys-design.md`
3. `2026-06-18-recording-save-preview-design.md`
4. `2026-06-19-unit-region-simplification-design.md`
5. `2026-06-23-integrated-capture-result-window-design.md`

## plans 문서

위치:

- `docs/superpowers/plans/`

주요 범주:

### 초기 MVP/캡처

- `2026-06-17-ezshot-mvp-implementation.md`
- `2026-06-18-area-selection-composition-settle.md`
- `2026-06-18-capture-overlay-snapshot-removal.md`
- `2026-06-18-capture-overlay-snapshot-restore.md`

관련 구현:

- 직접 지정/영역 선택 overlay
- 메인 창 숨김 후 DWM 안정화 대기
- 스냅샷 기반 영역 선택
- 오버레이 잔상/검은 배경 문제 대응

### 모니터/품질/단축키

- `2026-06-18-ezshot-monitor-quality-hotkeys.md`

관련 구현:

- 모니터 선택 캡처/녹화
- 설정에서 녹화 FPS만 선설정
- 저장 시 품질 선택
- 전역 단축키 설정

### 녹화 저장/미리보기/트림

- `2026-06-18-recording-save-preview.md`
- `2026-06-19-recording-save-progress.md`
- `2026-06-19-recording-trim-editor.md`
- `2026-06-19-integrated-trim-player-controls.md`

관련 구현:

- 녹화 저장창 독립 창화
- 저장 전 preview MP4
- MP4/GIF 저장 옵션
- FFmpeg progress window
- iPhone식 앞뒤 자르기 UX
- 저장 구간 반복 재생

### 단위영역

- `2026-06-19-unit-region-capture-recording.md`
- `2026-06-19-unit-region-simplification.md`

관련 구현:

- 단위영역 캡처/녹화
- UI Automation 성격의 세부 탐지를 줄이고 HWND/window bounds 중심으로 단순화
- `WindowFromPoint`, `DwmGetWindowAttribute` 기반 현재 구조

### 안정성/윈도우 동작

- `2026-06-18-independent-save-windows.md`
- `2026-06-19-review-followup-stability.md`
- `2026-06-23-single-instance-activation.md`
- `2026-06-24-adaptive-window-sizing.md`

관련 구현:

- 저장창 독립 window
- topmost suspend while picker
- 단일 인스턴스 mutex/named pipe
- 해상도별 창 크기 계산

### 캡처 결과창/이미지 편집

- `2026-06-23-capture-image-editor.md`
- `2026-06-23-capture-image-editor-full.md`
- `2026-06-23-image-editor-ergonomics.md`
- `2026-06-23-integrated-capture-result-window.md`
- `2026-06-24-crop-enter-focus-reentry.md`
- `2026-06-24-editor-escape-selection-popups.md`
- `2026-06-25-editor-render-preview-unification.md`

관련 구현:

- 기록창과 이미지 편집창 통합
- 편집 도구 확장
- crop Enter/Escape policy
- 텍스트/도구 선택창 Escape policy
- render preview cache로 편집 미리보기 안정화
- 픽셀 지우개/획 지우개 충돌 대응

### 배포/인스톨러

- `2026-06-20-lightweight-lgpl-ffmpeg-installer.md`

관련 구현:

- lightweight publish
- Inno Setup
- runtime prerequisite installer
- LGPL FFmpeg 정책
- FFmpeg 검증 스크립트

## 기존 문서를 읽을 때의 주의점

- 계획서는 구현 전에 작성된 것이므로 일부 항목은 현재 코드와 다를 수 있다.
- 현재 코드 상태를 판단할 때는 `docs/native-migration` 문서와 실제 `src` 코드를 우선한다.
- `docs/superpowers` 문서는 "왜 이렇게 바뀌었는가"를 이해할 때 유용하다.
- 콘솔에서 한글이 깨져도 파일을 VS Code에서 UTF-8로 열면 대부분 정상 확인 가능하다.

## C++ 전환자가 참고할 우선순위

1. 현재 구현 구조: `docs/native-migration/02-architecture-map.md`
2. 실제 기능 흐름: `docs/native-migration/03-feature-flows.md`
3. 창 표시와 UI 상태: `docs/native-migration/08-ui-window-state-map.md`
4. 전환 전략: `docs/native-migration/04-native-cpp-migration-guide.md`
5. 배포 판단: `docs/native-migration/05-deployment-and-dependencies.md`
6. 과거 의사결정: `docs/superpowers/specs`와 `docs/superpowers/plans`
