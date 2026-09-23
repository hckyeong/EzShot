# ShareX 편집 엔진 연결 구현 결과

작성일: 2026-09-10

상태: 도구·효과·출력 연결 및 백그라운드 자동 검사 완료. 실제 WinUI 입력·모니터 배율 검수와 설치 배포 검증은 별도다.

브랜치: `codex/sharex-editor-migration-plan`

사용자 요청에 따라 부모 에이전트가 계획을 읽고 세 명의 `gpt-6-astra`·`medium` 서브에이전트에 코어/세션, 합성기, WinUI 연결을 분담했다. 재위임 없이 부모가 효과 카탈로그·의존성·통합 검사·빌드·문서를 담당했다. 기존 녹화·GIF 수정과 참고 이미지 삭제 상태는 보존했다.

## 1. 실제 연결 구조

`ImageEditorWindow` → `ShareXEditorSession` → 고정 ShareX의 코어·주석·이력·효과 → `ShareXSceneRenderer` → WinUI 픽셀 버퍼 또는 PNG 출력.

- 원본: `ShareX/ShareX.ImageEditor`, 커밋 `651b1d8de4bc1f874790870560314670cd038684`.
- 고정 원본 558개 파일과 해시는 `third_party/sharex-image-editor/`에 보존한다. 기존 스크롤 엔진 원본과 별도다.
- 새 프로젝트: `src/EzShot.ImageEditing.ShareX/`. 원본 코어는 직접 링크하며 변경본 4개는 `Upstream/`에서 컴파일한다.
- Avalonia의 창·메시지 루프·패키지를 사용하지 않는다. ONNX·DirectML 기반 별도 AI 도구도 가져오지 않았다. 순수 Skia 배경 제거 효과는 포함한다.
- SkiaSharp·SkiaSharp.HarfBuzz 3.119.4, HarfBuzzSharp 8.3.1.5. 시스템 글꼴을 조회하며 Windows 글꼴 파일은 배포하지 않는다.
- .NET SDK 10.0.401, 앱·편집 엔진은 .NET 10. 기존 Core·Infrastructure의 .NET 8 대상은 유지한다. 로컬 SDK는 `artifacts/toolchain/dotnet10/`에 별도 확보했다.

화면·PNG는 주석을 포함하는 같은 합성기를 사용한다. 선택 핸들과 인라인 입력기는 출력에서 제외한다. 표시마다 PNG를 인코딩하지 않고 BGRA32·미리 곱한 알파·행 간격을 맞춰 `WriteableBitmap`에 복사한다. 원본 PNG는 그대로 보존하고 저장 시 현재 편집 세션의 PNG만 사용한다.

구형 `ImageEditDocument` 계열 5개 파일, `ImageEditRenderService`, 구형 모델 전용 검사를 제거했다. 두 편집 엔진을 병행하거나 실패할 때 이전 엔진으로 돌아가는 경로는 없다.

## 2. UI 도구·명령 30개 대응표

공통 연결은 `ImageEditorWindow.Ui.cs`의 옵션/명령 → `ShareXEditorSession.SelectTool/SetOption/Execute`다. 아래 주석 클래스의 원본 경로는 `src/ShareX.ImageEditor/Core/Annotations/`, 효과 클래스는 `Core/ImageEffects/`다. 원본 기준점과 변경 파일 해시는 `EZSHOT-PORT-MAP.json`에 기록한다.

| UI ID | 실제 엔진·속성 | UI 값과 의미 |
| --- | --- | --- |
| Select | `EditorCore` 포인터·선택·정렬, 세션 선택 명령 | 이동·지원 주석 크기/회전 핸들, 복제·삭제·앞/뒤·맨앞/맨뒤 |
| Pen | `FreehandAnnotation` | 색상·선 굵기 |
| Rectangle | `RectangleAnnotation` | 색상·선 굵기, `fill` 없음/단색 |
| Ellipse | `EllipseAnnotation` | 색상·선 굵기, `fill` 없음/단색 |
| Line | `LineAnnotation` | 색상·선 굵기 |
| Arrow | `ArrowAnnotation.Style` | 색상·선 굵기, 끝/양쪽 화살촉 |
| Text | `TextAnnotation` | 내용·글꼴·글자 크기·왼쪽/가운데/오른쪽 정렬, 캔버스 인라인 입력 |
| SpeechBalloon | `SpeechBalloonAnnotation` | 텍스트와 동일 설정, 꼬리 핸들 |
| Step | `NumberAnnotation`, `NumberCounter` | 시작 번호 1~999, 색상·글자 크기, 생성 후 자동 증가 |
| Image | `ImageAnnotation`, `InsertImage` | PNG/JPEG/BMP/WebP 파일을 독립 비트맵 주석으로 삽입 |
| Emoji | `EmojiAnnotation`, `ShareXStickerRenderer` | 미소/확인/주의/별, 기본 48·8~256px |
| Cursor | `CursorAnnotation`, `ShareXStickerRenderer` | 화살표/손/텍스트 커서, 기본 48·8~256px |
| Highlight | `HighlightAnnotation.FillColor` | 색상·불투명도 기본 35·1~100% |
| SmartEraser | `SmartEraserAnnotation` | 사각 영역을 주변 픽셀로 채움 |
| Blur | `BlurAnnotation.Amount` | 강도 기본 10·1~100 |
| Pixelate | `PixelateAnnotation.Amount` | 블록 기본 12·2~100px |
| Magnify | `MagnifyAnnotation.Amount` | 배율 기본 2·1~10 |
| Spotlight | `SpotlightAnnotation.DarkenOpacity` | 주변 어둡기 기본 60·0~100% |
| Crop | `CropAnnotation` 영역 → `CropImageEffect` | 자유/원본/1:1/16:9/4:3. 영역 선택 후 버튼 또는 Enter 확정, Esc 취소 |
| CutOut | `CutOutAnnotation` 영역 → `EditorCore.CutOut` | 가로/세로 띠 선택. 버튼 또는 Enter 확정, Esc 취소 |
| Rotate | `Rotate90CW/Rotate90CCW/Rotate180ImageEffect` | 오른쪽 90°/왼쪽 90°/180° |
| Flip | `FlipHorizontal/FlipVerticalImageEffect` | 좌우/상하 |
| Resize | `ResizeImageEffect` | 현재 크기로 초기화, 1~32768px, 원본 비율 유지/자유 |
| CanvasSize | `ResizeCanvasImageEffect` | 현재 크기로 초기화, 1~32768px, 오른쪽/아래 캔버스 확장·절단 |
| AutoCrop | `AutoCropImageEffect.Tolerance` | 기본 10·0~100 |
| Background | 세션 `DrawBackground` 공통 Skia 합성 | 단색/그라데이션/투명, 첫색·끝색. 기존 투명 영역 뒤에 합성 |
| Padding | `ResizeCanvasImageEffect` 네 방향 | 기본 24·0~512px |
| RoundedCorners | `RoundedCornersImageEffect.CornerRadius` | 기본 16·0~256px |
| Shadow | `ShadowImageEffect` | 흐림 기본 24·0~100, 불투명도 기본 40·0~100% |
| Effects | `ShareXEffectCatalog` → 원본 효과 클래스 | 검색 가능한 230개 효과와 각 효과의 실제 매개변수 |

신규 주석은 기본 빨강·선 굵기 4px·글자 크기 24px를 사용하고 UI의 공통 선택값으로 변경한다. 선택한 주석은 해당 주석의 실제 값을 옵션 행에 복원한다. 옵션 입력 중 또는 한글 조합 중에는 입력기를 재생성하지 않는다.

17종 주석은 생성·PNG 반영·Undo/Redo를 실제 세션 입력으로 검사했다. 나머지 이미지 명령은 주석을 합성해 적용하고 한 번의 Undo로 원래 이미지와 편집 가능한 주석을 복원한다. 단순 선택·미완성 입력 취소는 이력을 추가하지 않는다. 초기화는 원본을 복원하고 이력도 비운다.

### UI와 원본 차이를 확인해 수정한 부분

- 스마트 지우개의 임시 `radius` 옵션을 제거했다. 원본은 사각 영역과 주변 픽셀을 사용하는 방식이다.
- 캔버스 크기의 비율 옵션은 실제 명령에 없는 무효 옵션이라 제거했다. 이미지 크기 조절의 비율 옵션은 유지한다.
- 배경의 두 색상 입력을 옵션 한 줄에 연결했다. 배경은 기존 불투명 픽셀을 다시 칠하는 기능이 아니다.
- 원본 Avalonia 화면이 직접 생성하던 이모지는 코어 생성기에 연결하여 EzShot 포인터 입력으로도 생성된다.
- 선택만 고정·5개 드롭다운·그리기 순서·텍스트 위치·공통/추가 옵션 한 줄 배치는 유지했다. 최초 HTML 시안은 수정하지 않았다.

## 3. 효과·비동기·입력

`ShareXEffectCatalog.All`은 원본 발견 규칙대로 실제 인스턴스 생성 가능한 효과 230개를 등록한다. `ShareXEffectLocalization`에 한국어 이름·분류·설정·선택값을 대응시킨다. 슬라이더·숫자·체크·열거형·색상·문자열·파일 경로의 7종 매개변수를 원본 `EffectParameter.Apply`에 전달한다. 원본 클래스 생성자의 값과 화면 기본값이 다르면 원본 매개변수의 기본값을 따른다.

자원이 필요한 네 효과는 이미지 파일 또는 폴더를 선택해야 한다. 자원이 없을 때 성공한 것처럼 원본을 반환하지 않고 오류를 표시한다. 전체 230개 효과를 별도 표본 이미지에 적용해 유효한 PNG와 입력 원본 보존을 확인했다. 모든 값 조합의 품질까지 검증했다는 의미는 아니다.

미리보기는 작업 비트맵을 별도로 사용한다. 효과 확정만 이력에 기록하며 취소는 세션을 변경하지 않는다. 효과 슬롯은 세션당 하나로 제한하고 대기 중에는 새 전체 비트맵을 만들지 않는다. 세션·리비전·미리보기 버전·취소 토큰을 검사해 늦은 결과를 폐기한다. 원본 `ImageEffectContext`에도 취소 토큰을 전달한다. 협력 취소를 지원하지 않는 원본 효과는 계산 완료 후 결과가 폐기될 수 있다.

효과 적용 중에는 도구·옵션·기록·출력 재진입을 막고 취소와 창 닫기를 허용한다. 기록 전환 시 이전 이미지 표시를 즉시 비우며 비동기 파일·이미지 로드의 세션과 버전을 확인한다.

한글 인라인 입력기는 조합 시작/종료를 추적한다. Enter 확정·Esc 취소·선택 텍스트 두 번 클릭 재편집을 연결했다. 출력 직전에 인라인 텍스트와 포인터 입력을 중앙에서 확정한다. Ctrl+C는 선택 주석 복사, Ctrl+Shift+C는 전체 이미지 복사, Ctrl+V는 주석 붙여넣기, Ctrl+D는 복제다. 입력 컨트롤 안의 키는 해당 컨트롤에 맡긴다.

## 4. 이식 시 확인해 수정한 원본 문제

| 변경본 | 확인한 원인과 수정 |
| --- | --- |
| EditorCore.cs 및 Host partial | 드래그 취소 API·완료 시 단일 이력·선택 속성 이력·이모지 생성 연결을 추가했다. 활성 주석 비트맵도 삭제·초기화·합성·종료에서 해제한다. |
| EditorHistory.cs | Undo/Redo에서 꺼낸 이미지 스냅샷의 소유권을 확인하고 복원 후 해제한다. 원본 한도인 이미지 이력 5개·주석 이력 50개는 유지한다. |
| EditorMemento.cs | 복원 시 주석을 독립 복제하며 스냅샷이 소유한 이미지 주석을 해제한다. |
| GammaImageEffect.cs | SkiaSharp 3.119.4에서 null 알파 테이블이 예외를 발생시켜 0~255 항등 테이블로 교체했다. |

입력 이미지는 디코딩 전에 6,400만 화소 한도를 검사한다. Resize·CanvasSize·Padding·Shadow는 원본 계산식으로 예상 크기를 계산해 같은 한도를 할당 전에 검사한다. 이 값은 모든 원본 효과의 중간 버퍼를 제한하는 전역 메모리 예산은 아니다.

## 5. 검증 결과와 범위

최종 로그·TRX·원본 해시 대조·성능 원자료는 `output/sharex-editor-engine-20260910/`에 보관한다. 제품에 디버그 로그를 추가하지 않았다.

| 검사 | 결과 |
| --- | --- |
| ShareX 엔진 | 326개 통과. 효과 230종 실제 실행, 17종 주석 입력, 변형·원본·PNG·선택·이력·취소·메모리 소유권·긴 이미지 포함 |
| 기존 Core | 671개 통과. 창의 공개 API·기록·저장·입력·옵션 행 연결 검사 포함 |
| Infrastructure | 88개 통과. 저장·설정·녹화·빈 WAV 기반 기능 포함 |
| ScrollTarget | 백그라운드 검사 77개 통과. 실제 창을 띄우는 두 검사 클래스는 제외 |

총 1,162개 자동 검사가 통과했다. 최종 Release x64 전체 솔루션 빌드도 경고 0개·오류 0개로 통과했다. 별도 단독 성능 재측정은 기존 326개 엔진 검사에 포함된 검사의 반복이므로 총수에 중복 합산하지 않는다.

기존 .NET 8 검사 프로젝트는 `DOTNET_ROLL_FORWARD=Major`로 새 앱과 같은 .NET 10 런타임에서 실행했다. 구형 모델명 기반 검사는 새 엔진의 실제 상태·픽셀 검사로 대체했으며 저장·기록·포커스의 기존 사용자 계약은 유지했다.

성능은 별도 Release 검사에서 측정했다. 1920×1080, 3840×2160, 2560×6605, 1278×20000을 사용했다. 세부 수치와 한계는 `performance-baseline.md/json`에 있다. 이는 합성 엔진 시간이며 WinUI 입력부터 화면 표시까지의 지연은 아니다. 30회 세션 생성·편집·폐기 후 살아 있는 약한 참조는 0개였다. 이력 주석/이미지의 네이티브 핸들 해제는 별도 회귀 검사로 확인했다. 실제 창 열기/닫기 30회나 장시간 사용의 누수 검사를 대신하지 않는다.

| 크기 | 주석 100개 합성 | PNG 인코딩 |
| --- | --- | --- |
| 1920×1080 | 9.3ms | 43.2ms |
| 3840×2160 | 14.2ms | 172.7ms |
| 2560×6605 | 26.7ms | 357.1ms |
| 1278×20000 | 45.7ms | 535.5ms |

마지막 단독 측정 시각은 2026-09-10 15:50이다. 각 크기 한 번의 엔진 실측이며 첫 표본은 초기화 비용을 포함할 수 있다. 긴 이미지·검증용 디코더·이력까지 포함한 검사 프로세스의 누적 최대 작업집합은 1,148.2MiB였다. 이 값은 실제 앱의 상시 사용량이나 단계별 메모리 증가량을 의미하지 않는다.

### 남은 수동 검수

사용자 화면 보호 요청에 따라 앱을 실행하거나 기존 프로세스를 종료하지 않았다. 다음은 자동 검사 통과와 구분해 미실시로 남긴다.

- 실제 WinUI 한글 IME, 인라인 입력 포커스, 포인터·회전 핸들, 클립보드·저장 대화상자 조작.
- 100/125/150/200% DPI와 복수 모니터 이동, 좁은 창의 드롭다운·가로 스크롤, 화면 표시 지연.
- 고정 ShareX Avalonia 화면과 실제 렌더 결과의 글꼴 가장자리·안티앨리어싱 시각 대조.
- 일반·스크롤 캡처 및 녹화 중 창 숨김/복원의 실제 앱 회귀 확인.
- 전체 효과의 모든 매개변수 조합, 대형 이미지에서 고비용 효과의 상한·취소 응답성.
- 게시본 직접 실행 및 설치 파일·대응 소스 ZIP·실제 설치 검증.

## 6. 앱 빌드·실행·배포

Release x64 자체 포함 앱 게시가 경고·오류 없이 완료됐다. 출력은 `artifacts/dev/EzShot-sharex/`, 중간 빌드는 `artifacts/dev/EzShot-sharex-build/`다. .NET/WindowsDesktop 10.0.12, Windows App SDK, 새 엔진·Skia/HarfBuzz 네이티브 DLL, PRI/XBF 및 출처 고지의 존재를 확인했다. Avalonia 파일은 0개다. 고정 원본 558개와 이식 변경본 4개 해시 불일치는 0개, 기존 두 실행 폴더의 DLL·PRI·편집기 XBF 6개 해시도 모두 보존됐다. 소스 압축 스크립트의 구문 검사는 오류 0개이며 압축·설치 생성은 실행하지 않았다.

사용자가 직접 확인할 때 트레이에서 기존 EzShot을 완전히 종료한 후 실행한다. 단일 인스턴스이므로 이전 앱이 남아 있으면 새 경로 실행도 이전 앱으로 연결될 수 있다.

```powershell
Start-Process -FilePath "E:\DEV\DEV_RND\EzShot\artifacts\dev\EzShot-sharex\EzShot.App.exe"
```

설치 파일·대응 소스 ZIP은 생성하지 않는다. 재요청 시 기존 배포 스크립트로 생성할 수 있도록 새 원본·DLL·고지·폰트/리소스 확장자와 빌드 지침을 준비했다. Skia/HarfBuzz 원문 고지는 `src/EzShot.ImageEditing.ShareX/Licenses/`에서 앱의 `licenses/graphics/`로 복사한다. 커밋·푸시는 별도 요청하지 않아 수행하지 않았다.
