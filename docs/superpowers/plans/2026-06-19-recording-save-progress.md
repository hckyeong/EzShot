# Recording Save Progress Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** MP4/GIF 저장 변환 중 타이틀 바 없는 진행창을 띄우고 실제 FFmpeg 진행률을 퍼센트와 막대로 표시한다.

**Architecture:** FFmpeg stderr의 `time=` 또는 `out_time` 값을 `FfmpegProgressParser`가 전체 녹화 시간 대비 퍼센트로 변환한다. `FfmpegProcessRunner`는 기존 `RunAsync` 호환성을 유지하면서 진행 콜백 overload를 제공하고, `RecordingPage`는 최종 저장 변환 동안 `RecordingSaveProgressWindow`를 열어 진행률을 갱신한다.

**Tech Stack:** C# 12, .NET 8, WinUI 3, FFmpeg CLI, xUnit.

---

### Task 1: FFmpeg 진행률 파서와 실행 콜백

**Files:**
- Create: `src/EzShot.Infrastructure/Recording/FfmpegProgress.cs`
- Create: `src/EzShot.Infrastructure/Recording/FfmpegProgressParser.cs`
- Modify: `src/EzShot.Infrastructure/Recording/FfmpegProcessRunner.cs`
- Test: `tests/EzShot.Infrastructure.Tests/Recording/FfmpegProgressParserTests.cs`
- Test: `tests/EzShot.Infrastructure.Tests/Recording/FfmpegProcessRunnerTests.cs`

- [ ] `time=00:00:03.50`, `out_time=00:00:03.500000`, `out_time_ms=3500000`을 전체 시간 대비 퍼센트로 파싱하는 실패 테스트를 작성한다.
- [ ] `FfmpegProcessRunner.RunAsync(arguments, duration, progress, token)`이 stderr 진행 로그를 즉시 콜백으로 전달하는 실패 테스트를 작성한다.
- [ ] `FfmpegProgress`와 `FfmpegProgressParser`를 구현한다.
- [ ] 기존 `RunAsync(arguments, token)`은 그대로 유지하고, 진행률 overload에서 stderr를 줄 단위로 읽어 파서 결과를 `IProgress<FfmpegProgress>`에 전달한다.
- [ ] 성공 종료 시 진행 콜백이 있으면 100%를 한 번 보고한다.

### Task 2: 타이틀 바 없는 저장 진행창

**Files:**
- Create: `src/EzShot.App/Views/RecordingSaveProgressWindow.xaml`
- Create: `src/EzShot.App/Views/RecordingSaveProgressWindow.xaml.cs`
- Test: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] 진행창 XAML에 `저장 중...`, 퍼센트 텍스트, `ProgressBar`가 있는 실패 테스트를 작성한다.
- [ ] 진행창 코드가 `ExtendsContentIntoTitleBar`, `SetTitleBar(HiddenTitleBar)`, `SetBorderAndTitleBar(true, false)`를 사용한다는 실패 테스트를 작성한다.
- [ ] `UpdateProgress(FfmpegProgress progress)`에서 0~100 사이로 clamp해 텍스트와 바를 갱신하도록 구현한다.

### Task 3: 녹화 저장 흐름 연결

**Files:**
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Test: `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`

- [ ] `RecordingPage`가 저장 변환 직전에 `RecordingSaveProgressWindow`를 열고 FFmpeg 진행 콜백을 전달한다는 실패 테스트를 작성한다.
- [ ] `PreparedRecordingSave`에 실제 녹화 시간을 포함한다.
- [ ] 최종 저장 변환 동안 진행창을 표시하고, 성공/실패/취소 경로에서 진행창을 닫는다.
- [ ] 저장 성공 후 기존처럼 임시 파일 정리와 저장 폴더 자동 열기를 유지한다.
