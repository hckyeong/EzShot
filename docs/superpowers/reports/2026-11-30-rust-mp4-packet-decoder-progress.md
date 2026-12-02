# Rust MP4 패킷 디코더·작업 풀 이전 진행 보고

작성일: 2026-11-30
상태: 부분 구현·검증 완료, EzShot 전체 백엔드 이전은 계속 진행 중.

## 현재 연결 범위

기존 GUI를 유지하고 Rust 백엔드와 Windows 코덱 API를 연결한다. 이번 변경은 Rust의 `NativeVideoReader` 경로에 MP4 AVC 직접 읽기·디코딩을 연결한 것이다. 실제 편집기의 `VideoCompositionFrameSource`, 녹화·내보내기 등에는 아직 FFmpeg 호출이 남아 있다. 설치된 앱, 공식 설치 파일, 사용자 캡처와 설정은 변경하지 않았다.

현재 Rust에서 직접 구현한 부분:

- 최대 8개 상주 작업자와 제한된 큐를 사용하는 픽셀 작업 풀. 중첩 호출은 같은 작업자에서 처리하고 취소·예외 때도 빌린 메모리의 모든 작업이 끝난 뒤 반환한다. Rayon과 관련 6개 의존성·라이선스 복사본을 제거했다.
- MP4 상자·트랙·프레임 위치·길이·시간·키프레임 색인. 32/64비트 청크 위치, 일반/압축 크기 표, 표시 순서 오프셋, 단일 연속 편집 구간, 회전·픽셀 비율·색 정보를 읽는다.
- AVC 초기화 SPS/PPS와 길이 접두 패킷을 Annex B 시작 코드 형식으로 변환한다. Windows H.264 변환기에 패킷과 정확한 표시 시각을 직접 공급한다.
- 원본당 Windows 디코더 하나를 유지한다. 패킷 사이에서 취소하고 키프레임 위치를 이진 검색한다. 출력 형식 변경·프리롤·끝의 남은 프레임·취소 후 재탐색을 처리한다.
- 기존 NV12 색 변환·한 장 버퍼 재사용은 공통 출력 모듈로 공유한다.

Windows API 바인딩을 제외한 별도의 Rust 처리 라이브러리를 추가하지 않았다. `cargo tree --depth 1`에는 `windows`, `windows-core`만 남는다. WinUI/.NET 화면 계층은 유지한다.

## 탐색 취소 지연의 원인과 변경

소스 리더를 비동기로 바꾸는 것만으로는 해결되지 않았다. 4K 표본에서 취소 신호를 약 3ms에 보냈지만 반환에는 약 105~119ms가 걸렸다. 직접 패킷 공급으로 호출을 분해한 결과, Windows H.264 변환기의 `MFT_MESSAGE_COMMAND_FLUSH`가 약 107ms를 사용했다. 디코더가 이전 작업을 비우는 동안 호출이 반환되지 않는 것이 해당 표본의 주된 원인이었다.

작업 스레드 설정별 같은 표본의 네이티브 처리 결과는 다음과 같다. 단일 탐색·순차 처리의 비교이며 앱 전체 성능은 아니다.

| 설정값 | 4K 150프레임 처리 | 취소 후 반환 표본 |
|---|---:|---:|
| 1 | 2,268.67ms | 9.60~14.51ms |
| 2 | 1,291.46ms | 10.98~17.58ms |
| 4 | 966.26ms | 22.85~24.85ms |
| 8 | 997.74ms | 47.30~56.15ms |
| 4 + 저지연 모드 | 2,032.33ms | 17.30~18.90ms |

이 PC에서는 4가 처리량과 탐색 반응의 균형이 나았다. 원본별 작업자 수를 사용 가능한 논리 코어 수와 4 중 작은 값으로 제한했다. 저지연 모드는 순차 처리 시간이 크게 늘어 적용하지 않았다. 테스트용 설정 환경 변수와 임시 시간 출력 코드는 제거했다.

같은 MP4의 C#→Rust 연결까지 포함한 16회 취소 비교:

| 구성 | 최소 | 중앙값 | 최대 |
|---|---:|---:|---:|
| 기본 디코더 스레드 설정 | 99.98ms | 104.72ms | 111.32ms |
| 최대 4개 설정 | 21.70ms | 33.43ms | 36.53ms |

중앙값 약 68% 감소다. 3ms 취소 예약부터 반환까지 측정했으며 타이머·C ABI의 취소 조회 대기를 포함한다. MKV는 아직 소스 리더 경로여서 같은 개선이 적용되지 않는다. 새 표본을 다시 생성한 검사에서도 MP4 취소 중앙값 33.01ms, MKV 113.22ms였다.

## B 프레임에서 발견하고 수정한 시간 오류

일부 표본은 패킷 검사가 100ns 오차 범위에 들어가더라도 실제 탐색 결과가 한 프레임 달라졌다. 디코딩 시각, 표시 오프셋, 편집 오프셋을 각각 정수 시간으로 바꾼 것이 원인이었다. 정확한 요청 시각 2.5025초보다 계산 결과가 100ns 작아 다음 프레임인 2.5358667초를 반환했다.

원본 정수 시간축에서 세 값을 합친 뒤 100ns 단위로 한 번만 변환하도록 수정했다. 합성 표의 회귀 검사와 두 인코더가 만든 B 프레임 표본으로 확인했다. 수정 후 해당 요청은 정확히 2.5025초 프레임을 반환하고 FFmpeg 기준과 RGB 채널 최대 차이 3, 평균 약 0.62였다. 이 수치는 색 변환의 남은 차이며 완전한 픽셀 동등성으로 표현하지 않는다.

Windows 소스 리더도 MF 인코더의 B 프레임 표본에서 첫 프레임의 시각을 약 33ms 늦게 보고하는 사례가 있었다. 따라서 해당 경우는 소스 리더를 정답으로 사용하지 않고 컨테이너 시간 표와 FFmpeg 디코딩 결과를 비교한다. 일반 AVC의 소스 리더·직접 경로는 별도 검사로 픽셀 완전 일치를 확인한다.

## 검증 결과

- Rust 25개 검사 통과: 파일 경계, 확장 상자, 4비트 크기, 4GiB 밖 청크 주소, 시간 표, 반올림 회귀, AVC 패킷, 외부 참조 차단, 작업 풀 동시 실행·중첩·취소·수명, 실제 MP4/MKV/4K.
- `cargo clippy --locked --all-targets -- -D warnings` 통과.
- 기존 페인트통·모자이크·흐림 차등 검사 8개 통과. Rayon 제거 전후 비교 프레임 18개 해시 유지.
- 새 표본 생성부터 실행한 숨김 콘솔 검사: 12개 영상, 순차 출력 2,040프레임, 각 표본 앞뒤 탐색 9회, 4K 취소 각 16회, 반복 생성·해제 검사 통과.
- 별도 NVIDIA/MF 인코더 B 프레임 표본에서 강화한 픽셀·정확한 탐색 검사를 통과했다. NVIDIA는 비교용 원본 생성에만 사용했으며 새 디코더 측정은 CPU 경로다.
- 스레드 제한 전후 26개 비교 프레임 해시가 같았다. 이후 B 프레임 시간 반올림 수정으로 잘못 고르던 한 프레임은 의도적으로 올바른 프레임으로 바뀌었다.
- 기준 XAML 15개 해시 유지. 사용자 화면 제어·화면 캡처는 수행하지 않았다.
- `git diff --check` 통과. 기존 작업 트리 변경은 보존했다.

입력 안전성: 메타데이터 64MiB, 압축 패킷 64MiB, 프레임 색인 200만 개 상한을 검사한다. 상자·샘플이 부모나 실제 미디어 범위를 벗어나면 실패한다. MP4 내부의 외부 파일·URL 참조는 다른 리더로 우회하지 않고 거절한다.

## 현재 성능 한계

전체 프레임을 원본 크기 BGRA로 받는 별도 콘솔 검사에서는 4K MP4 150프레임이 Rust 1,245.65ms, FFmpeg 2,135.96ms였다. 단일 실행 결과다. 작은 MPEG-4 표본은 여전히 Rust 소스 리더 경로가 느리며, 예를 들어 320×240 300프레임은 148.73ms 대 88.44ms였다. 이를 전체 편집기 속도 개선으로 일반화하지 않는다.

직접 MP4 경로가 모든 MP4 기능을 처리하는 것은 아니다. 분할 MP4, 여러 미디어 구간의 편집 목록, 암호화, 임의 트랙 변형, 다른 코덱 등은 별도 구현이 남는다. 형식 분류에 따라 Windows 소스 리더를 사용하는 경로도 남아 있다. MKV 직접 패킷 읽기, 오디오, 합성, 인터레이스·HDR·회전 적용, 저장·캡처·녹화·이미지 모델·타임라인 도메인의 전체 이전과 최종 앱 검증이 아직 필요하다.

## 재현과 산출물

- 구현: `src/EzShot.Native/src/container/`, `src/EzShot.Native/src/media/packet_decoder.rs`, `src/EzShot.Native/src/media/output.rs`, `src/EzShot.Native/src/work_pool.rs`.
- 전체 미디어 검사: `powershell -NoProfile -File scripts/Test-RustMedia.ps1 -OutputDirectory artifacts/migration/media-mp4-final -IncludeHighResolution`.
- 개별 표본 검사: `dotnet run --project tests/EzShot.NativeMedia.Tests -c Release -- <표본폴더> <기준FFmpeg> <결과JSON> <표본파일명>`.
- 전체 결과: `artifacts/migration/media-mp4-final/comparison.json`, `packet-cancellation.csv`.
- 같은 표본 비교: `artifacts/migration/media-validation/packet-highres.json`, `packet-workers4.json`.
- 스레드 비교: `packet-threads-1.txt`, `packet-threads-2.txt`, `packet-threads-4.txt`, `packet-threads-8.txt`, `packet-threads-4-lowlatency.txt`.
- B 프레임 수정 전 실패: `bframes-nvenc-final.json`; 수정 후: `bframes-nvenc-fixed.json`, `bframes-mf-fixed.json`.

위 파일은 개발·검증 산출물이다. 최종 설치 파일이나 전체 이전 완료본으로 제공하지 않는다. Windows 종료는 전체 목표 검증과 최종 결과 저장 후에만 수행한다.

## 공식 근거

- MP4 샘플 표: https://developer.apple.com/documentation/quicktime-file-format/sample_atoms
- Windows H.264 디코더 입력 형식: https://learn.microsoft.com/en-us/windows/win32/medfound/h-264-video-decoder
- MFT 입력·출력·비우기 규약: https://learn.microsoft.com/en-us/windows/win32/medfound/basic-mft-processing-model
- 작업자 설정: https://learn.microsoft.com/en-us/windows/win32/medfound/codecapi-avdecnumworkerthreads
- 로컬 Windows SDK 10.0.26100.0 `codecapi.h`는 자동 설정값을 -1로 설명한다. 문서 페이지의 값 설명과 차이가 있어 이 보고서에서는 실제로 지정한 값과 실측을 기록한다.
- 비교 패킷 체크섬 규약: https://ffmpeg.org/doxygen/trunk/framecrcenc_8c_source.html