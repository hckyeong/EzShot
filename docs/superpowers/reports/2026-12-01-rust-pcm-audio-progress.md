# Rust PCM 오디오 읽기·파형 처리 이전

작성일: 2026-12-01
상태: 녹화용 PCM 별도 파일의 제품 파형 경로 연결 완료. 압축 오디오와 전체 백엔드 이전은 진행 중.

## 구현 범위

Rust에서 RIFF/RF64 WAV 헤더, 확장 형식, 채널·유효 비트·블록 정렬과 길이를 검증한다. 정수 8/16/24/32비트 및 부동소수점 32/64비트 PCM을 제한된 버퍼로 읽고, 표본 단위 탐색과 변환을 수행한다. 전체 오디오를 한 번에 메모리에 적재하지 않는다.

`VideoTimelineMediaService.DecodeWaveAsync`의 녹화용 `Sidecar` 경로를 `NativeWaveform.AnalyzePcmFileAsync`에 연결했다. 원본 읽기·표본 변환·양수/음수 시차·앞뒤 무음·상세 파형 집계를 Rust에서 처리한다. 최대 64KiB 입력과 256개 결과 묶음을 재사용한다. 기존 구간 계산의 마이크로초 반올림과 지연 필터의 표본 환산도 비교하여 보존했다.

별도의 `NativeAudioReader`는 전용 작업 스레드에서 연속 읽기·탐색·취소를 처리한다. 직접 WAV 경로에는 COM 초기화가 필요 없다. 파일/변환기 수명과 재사용 버퍼는 Rust 핸들이 소유하며 관리 연결 계층은 호출 중 버퍼만 고정한다. 취소 후 마지막 반환 위치부터 복원하고 해제 시 작업자를 종료한다.

## 검증

- WAV 9종, 총 **2,108,610개 부동소수점 표본(8,434,440바이트)**을 FFmpeg 기준과 비교했다. 모든 비트와 전체 길이가 일치하고, 불연속 구간은 없었다.
- 각 원본의 6개 위치, 총 **54개 탐색** 결과가 정확히 일치했다. 일반 PCM, RF64, 6채널, 44.1kHz 모노를 포함한다.
- 시차·소수점 구간·원본 뒤의 무음 10조건에서 파형 인덱스·최소/최대·제곱합·표본 수가 이전 실행 경로와 비트 단위로 일치했다.
- 실제 `WasapiWaveFileWriter`가 기록하는 확장 부동소수점 헤더를 읽었다. 오디오 장치나 화면 녹화는 실행하지 않았다.
- FFmpeg 경로가 존재하지 않는 서비스에서도 녹화 PCM 타일 생성에 성공했다. 진행 도중 취소, 파일 잠금 반환, 다음 작업 재시작 및 손상 입력 거절을 검사했다.
- 기반 기능 검사 **407개 통과**. Rust 기본 검사 **56개 통과**, 별도 미디어 선택 검사 21개는 이 실행에서 제외. 정적 검사 경고 없음.
- 앱 Release x64 빌드 경고·오류 0개. 설치된 앱과 사용자 편집 작업은 조작하지 않았다.

## 성능

Ryzen 9 7950X3D, Windows x64, Release. 48kHz 스테레오 60초 PCM을 1ms 구간 60,000개로 처리했다. 파일 열기·디코딩·시차 처리·집계·자원 해제를 포함하고 타일 파일 기록과 UI 표시는 제외한다. 기존 FFmpeg+C# 경로와 Rust를 교차 7회 실행하고 첫 회를 제외한 6회의 중앙값을 사용했다.

| 항목 | FFmpeg+C# | Rust |
| --- | ---: | ---: |
| 중앙값 | 90.69925ms | 22.81275ms |
| 최솟값~최댓값 | 88.3908~97.1663ms | 21.6943~24.2626ms |

이 조건의 처리 시간은 약 **74.8% 감소**했다. 모든 실행의 구간 수와 에너지 합계가 비트 단위로 일치했다. 앱 전체 성능이나 압축 오디오의 개선 수치로 해석하지 않는다.

## 압축 오디오 비교에서 확인된 미완료 항목

Windows Source Reader 기반 시제품도 별도로 비교했다. WAV를 포함한 17개 원본 중 **10개 통과, 7개 실패**다. AAC의 선행 표본, MP3의 지연/후행 패딩, WMA·MKV의 타임스탬프, FLAC 탐색, Opus 길이 등에서 기존 결과와 차이가 발생했다. 비교 프로그램은 실패 시 비정상 종료하여 이 결과가 통과로 기록되지 않게 한다.

압축 오디오 시제품은 제품의 기존 경로에 연결하지 않았다. 측정한 지연을 상수로 빼거나 실패 시 무음으로 덮지 않는다. 컨테이너의 표본 위치·코덱 지연·잘라내기 정보를 읽고 디코더 상태를 정확히 재구성하는 작업이 남아 있다. 순차 출력 일치만으로 임의 위치 탐색까지 완료했다고 보지 않는다.

레거시 요약 경로의 디코딩, 압축 오디오, 리샘플링·믹싱·배속, 타일 저장·피라미드·표시 RMS, 녹화·내보내기는 계속 이전해야 한다. FFmpeg·Skia 등 최종 배포 의존성 제거, 전체 기능·자원·성능 동등성 검증도 미완료다.

## 재현 자료

- `scripts/Make-RustAudioSamples.py`: 검사 표본과 기존 엔진 기준 출력 생성.
- `EzShot.NativeMedia.Tests`의 `--audio-pcm`: PCM 9종 및 탐색 비교. `--audio`: 압축 오디오까지 포함한 엄격 비교.
- `NativePcmAudioTests`: 실제 제품 연결·손상 입력·수명·시차 검사.
- 성능 검사는 `EZSHOT_PCM_BENCHMARK=1`, `EZSHOT_PCM_BENCHMARK_OUTPUT=<결과 JSON 절대 경로>`를 설정하고 실행한다.
- 원시는 `artifacts/migration/audio-reference/pcm-comparison.json`, `comparison.json`, `pcm-pipeline-benchmark.json`, `infrastructure-tests.log`, `rust-tests.log`, `clippy.log`, `app-build.log`에 있다.

## 공식 근거

- [Microsoft WAVEFORMATEX](https://learn.microsoft.com/en-us/windows/win32/api/mmreg/ns-mmreg-waveformatex), [WAVEFORMATEXTENSIBLE](https://learn.microsoft.com/en-gb/windows-hardware/drivers/ddi/ksmedia/ns-ksmedia-waveformatextensible): 형식·유효 비트·채널 배치.
- [EBU RF64 규격](https://tech.ebu.ch/docs/tech/tech3306.pdf): 64비트 길이와 크기 표.
- [Microsoft 오디오 디코딩](https://learn.microsoft.com/en-us/windows/win32/medfound/tutorial--decoding-audio), [Source Reader 탐색](https://learn.microsoft.com/en-us/windows/win32/api/mfreadwrite/nf-mfreadwrite-imfsourcereader-setcurrentposition): 출력 형식과 실제 탐색 위치의 제약.
- [FFmpeg 8.1.2 trim](https://github.com/FFmpeg/FFmpeg/blob/n8.1.2/libavfilter/trim.c), [시간 파싱](https://github.com/FFmpeg/FFmpeg/blob/n8.1.2/libavutil/parseutils.c), [adelay](https://github.com/FFmpeg/FFmpeg/blob/n8.1.2/libavfilter/af_adelay.c): 기존 표본 환산 동작의 비교 기준. 해당 구현을 제품에 컴파일·연결한 것은 아니다.
