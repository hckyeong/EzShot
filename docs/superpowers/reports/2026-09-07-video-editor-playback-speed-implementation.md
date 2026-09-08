# 영상 편집 배속 구현 및 검증 결과

작성일: 2026-09-07

대상: [배속 지원 계획](../plans/2026-09-07-video-editor-playback-speed.md)

## 구현 상태

소수 배속 직접 입력을 미리보기와 MP4·GIF 저장에 연결했다. Core 검사 535개, Infrastructure 검사 83개 및 Release 빌드는 통과했다. 실제 변환의 필수 비1배 49건도 통과했다. **편집창의 직접 조작 검수는 미완료이고, 추가 0.3배에서 일부 오디오 표식 동기 기준을 초과하므로 전체 검수 완료로 판정하지 않는다.** 후속 요청으로 배속 변경을 포함한 설치 파일 생성까지 완료했으며, 설치는 진행하지 않았다.

사용자의 구현 지침에 따라 서브에이전트는 `gpt-6-astra`, 추론 강도 `medium`으로 실행했다. 현재 에이전트가 계획을 읽고 배속 정책·저장 명령, 입력 UI, 실제 미디어 검증으로 범위를 나누어 전달했다. 재위임 없이 통합·회귀 검사와 검토 결과를 반영했다. 스크롤 캡처 코드는 이 작업에서 수정하지 않았다.

## 반영한 동작

- `0.8`, `1.37`, `2.5`와 같은 양의 유한 소수를 직접 입력한다. 고정 목록이나 임의 범위 제한은 두지 않는다.
- Enter·포커스 이탈·저장 클릭 시 확정하고, 입력 중인 문자열과 실제 적용한 값을 구분한다. 오류 입력은 보존하며 이전 배속으로 조용히 저장하지 않는다.
- 미리보기의 지원 범위와 실제 재생 속도를 확인한다. 미리보기 생성 전 확정한 요청은 열림 이벤트에서 적용하고, 닫힌 창의 이벤트와 직접 생성한 플레이어를 정리한다. 기존 무음·최대 15FPS 미리보기 정책을 유지한다.
- 트림과 현재 재생 위치는 원본 시간을 유지한다. 출력 길이, 예상 용량, 저장 진행률은 선택 구간 길이를 배속으로 나눈 값으로 계산한다.
- 영상은 원본 구간을 자른 후 `setpts`, 출력 FPS 순으로 처리한다. GIF는 이후 기존 크기·팔레트 처리를 적용한다.
- 오디오는 원본 시간에서 트림·시작 지연을 맞추고 같은 배속의 `atempo` 체인을 적용한다. 비1배에서는 부족한 오디오를 무음으로 채우고 출력 길이로 제한하여 영상 조기 종료를 막는다. 기존 샘플률·채널 형식을 강제 변경하지 않는다.
- 기존 공개 오버로드와 1배 호출은 기존 명령으로 위임하여 호환성을 유지한다. 외부 원본을 보관하고 새 파일로 내보내는 기존 경로를 유지한다.
- 출력 길이 오류는 트림·FPS 변경 때 재검증한다. 미리보기 로딩 중 요청한 배속이 짧은 트림 때문에 실패해도 길이를 다시 늘리면 저장 가능 상태가 회복된다.

## 자동 검사와 빌드

| 검사 | 결과 |
| --- | --- |
| Core 전체 | 535/535 통과 |
| Infrastructure 전체 | 83/83 통과 |
| 앱 Release x64 | 경고 0개·오류 0개 |
| 실제 FFmpeg 변환 | 73건 수행. 필수 비1배 49/49 통과 |
| 1배 명령 호환 | 12/12 기존 명령과 동일 |
| 실제 Windows 재생기 | 0.8·1.37·1.3333·2.5배 지원·적용·재생 중 유지 확인 |

재현 명령:

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj -c Release --no-restore --logger 'trx;LogFileName=playback-speed-core-all.trx' --results-directory output/playback-speed-qa/test-results
dotnet test tests/EzShot.Infrastructure.Tests/EzShot.Infrastructure.Tests.csproj -c Release --no-restore --logger 'trx;LogFileName=playback-speed-infrastructure.trx' --results-directory output/playback-speed-qa/test-results
dotnet build src/EzShot.App/EzShot.App.csproj -c Release -p:Platform=x64 --no-restore
```

앱 UI 관련 자동 검사는 XAML·소스 연결을 검사하는 기존 테스트 방식이다. 실제 사용자 조작 검사를 대체하지 않는다. 복원·SDK 접근이 필요한 검사는 승인된 권한으로 수행했고, 취약점 감사나 빌드 검사를 비활성화하지 않았다.

별도 Windows 콘솔 표본 검사에서 `MediaPlayer`의 미디어 열림 이후 0.8·1.37·1.3333·2.5배를 요청했다. 모두 지원되었고, 설정 직후 및 1.2초 재생 후 반환된 `PlaybackRate`가 입력한 `double`과 정확히 일치했다. 재생 위치 증가도 확인했다. 이 결과는 실제 소수 배속 API를 검증하며 편집창 조작 검수를 대체하지 않는다. [측정 결과](../../../output/playback-speed-qa/player-rate-results.json), [재현 프로젝트](../../../output/playback-speed-qa/player-rate-check/PlayerRateCheck.csproj).

## 실제 저장 파일 측정

자체 제작한 24초·72초 영상에 원본 초 번호, 빛 표식, 1kHz 음성 표식을 넣었다. 실제 Core API에서 생성한 FFmpeg 명령으로 전체·부분 구간, 내장 오디오·무음·지연 WAV·짧은 WAV·구간 밖 오디오·GIF를 검사했다. 사용자 영상은 사용하지 않았다.

필수 0.5·1.37·2.5·4배 49건의 영상 길이 오차는 최대 18.248ms, 영상·음성 표식 차이는 최대 56ms였다. 음높이는 997.40~1000.27Hz였다. 72초를 4배로 저장하면 18초였고 표식 차이는 최대 42.667ms로 누적 오차를 확인하지 못했다.

최초 2.5배 검사에서 `setpts` 이후 출력 FPS를 필터로 확정하지 않아 표식 차이가 118.667ms 발생했다. 출력 `-r`만 적용하던 경로에 `fps` 필터를 추가한 실험에서 18.667ms로 줄어 원인을 확인하고 제품에 반영했다. 빈 오디오 보완 과정에서 고정 형식 무음 소스가 원본 채널을 바꾸는 문제도 확인하여, 원본 형식을 유지하는 `apad` 경로로 수정했다.

측정 원자료·명령·표본·재현 스크립트: [실제 미디어 검증 보고서](../../../output/playback-speed-qa/검증결과.md), [실행 명령](../../../output/playback-speed-qa/jobs.json), [측정 결과](../../../output/playback-speed-qa/results.json).

## 남은 한계와 화면 검수

1. 추가 0.3배 12건 중 음성이 있는 5건은 최대 135.333ms의 표식 차이로 100ms 기준을 초과했다. 영상 길이와 원본 구간은 정상이다. 균등한 `atempo` 배수 분해도 일반적인 개선을 보장하지 못해 채택하지 않았다. 측정 허용값을 완화하거나 임의 지연 보정을 넣지 않았다.
2. 기존 1배 명령은 짧은 WAV 때문에 전체 영상이 5초에 끝나는 사례와, 오디오가 선택 구간 이전에 끝나면 유효 영상이 없는 사례가 있었다. 새 비1배 경로에서는 무음 보완으로 이 사례를 통과했지만, 1배의 기존 동작은 이번 호환성 범위에 따라 유지했다.
3. 사용자 승인으로 기존 설치본을 종료하고 개발 빌드를 실행했다. 최초 실행 시 트레이로 숨는 기존 동작 때문에 창이 없었으며, 재실행의 기존 창 활성화 경로로 메인 화면을 열었다. 녹화 페이지와 영상 열기 대화상자까지 확인했다.
4. 검수 도구가 파일 이름 컨트롤에 `element 105 is not available in cached app state for EzShot.App.exe`를 반환했다. 새 관측 후 재시도와 화면 좌표·키보드 초점 확인에서도 입력 대상이 확인되지 않아 파일 경로를 입력하지 않았다. 직접 소수 입력, 저장 위치 취소 복귀, 트림 반복 및 작은 창의 편집 레이아웃 검수는 미완료다.

최종 개발 빌드 위치: `src/EzShot.App/bin/x64/Release/net8.0-windows10.0.22621.0/win-x64/EzShot.App.exe`. 검수용 프로세스는 종료한 뒤 최종 수정본을 빌드했다. 기존 설치 폴더의 실행 파일은 배속 변경 이전 버전이다.

## 후속 설치 파일 빌드

사용자의 설치 파일 빌드 요청에 따라 `scripts/Build-SelfContainedInstaller.ps1`을 실행했다. 배포 빌드, FFmpeg 검증, Inno Setup 압축을 성공했고 [EzShotSetup.exe](../../../artifacts/installer/EzShotSetup.exe)를 생성했다. 크기는 112.2MiB이며 .NET·Windows App SDK 런타임과 FFmpeg를 포함한다. 설치 파일 생성까지 수행했으며 실행·설치는 하지 않았다.

앱·Core·Infrastructure DLL과 배속 편집 화면 XBF의 배포본 해시가 이번 배포 빌드 출력과 모두 일치했다. 런타임·FFmpeg·라이선스 등 필수 파일 12개도 확인했다. [빌드 로그](../../../output/playback-speed-qa/installer-build.log), [포함 파일 해시](../../../output/playback-speed-qa/installer-payload-hashes.json), [설치 파일 크기·생성 시각·SHA-256](../../../output/playback-speed-qa/installer-result.json)을 보존했다.
