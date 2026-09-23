# 캡처 영상 컷 편집 도입 검토

검토일: 2026-09-23. 제품 코드와 공식 프로젝트 자료를 조사했다. 구현·성능 측정·새 빌드는 수행하지 않았다. 통합 난이도와 우선순위는 조사에 근거한 기술적 판단이다.

최신 구현 범위: [영상 목록·타임라인 컷 편집 계획서](../plans/2026-09-23-video-library-timeline-cut-editor.md)에 여러 원본의 드래그 배치와 프리미어를 참고한 기본 편집 동작을 구체화했다. 아래 단일 영상 선행 제안과 다른 부분은 해당 계획서를 우선한다.

후속 요청 반영: 사용자가 영상 캡처 목록과 디스크 보관·필요 구간 메모리 적재 구조를 요청했다. 아래 한 영상 선행 제안보다 라이브러리 기반 설계를 우선하는 최신 범위와 현재 저장 방식의 정정은 [영상 목록·저장 구조 검토](E:/DEV/DEV_RND/EzShot/docs/superpowers/reports/2026-09-23-video-library-storage-review.md)를 따른다.

## 1. 권고

**간단한 컷 편집에는 현재 FFmpeg 처리 구조를 확장하고 EzShot의 WinUI 타임라인을 만드는 방식이 가장 적합하다.** 처음에는 캡처 영상 한 개 안에서 분할, 앞뒤 자르기, 중간 구간 삭제, 남은 구간의 순서 변경, 실행 취소를 제공한다. 여러 녹화 파일 합치기는 후속 단계로 분리하는 것이 좋다.

이미지 편집에서 ShareX 코어를 연결했던 것처럼, 영상도 계산을 오픈소스에 맡길 수 있다. 다만 조사한 후보에는 EzShot의 WinUI 화면에 그대로 붙이는 완성형 컷 편집 컨트롤이 없다. 기존 FFmpeg가 영상·오디오 처리를 맡고, EzShot이 편집 구간과 UI를 관리하는 구성이 현재 요구에 가장 잘 맞는다. FFmpeg는 영상·오디오 구간 추출과 연결 필터를 제공한다. [FFmpeg 필터 문서](https://ffmpeg.org/ffmpeg-filters.html#concat)

## 2. 현재 구현에서 재사용할 수 있는 것과 부족한 것

| 확인 항목 | 현재 코드 | 컷 편집에 필요한 확장 |
|---|---|---|
| 캡처·외부 영상 열기 | `VideoEditSource`가 한 개 영상 경로와 메타데이터 관리 | 원본 파일을 참조하는 편집 세션과 구간 목록 |
| 앞뒤 자르기 | `RecordingTrimRange` 한 개와 시작·끝 드래그 손잡이 | 여러 구간, 분할·삭제·재배치, 구간 선택 |
| 미리보기 | `MediaPlayerElement`와 FFmpeg로 만든 미리보기 MP4 | 삭제한 구간을 제외한 결과 타임라인 재생, 오디오 포함 |
| 미리보기 품질 | 최대 1280×720, 최대 15fps, `-an`으로 무음 | 탐색용 저해상도 미리보기와 정확한 컷 프레임 확인을 구분 |
| 재생 위치 처리 | 100ms 타이머 및 단일 트림 범위 반복 | 여러 구간의 원본 시간과 결과 시간 매핑; 단순 타이머 점프로 정확한 경계를 보장하지 않음 |
| 최종 출력 | FFmpeg로 MP4·GIF, 트림·배속·품질 적용 | 영상과 오디오에 동일한 구간 목록 적용 후 연결 |
| 영상 원본 수명 | 캡처 임시 원본은 저장 완료·취소·오류 처리 중 삭제될 수 있음 | 편집을 계속하는 동안 원본을 유지하는 소유·정리 규칙 |

근거 파일:

- [RecordingSaveDialog.xaml](E:/DEV/DEV_RND/EzShot/src/EzShot.App/Views/RecordingSaveDialog.xaml:69): 미리보기와 단일 트림 UI.
- [RecordingSaveDialog.xaml.cs](E:/DEV/DEV_RND/EzShot/src/EzShot.App/Views/RecordingSaveDialog.xaml.cs:150): 선택 구간과 재생 처리.
- [FfmpegCommandBuilder.cs](E:/DEV/DEV_RND/EzShot/src/EzShot.Core/Recording/FfmpegCommandBuilder.cs:578): 미리보기의 FPS·해상도 제한과 오디오 제외.
- [RecordingPage.xaml.cs](E:/DEV/DEV_RND/EzShot/src/EzShot.App/Views/RecordingPage.xaml.cs:515): 저장 및 임시 원본 정리.
- [VideoEditSource.cs](E:/DEV/DEV_RND/EzShot/src/EzShot.Core/Recording/VideoEditSource.cs:5), [RecordingTrimRange.cs](E:/DEV/DEV_RND/EzShot/src/EzShot.Core/Recording/RecordingTrimRange.cs:3): 현재 한 원본·한 구간 모델.

영상은 이미지처럼 모든 프레임을 메모리에 보관하는 방향으로 확장하지 않는다. 원본 파일을 디스크에 유지하고, 메모리에는 구간 정보와 제한된 썸네일·디코딩 캐시를 둔다. 기존 배속 입력, 빈 WAV 제외, GIF 디더링 끄기 정책을 유지해야 한다.

## 3. 오픈소스 후보 비교

| 후보 | 제공하는 기능·형태 | EzShot 적용 판단 |
|---|---|---|
| **FFmpeg** | 영상·오디오 추출, 연결, 재인코딩을 수행하는 라이브러리·명령줄 도구 | **권장.** 기존 명령 생성·프로세스 실행·진행률 구조를 재사용한다. 타임라인 UI와 편집 이력은 직접 구현한다. [공식 필터](https://ffmpeg.org/ffmpeg-filters.html#concat) |
| **LosslessCut** | 구간 잘라내기·순서 변경·연결·썸네일·파형·실행 취소를 갖춘 FFmpeg 기반 완성 앱 | 사용 흐름을 참고하기에 적합하다. Electron·React·TypeScript 기반이므로 WinUI 컨트롤처럼 바로 삽입할 수 없다. 외부 앱 실행은 가능하지만 편집 화면이 분리된다. [기능](https://github.com/mifi/lossless-cut), [기술 구성](https://github.com/mifi/lossless-cut/blob/master/package.json) |
| **MLT** | C/C++ 기반 영상 편집 프레임워크. 재생 목록, 구간 편집, 다중 트랙, 효과·전환을 구성 | 향후 여러 트랙·전환 효과로 확장한다면 유력하다. 현재 범위에서는 네이티브 연동, 미리보기 표면과 배포 의존성을 새로 다루는 비용이 크다. [공식 구조 문서](https://www.mltframework.org/docs/framework/) |
| **libopenshot** | C++ 영상 편집 라이브러리. 합성·애니메이션·시간 매핑·음성 믹싱, Python/Ruby 바인딩 및 Qt 플레이어 | 기능은 충분하지만 기존 C#·WinUI에 별도 연결 계층이 필요하다. 단순 컷 편집을 위해 도입하기에는 범위가 넓다. [공식 저장소](https://github.com/OpenShot/libopenshot) |

라이선스 판단은 단순히 “오픈소스이므로 복사 가능”으로 처리하면 안 된다.

- LosslessCut의 현재 `package.json`은 **GPL-2.0-only**이다. EzShot의 [NOTICE.md](E:/DEV/DEV_RND/EzShot/NOTICE.md:3)는 GPL v3 결합 배포를 명시한다. GPLv2-only와 GPLv3 코드를 하나의 프로그램으로 직접 결합하는 방식은 호환되지 않으므로, LosslessCut 코드를 그대로 이식하는 안은 권하지 않는다. 별도 앱으로 사용하는 것은 직접 코드 결합과 구분하여 검토한다. [LosslessCut 라이선스 표기](https://github.com/mifi/lossless-cut/blob/master/package.json), [GNU의 라이선스 호환 설명](https://savannah.gnu.org/maintenance/GnuGplTwoOrLater/)
- MLT 코어는 LGPL 계열이며 선택 모듈에 따라 GPL 구성도 있다. 실제 도입 모듈을 기준으로 확인해야 한다. [MLT 구성별 라이선스](https://www.mltframework.org/features/)
- libopenshot의 현재 저장소 안내는 LGPL-3.0-or-later이다. [공식 표기](https://github.com/OpenShot/libopenshot/blob/develop/README.md)
- FFmpeg도 빌드 옵션에 따라 LGPL/GPL 구성이 달라진다. 현재 프로젝트의 LGPL 검증 정책과 기존 인코더 구성을 유지한다. [FFmpeg 공식 안내](https://ffmpeg.org/legal.html)

## 4. 권장하는 간단한 사용 흐름

1. 녹화 종료 또는 영상 파일 열기 → EzShot 영상 편집창.
2. 위에는 미리보기, 아래에는 썸네일이 있는 한 줄 타임라인.
3. 재생 헤드를 놓고 **분할** → 잘린 구간을 선택하여 **삭제**. 삭제하면 뒷구간이 자동으로 붙는다.
4. 클립 양 끝을 드래그해 길이를 조정하고, 클립을 드래그해 순서를 바꾼다.
5. 실행 취소·다시 실행 후 MP4 또는 GIF로 저장한다. 기존 소수 배속·출력 옵션을 유지한다.

예: 30초 녹화에서 8~12초를 지우면 결과는 `[원본 0~8초] → [원본 12~30초]`, 총 26초다. 이미지 자체를 매번 합성하는 것처럼 컷 조작마다 새 동영상 파일을 만들지 않고, 편집 구간 목록만 바꾼다.

```text
원본 영상 파일 + 원본 오디오·시간 기준
                 ↓
EzShot 편집 구간 목록·순서·실행 취소
          ↙                    ↘
미리보기 재생             저장 시 FFmpeg 처리
                         ↓
                    최종 MP4 / GIF
```

캡처 목록에 영상을 계속 보관하고 여러 파일을 드래그해서 합치는 기능까지 원한다면, 현재 이미지 기록 모델과 별개로 영상 파일 수명·용량·프로젝트 저장을 추가 설계해야 한다. 이는 한 영상 안의 컷 편집보다 큰 후속 범위다.

## 5. 구현 전에 결정하고 확인할 핵심

### 정확한 컷을 기본 저장 방식으로

첫 버전은 원본의 보존 구간을 영상과 오디오에서 같은 기준으로 추출하고, 각 구간의 시간을 정규화해 연결한 뒤 출력 인코더로 저장한다. 재인코딩 비용과 손실 압축에 따른 품질 변화는 있지만, 키프레임 사이의 위치도 편집 대상으로 삼을 수 있다. 실제 프레임 경계와 오디오 샘플에 맞춘 검증이 필요하다. FFmpeg `concat`은 구간별 시작 타임스탬프 0 및 입력 형식 일치 등의 조건이 있다. [FFmpeg 연결 규칙](https://ffmpeg.org/ffmpeg-filters.html#concat)

**무손실 고속 컷은 후속 옵션**으로 두는 편이 낫다. LosslessCut도 일반 무손실 절단의 시작 위치가 키프레임에 영향을 받으며, 임의 위치를 처리하는 Smart Cut을 실험 기능으로 안내한다. “빠른 저장”과 “지정 프레임에서 정확하게 절단”을 같은 보장으로 표현해서는 안 된다. [LosslessCut 절단 정확도 설명](https://github.com/mifi/lossless-cut/blob/master/docs/troubleshooting.md#cutting-times-are-not-accurate)

### 미리보기는 따로 검증

현재 15fps 무음 프록시를 그대로 두면 소리 기준 편집과 정확한 프레임 확인이 어렵다. 저해상도 탐색용 영상은 재사용하되, 정지한 컷 위치는 원본 프레임을 확인하고 오디오도 들을 수 있어야 한다. 원본 FPS가 정수라는 가정만으로 외부 영상의 프레임 위치를 계산하지 않고 타임스탬프를 기준으로 삼는다.

Windows의 `MediaComposition`/`MediaClip`은 클립 조합과 미리보기 스트림 생성을 제공하므로, 기존 `MediaPlayerElement`와 연결하는 후보로 작은 실험을 먼저 할 가치가 있다. 이는 오픈소스 편집기 도입과는 다른 Windows 플랫폼 기능이며, 현재 WinUI 앱에서의 실제 지원 코덱·탐색·배속·별도 녹음 오디오 동기화는 아직 검증하지 않았다. 검증 없이 끊김 없는 실시간 재생을 약속하지 않는다. [Microsoft 편집·미리보기 안내](https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/media-compositions-and-editing)

### 저장·성능·원본 보호

- 원본 시간과 편집 후 시간을 구분한다. 최종 길이는 보존 구간 길이의 합에 기존 배속 정책을 적용해 산출한다.
- 시스템 오디오의 녹음 시작 지연, 짧은 WAV, 빈 WAV, 오디오 없는 입력을 각 컷 경계에서 처리한다. GIF는 무음으로 저장한다.
- 편집 중 원본은 유지하고, 저장 실패·취소 후 재시도에 필요한 파일을 삭제하지 않도록 소유 범위를 다시 정한다.
- 썸네일은 작은 크기와 제한된 개수로 생성·캐시한다. 탐색 요청 취소와 최신 요청만 반영하는 처리가 필요하다.
- 다수 구간을 단순한 FFmpeg 분기 필터로 무제한 연결하면 디코딩·버퍼 비용이 커질 수 있다. 긴 4K 영상과 많은 컷에서 실제 메모리·탐색 시간을 측정한 뒤 입력 탐색과 처리 전략을 확정한다.
- 설치 환경에서 선택되는 FFmpeg 실행 파일에 필요한 `trim`, `atrim`, `setpts`, `asetpts`, `concat` 및 오디오 보정 필터가 있는지 확인한다. 현재 저장소의 FFmpeg 배포 방식은 외부 설치도 허용하므로 특정 로컬 바이너리 기능을 일괄 가정하지 않는다.

## 6. 권장 진행 순서

1. **기술 검증:** 같은 영상에서 3개 구간을 남긴 결과를 음성 포함 미리보기하고, FFmpeg 출력의 경계 프레임·소리 표식을 비교한다. 이 단계에서 미리보기 경로를 확정한다.
2. **한 영상 컷 편집:** 분할·삭제·양 끝 조정·순서 변경·실행 취소와 기존 저장 옵션을 통합한다.
3. **검증:** 첫/마지막 프레임, 인접한 컷, 짧은 구간, 전체 삭제 방지, 배속, 무음/지연/짧은 오디오, 저장 실패, 긴 영상·고해상도 성능을 확인한다. 기존 단일 트림 동작과 최종 출력도 비교한다.
4. **후속 확장:** 영상 목록에서 여러 녹화 합치기, 프로젝트 재열기, 무손실 고속 저장. 여러 트랙·전환·합성이 필수가 되는 시점에는 MLT 도입을 다시 평가한다.

현재 검토만으로 필요한 첫 단계는 충분히 가능하다고 판단한다. **LosslessCut은 사용 흐름의 참고 대상으로, 기존 FFmpeg는 실제 처리 엔진으로 사용하고 EzShot UI와 편집 구간 모델을 확장하는 방향을 권장한다.**
