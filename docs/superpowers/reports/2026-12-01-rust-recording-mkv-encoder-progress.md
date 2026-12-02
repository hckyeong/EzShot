# Rust 녹화용 H.264·MKV 기록기 진행

작성일: 2026-12-01. 녹화 엔진의 구성 요소를 구현한 단계이며, 앱의 화면 녹화 전환 완료가 아니다.

## 구현 내용

- Rust 전용 MTA 스레드에서 Windows H.264 인코더를 지속 사용한다. 입력 길이를 미리 알지 않아도 BGRA 프레임을 받아 NV12로 변환하고 종료 시 남은 출력을 배출한다.
- Windows에 등록된 하드웨어 MFT의 제조사 식별자로 NVIDIA·AMD·Intel을 구분한다. MF 소프트웨어도 별도 후보로 제공한다. 등록 여부는 실제 저장 가능 판정과 구분한다.
- 평균·최대 비트레이트, CBR·최대치 제한 VBR·품질 기반 모드, 품질 값, 키프레임 간격을 전달한다. 지원하지 않는 필수 옵션을 성공으로 처리하지 않는다.
- 비동기 하드웨어 MFT의 입력 허가·출력 준비·배출 완료 이벤트를 처리한다. 요청 통로는 한 칸으로 제한하고 호출자가 빌려준 프레임은 작업 완료 전까지 반환하지 않는다.
- MKV 작성은 Rust 직접 구현이다. AVC 초기화 데이터, 길이 구분 NAL, 표시 시각, 키프레임 클러스터, Cue·SeekHead·Duration을 기록한다. 전체 영상을 RAM에 쌓거나 완료 때 전부 다시 쓰지 않는다.
- 기존 출력은 덮어쓰지 않는다. 중도 종료에서도 이미 완성한 패킷을 보존하고, 부분 패킷 뒤의 바이트는 최종 인덱스에 포함하지 않는다. 최종화 실패를 재실행해 동일 색인을 중복 기록하지 않는다.
- `NativeRecordingWriter`가 C#의 형식·수명 연결을 담당한다. 실제 처리에 FFmpeg 실행 파일이나 라이브러리를 사용하지 않는다.

## 확인한 문제와 수정

NVIDIA MFT가 `CODECAPI_AVEncMPVDefaultBPictureCount=0` 설정을 `E_INVALIDARG`로 거부했다. 기존 사용자 녹화 옵션에 없는 B 프레임 개수를 추가로 강제하던 설정을 제거했다. 품질·비트레이트·GOP 옵션 실패를 무시하는 우회 경로를 넣지 않았다. 필요한 설정을 그대로 적용한 NVIDIA 출력이 독립 디코딩을 통과했다.

소프트웨어 MFT는 기본 B 프레임을 사용할 때 첫 입력 0초에 대응하는 출력 PTS가 약 33.333ms로 이동했다. 합성 45프레임·30FPS 출력에서 첫 프레임 0.033초, 마지막 1.500초, 전체 약 1.533초가 확인됐다. 첫 출력의 지연만 입력 시작 0초에 맞추고 후속 PTS 간격·디코딩 순서를 유지하여 전체 1.5초와 첫·마지막 프레임을 복원했다. 특정 33ms 상수를 빼는 구현이 아니다. 진단 출력과 조사용 합성 영상은 제거했다.

## 확인 범위

이 PC에서 등록된 후보 비트는 `3`으로, MF 소프트웨어와 NVIDIA 하드웨어가 확인됐다. AMD·Intel 장치의 실제 실행을 확인한 결과는 아니다.

- MF 소프트웨어와 NVIDIA 각각 세 품질 모드의 합성 160×96·30FPS·45프레임 MKV 저장.
- FFmpeg를 검사 전용 독립 디코더로 사용해 실제 프레임 수·상하 색·끝 프레임 확인.
- Rust 제품 디코더로 메타데이터, 시작 0초, 끝 부근 탐색, 다시 처음 탐색 확인.
- 기존 출력 보존, 잘못된 입력 크기, 시작 전 취소, 종료 뒤 배타적 파일 열기 확인.
- 위 내용을 다루는 관리 검사 7개. Rust 형식·정적 검사도 수행했다.
- 앱 Release x64 빌드 통과: 경고 0개, 오류 0개. 설치된 앱·GUI 배치·사용자 파일은 변경하지 않았다.

## 후속 작업과 한계

현재 앱의 `FfmpegScreenRecorder`·인코더 검사 서비스는 아직 전환하지 않았다. 다음 작업은 Rust 화면 캡처 루프, 커서·좌표·DPI 처리, 실제 캡처 시계, 첫 출력 준비 신호, 중지·실패 진단을 이 기록기에 연결하고 앱의 기존 선택·기억 정책을 유지하는 것이다. 이 구성 요소 검사로 전체 녹화가 작동한다고 주장하지 않는다.

제조사별 원래 FFmpeg 프리셋·AQ·시나리오 옵션과 Windows MFT의 품질·속도 대응은 추가 비교 대상이다. 4K/고FPS, 실제 화면·오디오 동기화, 장시간 녹화, 장치 재연결, AMD·Intel 실기기 동작과 최종 배포 크기·성능 비교는 남아 있다. 이번 단계에서 성능 향상률을 산출하지 않았다.

## 공식 근거

- [Microsoft 하드웨어 MFT](https://learn.microsoft.com/en-us/windows/win32/medfound/hardware-mfts)
- [제조사 식별 속성](https://learn.microsoft.com/en-us/windows/win32/medfound/mft-enum-hardware-vendor-id-attribute)
- [H.264 인코더](https://learn.microsoft.com/en-us/windows/win32/medfound/h-264-video-encoder)
- [B 프레임 개수 속성](https://learn.microsoft.com/en-us/windows/win32/codecapi/avencmpvdefaultbpicturecount-property)
- [Matroska 코덱 매핑](https://www.matroska.org/technical/codec_specs.html)
