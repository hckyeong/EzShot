# Rust 미리보기 프레임 선택기 진행 보고서

작성일: 2026-12-01. 전체 백엔드 이전은 진행 중이다.

## 구현 범위

원본 디코더에서 NV12 프레임을 보관하고 출력 시각에 필요한 프레임만 BGRA로 변환한다. 출력 FPS·배속·원본 시작 오프셋을 반영하는 32바이트 요청 구조체와 C ABI, 관리 연결 계층을 추가했다. 같은 원본 프레임이 여러 출력 시각에 대응하면 변환 결과를 재사용한다. 기존 순차 읽기 API의 탐색·취소·수명 계약을 유지한다.

FFmpeg의 AVTB 시간 단위, 프레임 격자 반올림과 EOF 올림을 독립 구현했다. 원본을 프레임 단위로 읽는 Windows 디코더 자체의 작업은 그대로 필요하다. 모든 원본 디코딩을 생략하는 최적화는 아니다.

직접 MP4 경로와 Windows 소스 리더에서 회전값이 반대인 문제를 90도·270도 표본으로 재현했다. 미디어 정보의 회전 규약을 Windows 소스 리더에 맞추고, 실제 화면 방향으로 회전한 픽셀을 별도 비교했다.

## 검증 결과

- Rust 검사 36개 통과. 별도로 격리 실행한 성능 검사 1개도 통과했다. 처음 전체 검사 호출에서 표본 환경 변수 이름을 잘못 지정해 10개가 입력 부재로 실패했으며, 올바른 EZSHOT_MEDIA_SAMPLES로 재실행한 결과다.
- 기존 표본 13개·2,190프레임, 탐색·취소·파일 해제 검사를 통과했다.
- 고정 FPS, 가변 FPS, B프레임 MP4·MKV, MPEG-4의 5개 파일 × 4개 시간 설정을 비교했다. 각 출력이 선택한 원본 PTS를 FFmpeg의 프레임 체크섬 기록으로 확인했다. 시간 비교 오차는 마이크로초 변환에 따른 최대 5개의 100ns tick이다.
- H.264 픽셀 차이는 채널 최대 3, 평균 1 미만이다. MPEG-4는 기존 Windows 디코더와 FFmpeg 사이에도 색·디코딩 차이가 존재한다. 선택한 원본을 Windows에서 직접 읽은 픽셀과 새 선택기 출력이 정확히 같은지 별도로 검증했다. MPEG-4의 FFmpeg 픽셀 동등성까지 해결됐다는 의미가 아니다.
- 30FPS 원본 150프레임에서 10FPS 출력은 색 변환 50회, 60FPS 출력은 300프레임을 제공하면서 색 변환 150회다. 반복 프레임 재사용, 역방향 탐색, EOF, 취소 후 복구도 확인했다.
- 기준본 XAML 15개 해시는 모두 동일하다. 실제 사용자 창이나 입력은 조작하지 않았다.

## 엔진 단위 성능

같은 4K 원본 5초·150프레임을 10FPS로 준비했다. 준비된 디코더에서 처리한 시간이며, 초기 디코더 생성과 실제 화면 제출 시간은 포함하지 않는다. 워밍업 1회 이후 실행 순서를 교차한 6회 결과다.

| 경로 | 중앙값 | 디코딩 | 색 변환 |
|---|---:|---:|---:|
| 모든 원본 변환 | 983.729ms | 150 | 150 |
| 선택한 프레임만 변환 | 824.468ms | 150 | 50 |

중앙값 기준 약 16.2% 단축이다. 출력 프레임 지문과 선택 시각이 같은지 함께 검사했다. 취소 8회는 신호부터 완료까지 21.992~40.943ms였고, 이후 재탐색 결과도 일치했다. DLL 크기는 이 단계에서 616,448바이트다.

원시 자료: artifacts/migration/media-sampling-final/comparison-final.json, sampler-conversion.csv, sampler-cancellation.csv, rotation-fixed.json. 비교 실패 후 분리 검사 근거는 artifacts/migration/media-matroska-final/sampling-mpeg4-check.json 및 sampling-source-trace.json에 보존한다.

## 남은 작업

실제 편집기의 VideoCompositionFrameSource는 아직 기존 FFmpeg 경로다. 새 선택기를 연결하기 전에 자르기·회전·크기 조절·레이어·효과 합성의 Rust 구현과 출력 비교를 진행한다. 오디오·녹화·인코딩·내보내기·이미지 렌더링·저장 등 전체 이전 및 최종 제품 검증도 남아 있다. 이번 결과를 전체 이전 완료나 설치본 교체로 표시하지 않는다. Windows 종료는 전체 목표를 검증한 뒤 수행한다.

## 공식 근거

- Source Reader 탐색 계약: https://learn.microsoft.com/en-us/windows/win32/api/mfreadwrite/nf-mfreadwrite-imfsourcereader-setcurrentposition
- FFmpeg FPS 선택·EOF 규칙: https://www.ffmpeg.org/doxygen/8.1/vf__fps_8c_source.html
- Windows 회전 속성: https://learn.microsoft.com/en-us/windows/win32/medfound/mf-mt-video-rotation
- 회전 열거값: https://learn.microsoft.com/en-us/windows/win32/api/mfapi/ne-mfapi-mfvideorotationformat