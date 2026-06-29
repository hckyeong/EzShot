# 시스템 오디오 녹음 구현 계획

> **서브에이전트 작업 규칙:** 각 작업자는 `superpowers:subagent-driven-development` 절차에 따라 자신의 파일 소유 범위만 수정하고, 다른 작업자의 변경을 되돌리지 않는다.

**Goal:** 화면 녹화 MP4 저장 시 설정값 `IncludeSystemAudio`에 따라 Windows 기본 출력 장치의 시스템 소리를 함께 녹음하고, 저장/트림/용량 추정/배포 빌드까지 일관되게 동작시킨다.

**Architecture:** 화면 영상은 기존 FFmpeg `gdigrab` rawvideo 경로를 유지한다. 시스템 소리는 앱 내부의 네이티브 WASAPI loopback 캡처가 WAV 임시 파일로 기록한다. 최종 MP4 저장 단계에서 FFmpeg가 rawvideo와 WAV를 두 입력으로 받아 비디오 필터 및 오디오 트림을 적용한 뒤 H.264/AAC MP4로 인코딩한다. 영상/오디오 캡처 시작 시각 차이는 WAV `atrim` 시작점 또는 `adelay`로 보정한다. GIF와 미리보기 MP4는 기존처럼 오디오를 제외한다.

**Tech Stack:** C# 12, .NET 8, WinUI 3, Windows Core Audio WASAPI COM interop, FFmpeg CLI, xUnit, Inno Setup.

## 판단 기준

- **배포 용량:** 새 기능은 OS 내장 WASAPI를 사용하므로 외부 오디오 런타임을 추가하지 않는다. 기존 self-contained portable/installer에 포함되는 .NET 8, Windows App Runtime, FFmpeg 용량만 유지된다.
- **구조 안정성:** FFmpeg 장치 의존 녹음을 피하고, Windows 기본 출력 장치 캡처를 앱이 직접 관리한다. FFmpeg는 파일 병합/인코딩만 담당한다.
- **기능 일관성:** MP4 저장만 시스템 소리를 포함한다. GIF 저장과 미리보기는 오디오 없음 정책을 유지한다.
- **싱크 보정:** WASAPI와 FFmpeg 프로세스 시작 시각을 각각 기록하고, 오디오가 먼저 시작된 시간만큼 WAV 앞부분을 잘라 영상 0초와 맞춘다.
- **실패 처리:** 사용자가 시스템 소리 녹음을 켠 경우 오디오 캡처 시작 실패를 조용히 무시하지 않는다. 녹화 시작 실패로 처리해 사용자가 설정/장치 문제를 알 수 있게 한다.
- **임시 파일 정리:** 저장 성공, 저장 취소, 저장 실패, 녹화 시작 실패 경로 모두 rawvideo/WAV/preview 임시 파일을 정리한다.

## 작업 분해

### Task 1: FFmpeg MP4 오디오 입력/트림 인자

**소유 파일**

- `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
- `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`

**구현**

- 기존 video-only `BuildMp4Args` 동작은 유지한다.
- `BuildMp4Args(..., RecordingTrimRange trimRange, string? systemAudioPath)` overload 또는 optional parameter를 추가한다.
- `Mp4Quality.IncludeSystemAudio == true`이고 `systemAudioPath`가 비어 있지 않을 때만 오디오 입력을 포함한다.
- 오디오 포함 시 `-i "{systemAudioPath}"`, `-filter_complex`, `-map "[v]"`, `-map "[a]"`, `-c:a aac`, `-b:a {AudioBitrateBitsPerSecond}`, `-shortest`를 생성한다.
- 트림 구간이 전체가 아니면 비디오에는 `trim,setpts`, 오디오에는 `atrim,asetpts`를 적용한다.
- `systemAudioStartOffset`을 받아 오디오 시작점이 비디오보다 빠른 경우 `atrim` 시작점을 뒤로 밀고, 늦은 경우 `adelay`로 앞쪽 침묵을 추가한다.
- GIF와 미리보기 MP4는 오디오 인자를 추가하지 않는다.

**검증**

- 오디오 비활성 MP4 인자가 기존 테스트와 동일하게 통과한다.
- 오디오 활성 MP4 인자가 두 번째 입력, map, AAC 비트레이트, `atrim`을 포함한다.
- 오디오 경로에 공백이 있어도 quote가 유지된다.

### Task 2: WASAPI loopback 녹음기

**소유 파일**

- `src/EzShot.Infrastructure/Recording/WasapiLoopbackRecorder.cs`
- `tests/EzShot.Infrastructure.Tests/Recording/WasapiLoopbackRecorderTests.cs`

**구현**

- Windows 기본 render endpoint를 선택한다.
- `IAudioClient`를 shared + loopback 모드로 초기화한다.
- `IAudioCaptureClient`에서 packet을 읽어 WAV 파일에 기록한다.
- WASAPI mix format의 `WAVEFORMATEX/WAVEFORMATEXTENSIBLE` fmt chunk를 그대로 WAV에 기록해 포맷 변환을 앱에서 하지 않는다.
- silent packet은 같은 byte 수의 0으로 기록한다.
- `StopAsync`는 캡처 task 종료, `IAudioClient.Stop`, WAV header size finalize를 보장한다.

**검증**

- 생성자와 `StartRecording` 입력 검증 테스트를 추가한다.
- WAV writer가 `RIFF`, `fmt `, `data` chunk와 최종 크기를 올바르게 기록하는 단위 테스트를 추가한다.
- 실제 장치 의존 테스트는 자동화하지 않고, 수동 검증 항목으로 분리한다.

### Task 3: 녹화 페이지 통합과 설정 UI

**소유 파일**

- `src/EzShot.App/Services/AppServices.cs`
- `src/EzShot.App/Views/RecordingPage.xaml.cs`
- `src/EzShot.App/Views/SettingsPage.xaml`
- `src/EzShot.App/Views/SettingsPage.xaml.cs`
- `tests/EzShot.Core.Tests/App/RecordingOverlayWindowVisualTests.cs`
- 설정 페이지 구조 테스트 파일이 있다면 해당 파일

**구현**

- 설정 페이지 녹화 섹션에 `IncludeSystemAudioToggleSwitch`를 추가한다.
- 설정 로드/저장 시 `IncludeSystemAudio`를 반영한다.
- 녹화 시작 시 설정이 켜져 있으면 WAV 임시 경로를 만들고 WASAPI 녹음을 시작한다.
- FFmpeg 비디오 세션과 WASAPI 오디오 세션의 시작 시각을 기록하고 최종 MP4 인자 생성에 오프셋을 전달한다.
- 영상 녹화 시작 이후 오디오 시작에 실패하거나 반대 순서에서 실패할 때 양쪽 세션과 임시 파일을 모두 정리한다.
- 녹화 중지 시 video session과 audio session을 모두 중지하고 `PrepareRecordingSaveAsync`에 실제 오디오 포함 여부와 WAV 경로를 전달한다.
- 최종 저장이 MP4일 때만 WAV 경로를 FFmpeg 인자에 넣고, GIF는 WAV를 사용하지 않는다.

**검증**

- `RecordingPage`가 `CurrentSettings.IncludeSystemAudio`를 사용한다는 구조 테스트를 추가한다.
- `PrepareRecordingSaveAsync`가 저장 대화상자와 FFmpeg 인자 생성에 오디오 경로를 전달한다는 구조 테스트를 추가한다.
- 설정 페이지 XAML에 시스템 소리 토글이 존재한다는 구조 테스트를 추가한다.

### Task 4: 최종 검증과 배포 산출물 재생성

**소유 파일**

- 이 단계는 메인 에이전트가 통합 후 수행한다.

**검증 명령**

- `dotnet test`
- `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Build-PortableFolder.ps1`
- `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Build-SelfContainedInstaller.ps1`

**수동 확인 항목**

- 설정에서 시스템 소리 녹음을 켠다.
- 유튜브/로컬 플레이어 등 시스템 출력 소리를 재생한다.
- MP4로 저장 후 영상과 시스템 소리가 함께 재생되는지 확인한다.
- 같은 녹화를 GIF로 저장하면 오디오가 없고 저장이 성공하는지 확인한다.
- 시스템 소리 녹음을 끄면 기존 video-only MP4 저장이 성공하는지 확인한다.

## 위험과 대응

- **WASAPI 장치 없음/비활성화:** 기본 출력 장치 활성화 실패를 녹화 시작 실패로 보여준다.
- **오디오/비디오 길이 차이:** 시작 시각 오프셋 보정, FFmpeg `-shortest`, 동일 트림 범위 적용으로 앞뒤 불일치를 제한한다.
- **WAV 파일 크기 증가:** 임시 WAV는 무압축이라 녹화 중 디스크 사용량이 증가한다. 저장 후 즉시 삭제한다.
- **COM interop 오류:** Core가 아닌 Infrastructure에만 Windows API 코드를 둬 테스트 가능한 FFmpeg 인자/설정 로직과 분리한다.
- **배포 용량:** 추가 DLL/런타임이 없으므로 installer/portable 크기 변화는 앱 바이너리 증가분에 그친다.
