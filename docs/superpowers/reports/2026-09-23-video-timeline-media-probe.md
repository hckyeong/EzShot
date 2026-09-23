# 영상 타임라인 미디어 0단계 검증

검증일: 2026-09-23. 제품 코드와 솔루션을 변경하지 않고 별도 .NET 10 Windows 콘솔 검사기 및 기존 LGPL FFmpeg로 측정했다. 설치 파일을 만들거나 창·포커스를 조작하지 않았다. 모든 MediaPlayer는 `IsMuted=true`로 실행했다.

## 판단

`MediaComposition.GeneratePreviewMediaStreamSource`와 `MediaPlayer`는 FPS·오디오를 보존하는 제한 해상도 프록시를 사용하는 미리보기 후보로 사용할 수 있다. **4K 원본 직접 연결은 반복 해제 후 메모리가 계속 증가하여 현재 자원 검증을 통과하지 못했다.** 서로 다른 파일 경로 100개의 작은 표본에서는 프로세스 메모리와 핸들이 클립 수에 비례해 열 배 증가하지 않았다. 이것은 동시 디코더 수나 GPU 메모리의 엄격한 상한을 증명하지 않는다.

최종 내보내기는 클립별 FFV1·PCM NUT 중간 파일을 순차 생성하고 concat demuxer에서 H.264·AAC를 한 번 인코딩하는 경로가 표본 검증을 통과했다. 별도 WAV의 시작 지연, 짧은 오디오의 뒤 무음, 내장 오디오, 무음 클립을 함께 연결했다.

## 재현

```powershell
& scripts/Test-VideoTimelineMedia.ps1 -Include4K
```

SDK 기본 경로는 `artifacts/toolchain/dotnet10/dotnet.exe`, FFmpeg는 `third_party/ffmpeg/bin/ffmpeg.exe`다. 출력은 `artifacts/video-timeline-probe/<실행시각>` 아래 새 폴더이며 기존 결과를 덮어쓰거나 삭제하지 않는다. Windows SDK 검색 경로 접근이 샌드박스에서 거부되어 빌드에 승인된 확장 권한이 필요했다. 제품 SDK·런타임이나 설정을 변경하지 않았다.

검사 구현: `tests/EzShot.VideoMediaProbe/Program.cs`. 최종 실행 근거는 `artifacts/video-timeline-probe/20260923-152506/`다. 앞선 별도 경로 100개 검사는 `20260923-152307/results.json`, 최초 표시 대상 없는 검사의 실패는 `20260923-151919/results-no-surface.json`에 보존했다.

## 표본과 출력 정확도

| 원본 | 영상 | 오디오 | 사용 구간 |
|---|---|---|---|
| 캡처 MKV | 빨강, 640×360, 30fps, 5초 | 별도 48kHz WAV, 440Hz 3초, 시작 지연 0.75초 | 0.5~2.5초 |
| 외부 MP4 | 초록, 854×480, 24fps, 5초 | 내장 44.1kHz AAC, 880Hz | 1~3초 |
| 무음 MP4 | 파랑, 320×240, 60fps, 5초 | 없음 | 2~4초 |

캡처 미리보기용 MP4는 영상 스트림을 복사하고 지연·뒤 무음을 적용한 AAC를 추가했다. 원본 30fps를 보존했고 기존 15fps 무음 프록시는 사용하지 않았다. 나머지 두 MP4는 원본 그대로 합성에 넣었다.

FFmpeg `trim/setpts`, `adelay/apad/atrim/asetpts`, 해상도·샘플률·채널 정규화를 적용했다. 직접 concat 필터 출력과 순차 FFV1/PCM NUT → concat demuxer 출력 모두 다음 결과였다.

- H.264 영상 180프레임, 6.000초. 0~59 빨강, 60~119 초록, 120~179 파랑으로 모든 프레임을 확인했다.
- 0~0.2초 RMS 0, 0.3~1.9초 440Hz/RMS 약 2047, 2.1~3.9초 880Hz/RMS 약 2046, 4.1~5.9초 RMS 0.
- AAC를 PCM으로 풀면 패딩 포함 6.016초였다. 컨테이너 영상은 6초이며 이 16ms를 실제 타임라인 길이로 사용하지 않는다.
- `MediaComposition.GetThumbnailAsync`의 0.05·1.95·2.05·3.95·4.05·5.95초 디코딩 픽셀도 각각 의도한 색상이었다.

색 표본은 컷 순서·경계 확인용이다. 단색 영상이므로 움직임의 개별 프레임 누락·중복이나 다양한 GOP의 탐색 정확도는 증명하지 않는다.

## 탐색·배속·자원

아래는 `20260923-152307` 실행이다. 10·100개는 각각 별도 MP4 파일 경로이며 원본 내용은 세 표본의 복사본이다. 순서대로 3 → 10 → 100 → 10클립을 열고 플레이어 해제 후 GC 및 2초 대기했다. 메모리는 현재 검사 프로세스의 PrivateBytes다.

| 클립 수 | 열림 지연 | 끝 도달 메모리 | 끝 도달 핸들 | 해제 뒤 메모리 | 해제 뒤 핸들 |
|---|---:|---:|---:|---:|---:|
| 3 | 158.0ms | 157.5MiB | 1398 | 153.0MiB | 1271 |
| 10 | 143.2ms | 163.1MiB | 1447 | 158.9MiB | 1256 |
| 100 | 139.8ms | 169.0MiB | 1459 | 120.0MiB | 907 |
| 10 재개 | 253.5ms | 167.4MiB | 1476 | 124.6MiB | 903 |

40회 `PlaybackSession.SeekCompleted`가 도착했고 Position은 요청값과 일치했다. 지연은 7.1~431.9ms, 평균 122.7ms였다. 이는 플레이어 보고 위치이며 실제 프레임 PTS 오차 측정과 구별한다. 0.8·1.37·2.5배속은 지원 범위 확인과 실제 1초 재생에서 전진량을 기록했다. 3클립 6초 전체 연속 재생은 6.024초 뒤 종료 이벤트를 받았다. 10·100클립은 시작 부근 배속과 끝 부근 탐색·종료를 검사했으며 전체 20·200초 완주 시험은 아니다.

창 없는 `MediaPlayer`에 비디오 프레임 서버를 끈 최초 시도는 열린 뒤 첫 탐색 이벤트가 15초 동안 도착하지 않았다. `IsVideoFrameServerEnabled=true` 및 `VideoFrameAvailable` 수집에서는 통과했다. 표시 대상이 없어서 발생한 것으로 추정하지만 원인을 확정하지 않았다. 실제 WinUI `MediaPlayerElement`가 연결된 일반 렌더링 경로는 별도 제품 화면 검사 대상이다. 100ms 타이머에서 컷마다 강제로 탐색하는 방식은 사용하지 않았다.

## 4K와 프록시 반복 재생

빨강·초록·파랑 각각 3840×2160/30fps/5초 H.264 원본을 만들고 같은 6초 합성을 세 번 열기·탐색·배속·전체 재생·해제했다. 각 회차 해제 후 GC 및 2초 대기한 수치다.

| 조건 | 1회 뒤 메모리/핸들 | 2회 뒤 메모리/핸들 | 3회 뒤 메모리/핸들 |
|---|---:|---:|---:|
| 4K 원본 + 합성 썸네일 | 441.8MiB / 1299 | 823.9MiB / 1525 | 1206.0MiB / 1632 |
| 4K 원본, 썸네일 제외 | 437.0MiB / 1169 | 819.1MiB / 1428 | 1203.6MiB / 1705 |
| 1280×720/30fps 프록시 + 썸네일 | 162.6MiB / 1134 | 266.8MiB / 1131 | 224.9MiB / 806 |

4K 원본은 매회 약 380MiB씩 잔류량이 증가했다. 썸네일을 제외해도 같아 썸네일 생성만의 문제는 아니다. 프레임 서버·MediaComposition·코덱 자원의 정확한 잔류 원인은 이번 실험에서 특정하지 않았다. Windows의 내부 캐시인지 영구 누수인지도 3회·2초 대기만으로 단정하지 않는다. 따라서 원본 4K 직접 연결을 제품의 메모리 제한 경로로 채택하지 않는다.

720p 프록시는 세 번째 종료 후 메모리와 핸들이 회수되었으며 원본 4K처럼 매회 선형으로 증가하지 않았다. 다만 3회 검사이므로 장시간 상한 보장이 아니다. 이 4K 표본에는 처음부터 오디오가 없다. 오디오 보존·지연 정확도는 위 기본 세 소스 시험으로 별도 검증했다.

4K 전체 재생은 6.092~6.102초, 720p는 6.026~6.037초 뒤 종료됐다. 30fps 원본 180프레임 구간에서 프레임 서버 이벤트는 360~361회였으므로 이벤트 수를 원본 프레임 수로 해석하면 안 된다. 종료 이벤트가 온 사실과 누락·중복 원본 프레임의 부재를 구분한다.

근거: `20260923-152506/4k/results.json`, `artifacts/video-timeline-probe/4k-no-thumbnails/results.json`, `artifacts/video-timeline-probe/4k-proxy/results.json`. 썸네일 제외 재현은 검사기 인자 `--playback-only --skip-thumbnails`다. 최종 검사기 빌드는 경고·오류 없이 통과했고 기본·4K·프록시 검사 프로세스는 모두 정상 종료했다. 정상 종료는 측정이 끝났다는 뜻이며 위 4K 자원 문제까지 통과했다는 뜻은 아니다.

## 한계와 후속 확인

- 실제 소리 재생·청감, Windows 오디오 장치의 출력 지연 및 영상과 음성의 청각적 동기화는 확인하지 않았다. 오디오는 최종 출력 PCM의 신호로만 확인했다.
- MediaPlayer 프레임 이벤트 수는 표시 프레임 PTS를 식별하지 않으므로 누락·중복 프레임 수와 같지 않다. CopyFrameToVideoSurface 및 실제 화면 출력은 이번 비UI 검사에서 하지 않았다.
- 작업 집합과 PrivateBytes·핸들을 측정했으며 GPU 전용/공유 메모리, 별도 미디어 시스템 프로세스, 코덱별 디코더 개수는 측정하지 않았다.
- 실제 100개 상이한 콘텐츠·긴 녹화·가변 프레임률·손상 파일·디스크 부족·취소/재시도는 별도 제품 통합 검사 대상이다.

## 공식 근거

- [Microsoft MediaComposition 편집·미리보기](https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/media-compositions-and-editing): 편집 후 새 미리보기 소스를 생성하며 종료 시 소스 참조를 해제한다.
- [Microsoft MediaPlayer 프레임 서버](https://learn.microsoft.com/en-us/windows/apps/develop/media-playback/play-audio-and-video-with-mediaplayer): 프레임 서버와 일반 표시 경로를 구분한다.
- [Microsoft MediaPlayer API](https://learn.microsoft.com/en-us/uwp/api/windows.media.playback.mediaplayer): 구식 플레이어 탐색 이벤트 대신 PlaybackSession 이벤트를 사용한다.
- [FFmpeg 필터 문서](https://ffmpeg.org/ffmpeg-filters.html): trim은 타임스탬프를 초기화하지 않으므로 setpts/asetpts가 필요하며 concat 입력의 형식과 시작 시간 기준을 맞춘다.
