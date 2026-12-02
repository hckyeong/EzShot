# Rust MP3 패딩·정확한 탐색 연결

작성일: 2026-12-01. 전체 백엔드 이전·최종 배포는 진행 중이다.

## 재현한 문제

현재 DLL로 기존 2.1초 오디오 비교 표본 17개를 다시 실행했을 때 12개가 통과하고 5개가 실패했다. MP3는 48kHz 스테레오에서 기대 표본 201,600개 대신 206,304개를 반환했다. 약 49ms가 더 길었고 소리는 1,729채널 프레임, 약 36ms 밀렸다. 탐색 결과도 같은 원본 표본 위치에 맞지 않았다.

파일에는 Xing/Info의 프레임 개수와 인코더 지연 576·마지막 패딩 1,152가 기록되어 있었다. Windows 소스 리더에 파일 전체 처리를 맡긴 경로는 이 파일의 태그 프레임과 패딩·표본 위치를 기존 기준과 다르게 처리했다.

직접 패킷을 공급한 별도 진단에서 Windows MP3 변환기가 선행 출력 일부를 자체 제거하는 것도 확인했다. 파일 인코더 지연과 합성 필터 지연, 운영체제가 이미 제거한 출력을 중복 계산하지 않도록 구분했다. 진단용 출력 코드는 원인 확인 후 삭제했다.

## 구현

- Rust `container::mp3`는 MPEG Layer III 프레임 위치, Xing/Info의 인코더 지연·패딩, ID3 및 APE 꼬리 영역을 읽는다. 압축 파일 전체를 메모리에 올리지 않는다.
- `media::audio::mp3`는 패딩 정보가 있는 MP3를 Windows MP3 MFT에 직접 공급한다. 해당 경로의 파일 해석·시간·탐색·버퍼·수명은 Rust가 맡고 Windows 코덱 API는 허용된 구조대로 사용한다.
- 첫 디코딩 블록에서 이미 제거된 표본 수를 실제 블록 길이로 계산한다. 그 뒤 위치는 출력 표본 수로 누적하며 원본 표본 좌표와 끝 길이를 제한한다.
- 탐색은 비트 저장소의 최대 참조 범위와 필터 겹침 구간을 먼저 공급한다. 앞의 독립 프레임을 찾느라 처음부터 전체 음원을 다시 해독하던 중간 구현을 제거했다.
- 순차 프레임마다 절대 탐색하여 읽기 버퍼를 비우던 동작을 제거했다. 버퍼 내 탐색은 `seek_relative`를 사용하고 입출력 실패 뒤에는 알려진 파일 위치를 다시 설정한다.
- 실패·취소는 현재 디코딩 상태를 무효화하고 다음 요청에서 다시 준비한다. 손상된 프레임 개수·헤더·태그 크기를 성공이나 무음으로 바꾸지 않는다.

이미지 편집의 ShareX·Skia·HarfBuzz는 유지한다. UI·설치된 앱·사용자 원본은 변경하지 않았다.

## 검증

- **22개 독립 합성 MP3 표본 통과**: 8~48kHz의 아홉 표본률, 모노·스테레오, 가변·고정 비트율, 비트 저장소를 사용하지 않는 압축, 한글 ID3 태그를 포함한다. 모든 표본의 전체 길이·전체 소리·새 핸들 탐색·되감기·반복 탐색을 비교했다.
- 최종 전체 표본 최대 절대 차이는 약 **0.00003075**, 탐색 최대 차이는 약 **0.00003061**이다. 기존 손실 압축 비교 기준 0.0001 안이며 비트 단위 동일성은 아니다.
- MP3 패딩·끝 경계·반복 탐색·취소·손상 원본·APE/ID3 꼬리·파일 해제와 같은 오디오 진입점의 PCM·AAC·MP4 회귀 **35개 통과**, 실패·건너뜀 0개, 약 618ms.
- 기존 17개 묶음의 MP3 실패가 해소되어 13개 통과·4개 미해결로 바뀌었다. 남은 AAC 두 컨테이너의 PNS 표본 차이와 WMA·Opus 길이/위치 문제를 완료 처리하지 않는다.
- Rust 형식·Clippy 통과. 앱 Release x64 빌드 **경고 0개·오류 0개**, 3.12초.

## 성능

현재 개발 PC, Release x64, 같은 약 63초·48kHz·스테레오 MP3다. 워밍업 1회 이후 실행 순서를 교차한 6회 중앙값이다. 전체 읽기는 원본 열기·호출·해독·해시·해제를 포함한다. FFmpeg는 프로세스 시작도 포함하므로 첫 출력 차이를 순수 코덱 속도 차이로 해석하지 않는다.

| 항목 | 직접 연결 직후 Rust | 탐색·읽기 버퍼 개선 후 Rust | 최종 같은 비교의 FFmpeg |
| --- | ---: | ---: | ---: |
| 첫 출력 | 6.789ms | 1.096ms | 33.374ms |
| 전체 읽기 | 107.518ms | 95.463ms | 69.068ms |
| 새 핸들의 50초 위치 읽기 | 65.991ms | 0.800ms | 별도 측정하지 않음 |
| 재사용 핸들의 50초 위치 읽기 | 59.344ms | 0.204ms | 별도 측정하지 않음 |

표본·출력 바이트 수를 보존하며 탐색 재해독을 줄였다. 전체 처리 시간은 중간 구현보다 약 11.2% 줄었지만 여전히 같은 시험의 FFmpeg보다 약 38.2% 느리다. 전체 처리량 최적화와 앱 전체 성능 목표가 달성되었다고 주장하지 않는다.

## 자료와 재현

- `scripts/Make-RustMp3Samples.py`: 합성 오디오에서 기준 MP3·원시 표본 생성. FFmpeg는 비교 표본 생성에만 사용한다.
- `tests/EzShot.NativeMedia.Tests`의 기존 `--audio`: 매니페스트의 전체 표본·탐색 비교.
- 같은 도구의 `--audio-mp3-benchmark`: 첫 출력·전체 읽기·50초 탐색과 별도 전체 표본 검증.
- `tests/EzShot.Infrastructure.Tests/VideoEditing/NativeMp3AudioTests.cs`: 외부 인코더 없이 구성한 표준 무음 프레임으로 오류·수명·태그 경계를 검사한다.
- 최종 자료: `artifacts/migration/mp3-reference/comparison-final.json`, `benchmark-buffered.json`, `rust-mp3-integration-final.trx`.
- `benchmark.json`, `comparison.json`, `comparison-preroll.json`은 개선 단계 비교용이다. 최종 결과와 합산하지 않는다.
- 이전 실패 재현과 연결 결과: `artifacts/migration/audio-reference/current-compatibility.json`, `mp3-connected.json`.

## 남은 범위

이번 직접 경로는 인코더 지연·패딩 정보를 가진 MP3다. 태그 없는 MP3, 자유 비트율, MP4/MKV 안의 MP3, 모든 외부 인코더 파일의 호환성까지 증명한 것은 아니다. 다른 형식의 기존 Windows 경로를 없애거나 미지원 데이터를 지원하는 것으로 표시하지 않았다.

AAC PNS·WMA·Opus, 전체 오디오 처리량, 저장소·파일 관리와 나머지 백엔드, FFmpeg 최종 제품 의존성 제거, 최종 배포 및 대표 기능·용량·성능 비교가 남아 있다. 전체 목표는 계속 활성 상태이며 Windows 종료·재시작은 수행하지 않는다.

## 근거

- [Microsoft Windows MP3 변환기의 입력·실수 출력 지원](https://learn.microsoft.com/en-us/windows/win32/medfound/windows-media-mp3-decoder)
- [기준 FFmpeg의 Xing/LAME 지연·패딩 해석](https://raw.githubusercontent.com/FFmpeg/FFmpeg/n8.1.2/libavformat/mp3dec.c)
- [APE 태그 길이와 머리·꼬리 플래그 정의](https://ffmpeg.org/doxygen/trunk/apetag_8c_source.html)
- [Rust의 읽기 버퍼를 유지하는 상대 탐색](https://doc.rust-lang.org/std/io/struct.BufReader.html#method.seek_relative)

기준 구현은 형식과 비교 동작 확인용이며 제품에 FFmpeg 코드를 연결하거나 컴파일하지 않았다.
