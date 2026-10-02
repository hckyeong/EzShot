# MKV 녹화 인코더 선택·기억 구현 및 검증

작성일: 2026-10-02  
상태: 구현 및 현재 개발 PC의 백그라운드 검증 완료, Intel 문제 PC 실녹화 검수 대기  
기준: [변경 계획](../plans/2026-10-02-recording-encoder-selection-memory.md)

후속 배포: 2026-10-02 15:57에 이 버전의 설치 EXE와 대응 소스 ZIP을 생성했다. 사용자의 정리 요청으로 아래 `artifacts/validation` 상세 산출물은 삭제했으며 본문의 당시 검증 요약은 유지한다. 현재 설치 식별·정리 범위는 [설치 기록](2026-09-28-installer-current-build.md)의 마지막 항목을 따른다.

## 반영한 동작

- 첫 녹화에서 NVIDIA `h264_nvenc` → AMD `h264_amf` → Intel `h264_qsv` → MF 소프트웨어 `h264_mf -hw_encoding 0` 순으로 확인한다. 등록된 이름만 확인한 결과를 실제 사용 가능 판정으로 쓰지 않는다.
- 후보마다 실제 선택 크기·FPS·프로필과 동일한 출력 옵션으로 합성 영상 30프레임을 MKV에 기록하고 전체 디코딩을 확인한다. 홀수 크기는 녹화와 같은 짝수 패딩을 적용한다.
- 검사 통과 후 실제 녹화가 첫 출력 프레임을 보고하고 프로세스가 살아 있어야 성공 후보를 기억한다. 이후 녹화는 기억값으로 직접 시작하며 후보 목록 조회와 합성 검사를 생략한다.
- 기억한 후보가 명확한 인코더 초기화 실패로 종료하고 출력 프레임이 없을 때만 나머지 후보를 시도한다. 입력·저장 오류, 출력 후 실패, 불명확한 출력 상태, 실제 시작 시간 초과, 사용자 취소에는 자동으로 새 녹화를 시작하지 않는다.
- 실제 시도마다 영상 경로·오디오 세션을 분리한다. 준비 중 Esc 취소, 단축키 재입력 방지, 예기치 않은 종료의 UI 반영, 실패한 시도 정리를 연결했다.
- 프로세스 출력은 단일 읽기 루프에서 소비한다. stderr는 마지막 16 KiB로 제한하며 잘렸거나 읽기 오류가 있으면 불명확한 출력 상태로 분류하여 보수적으로 중단한다.
- 영상 등록·편집·내보내기의 기존 MKV 흐름과 프로필별 품질 계산은 유지했다. 첫 프레임 확인 시각으로 오디오 기준 시각을 바꾸지 않았다.

## 성공값 저장

위치: `%LOCALAPPDATA%\EzShot\recording-encoder-preference.json`

스키마 버전, 허용된 인코더 식별자, 마지막 성공 UTC 시각만 저장한다. 해상도·FPS·프로필별 검사 표나 실행 명령은 저장하지 않는다. 파일 손상·알 수 없는 값은 기억값 없는 상태로 처리하고, 임시 파일 작성 후 원자적으로 교체한다.

저장 실패가 실제 녹화를 취소하지 않으며 현재 앱 세션에는 성공값을 유지한다. 선호 파일은 영상 작업 폴더·임시 녹화 폴더 밖에 있으므로 기존 Windows 세션 정리의 대상이 아니다. 물리적인 Windows 재부팅을 이번 검증에서 수행하지는 않았다.

## 주요 수정 위치와 호환성

| 영역 | 파일 | 내용 |
| --- | --- | --- |
| 후보 정책 | `src/EzShot.Core/Recording/RecordingEncoderSelectionPolicy.cs` | 기본 순서, 기억 후보 우선, 제외 및 중복 방지 |
| 공통 옵션 | `RealtimeRecordingProfilePolicy.cs`, `RealtimeRecordingFfmpegArgsBuilder.cs` | 명시 후보 옵션, 실제 녹화와 MKV 검사 출력 옵션 공유 |
| 저장 검사 | `src/EzShot.Infrastructure/Recording/FfmpegEncoderCapabilityProbe.cs` | 인코더 목록, MKV 저장·디코딩, 단계별 제한 시간 및 임시 폴더 정리 |
| 성공값 | `RecordingEncoderPreferenceStore.cs` | JSON 복원·원자적 교체 |
| 시작 조정 | `RecordingStartupCoordinator.cs` | 첫 검사와 기억값 경로 통합, 60초 준비 제한, 성공 후 기록 |
| 세션 수명 | `FfmpegScreenRecorder.cs`, `FfmpegRecordingStartupException.cs` | 첫 프레임 확인, 종료 결과 통지, 멱등 정지·해제, 보수적 실패 분류 |
| 실패 진단 | `FfmpegRecordingDiagnostics.cs`, `FfmpegRecordingDiagnosticsStore.cs` | 단계·후보·MKV·기억값·재시도·실행 파일 식별 정보, 최근 10건과 경로 마스킹 유지 |
| 앱 연결 | `src/EzShot.App/Services/AppServices.cs`, `Views/RecordingPage.xaml.cs` | 저장소·조정기 연결, 상태 전이, UI 스레드 전달, 취소·오디오 정리 |
| 앱 종료 | `src/EzShot.App/Services/TrayService.cs` | 종료 이벤트를 거쳐 녹화 마무리를 기다린 뒤 창 종료 |

기존 `CreateOptions`, `DetectAsync`, `StartEncodedVideoRecording`, `StopAsync` 호출 형태는 유지했다. `DetectAsync`는 등록된 인코더 목록 조회 호환 API로 남으며, 실제 녹화 시작 판단은 새 조정기를 사용한다. 기존 MF 하드웨어 선택은 새 녹화 경로에서 사용하지 않는다. 선택적 진단 문맥은 DispatcherQueue 진입 전에 읽어 세션에 명시 전달한다.

서브에이전트는 후보·검사·저장, 세션 수명, 시작 조정의 세 범위로 나누고 부모가 UI 통합과 검증을 맡았다. 이번 요청과 무관한 기존 영상 편집 변경은 되돌리거나 정리하지 않았다.

## 검증 결과

| 검사 | 결과 |
| --- | --- |
| 녹화 Infrastructure 회귀 | 133개 통과 |
| 녹화 정책·인자·UI 구조 및 메인 창 회귀 | 221개 통과 |
| 실제 제품 DLL을 사용하는 숨김 WinUI 검사 | 21개 항목 통과 |
| 실제 FFmpeg 합성 입력 검사 | 9개 시나리오 통과 |
| WinUI Release 게시 | 성공 |
| 공백 오류 | 수정 대상 `git diff --check` 통과 |

숨김 UI 검사는 준비 중 Esc와 중복 입력, 출력 전후 오류의 상태 갱신, 파일 보존·삭제, 반복 해제, 해제 오류 시 종료 완료 신호, 실제 소유 창의 종료 대기를 확인했다. 화면을 앞으로 가져오거나 사용자 키보드·마우스 입력을 보내지 않았으며 전역 입력 훅도 설치하지 않았다.

검증 과정에서 두 종료 경합을 추가로 수정했다.

1. 정리 예외 때문에 완료 신호가 누락되어 앱 종료가 계속 기다리지 않도록 최외곽 `finally`에서 완료를 보장했다. 의도적으로 해제 오류를 주입한 숨김 UI 검사도 통과했다.
2. `Window.Close()`로 직접 닫는 기존 트레이 경로에서는 종료 대기 이벤트가 실행되지 않는 것을 숨김 창에서 재현했다. 트레이가 소유 창에 `WM_CLOSE`를 전달하도록 바꾸고 실제 `AppWindow.Closing` 취소·대기·최종 종료를 확인했다. `Closing`은 직접 파괴와 구분되는 이벤트다. [Microsoft 공식 문서](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.windowing.appwindow.closing?view=windows-app-sdk-1.8)

### 실제 인코더 검사와 시작 시간

개발 환경은 NVIDIA GeForce RTX 4090, 드라이버 `32.0.16.1692`이며 번들 FFmpeg를 사용했다. NVIDIA 직접 경로와 MF 소프트웨어 모두 2560×1440 및 2560×1392, 표준 프로필·60 FPS의 MKV 저장과 전체 디코딩을 통과했다. 1279×719 합성 입력의 1280×720 패딩도 확인했다.

| 실시간 합성 입력 세션 | 요청→첫 프레임 | 추가 검사 프로세스 |
| --- | ---: | ---: |
| 첫 시작, 1920×1080·30 FPS | 835ms | 3개: 목록·저장·디코딩 |
| 기억값 재사용, 동일 설정 | 269ms | 0개 |
| 해상도·FPS·프로필 변경 | 259ms | 0개 |
| 새 저장소·조정기에서 기록 복원 | 270ms | 0개 |

각 세션은 첫 프레임 후 정상 중지하고 생성 MKV 전체를 다시 디코딩했다. 이 시간은 한 번씩 측정한 합성 입력 결과이며 실제 화면 녹화의 시작 시간이나 다른 PC 성능을 보장하지 않는다. 이후 제품 변경은 앱 종료 경로에 한정됐고, 검사에 사용한 Infrastructure DLL은 게시본과 해시가 같다.

상세 자료:

- `artifacts/validation/recording-encoder-memory-20261002/run-01/results.json`
- `artifacts/validation/recording-encoder-ui-20261002/results-close-fix.json`
- 각 검사 폴더의 소스와 제한된 FFmpeg 검사 출력

## 개발 실행 파일

경로: `E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-recording-encoder-memory\EzShot.App.exe`

```powershell
& 'E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-recording-encoder-memory\EzShot.App.exe'
```

다른 버전이 실행 중이면 단일 인스턴스 정책으로 그 버전이 열리므로, 새 버전을 시험할 때는 기존 앱의 트레이 메뉴에서 종료한 후 실행한다. 검증 중 실행 중인 `EzShot-unit-region-remote` 앱은 종료하거나 덮어쓰지 않았다.

게시본 `EzShot.App.dll` SHA-256:
`14CC01D2D6D5933A465672D8CCDFD39C493557CC58878322839FD08D06A6D69C`

게시본 `EzShot.Infrastructure.dll` SHA-256:
`E6EDD01819CB0C05338BBF17DC04F4FDF5D73F1054CF02ED484E8BDE2A959113`

숨김 UI 검사 DLL과 게시본 App DLL, 실제 FFmpeg 검사 DLL과 게시본 Infrastructure DLL의 동일성을 확인했다. 별도 폴더에 자체 포함 게시하고 FFmpeg와 라이선스를 포함했다. 설치 파일·대응 소스 ZIP은 이번 요청에서 갱신하지 않았다.

## 남은 실제 환경 검수

- 문제 Intel 노트북에서 수정 앱의 QSV 선택 및 2560×1440·2560×1392, 60 FPS, 각각 10초 이상 녹화
- AMD 하드웨어의 실제 인코딩
- 실제 화면 녹화와 WASAPI 동시 시작, 느린 초기화 및 후보 전환 후 음성 동기화
- 수정 앱에서 녹화 원본 목록 등록 → 편집 재생 → MP4 내보내기 전체 사용자 흐름
- 실제 Windows 재시작 후 선호 유지

위 항목은 합성 검사·가짜 프로세스 검사로 실사용 통과를 대신 주장하지 않는다. Intel 오류 재현 PC에서의 최종 해결 판정은 해당 PC 검사 후 확정한다.
