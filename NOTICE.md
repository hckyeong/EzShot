# EzShot 라이선스 및 소스 안내

이 EzShot 빌드는 ShareX의 스크롤 합성 코드와 ShareX.ImageEditor의 편집 코드를 포함하며 GNU General Public License 버전 3 조건으로 제공한다. 라이선스 전문은 `LICENSE.txt`, 스크롤 원본 저작권·출처·변경 내역은 `licenses/sharex/` 또는 소스의 `third_party/sharex/`에서 확인할 수 있다. 편집 원본 기준은 `ShareX/ShareX.ImageEditor`의 `651b1d8de4bc1f874790870560314670cd038684`이며 `licenses/sharex-image-editor/` 또는 `third_party/sharex-image-editor/`에 원본 라이선스·해시·변경 안내를 보존한다. ShareX 파생 파일의 원본 고지는 유지한다. 보증 범위는 GPL 전문을 따른다.

설치 파일과 함께 제공되는 `EzShot-Source.zip`에는 해당 빌드의 수정 가능한 애플리케이션 소스, 프로젝트, 검사 코드, 빌드·설치 스크립트, 사용한 ShareX 원본과 고지가 들어 있다. 소스 묶음의 `SOURCE-BUILD.md`를 따라 의존성을 복원하고 빌드할 수 있다. 이 묶음 없이 설치 파일만 재배포하지 않는다.

.NET, Windows App SDK와 다른 의존성의 저작권 및 개별 라이선스는 그대로 유지한다. 제품은 FFmpeg 실행 파일·라이브러리를 포함하지 않으며 Rust 엔진과 Windows 코덱 API를 사용한다. 개발 비교용 FFmpeg의 고지와 대응 소스 정보는 소스의 `third_party/ffmpeg/licenses/`에 보존한다. 타사 파일에 대한 별도 권리를 EzShot이 부여한다는 뜻은 아니다.

Rust 오디오 제한기의 선형 감쇠 규약은 FFmpeg `af_alimiter.c`를 참고해 별도의 버퍼·이벤트 큐와 API로 구현했다. 원본 저작권과 LGPL-2.1-or-later 전문은 `licenses/rust/ffmpeg-alimiter/` 또는 소스의 `src/EzShot.Native/licenses/ffmpeg-alimiter/`에 보존한다. 이 처리기는 FFmpeg 실행 파일이나 라이브러리를 호출하지 않는다.

Rust GIF 기록기는 공개 GIF89a 형식에 따라 직접 구현했다. Graphics Interchange Format의 저작권 및 GIF 서비스표는 CompuServe Incorporated에 있다. 팔레트의 지각 색상 비교는 Björn Ottosson이 공개한 Oklab 색 공간 수식을 사용하며, GIF 처리용 외부 라이브러리를 포함하지 않는다.

편집 합성에는 SkiaSharp 및 SkiaSharp.HarfBuzz 3.119.4와 HarfBuzzSharp 8.3.1.5를 사용한다. 해당 패키지와 네이티브 그래픽·글꼴 라이브러리의 라이선스 및 제삼자 고지는 `licenses/graphics/`에 포함한다. 소스에는 `src/EzShot.ImageEditing.ShareX/Licenses/`에 보존한다. Avalonia 편집 창·앱 호스트·별도 AI 도구는 제품에 초기화하지 않는다.

Rust/Tauri 제품의 의존성 목록과 개별 라이선스 전문은 `licenses/tauri-rust/`, `licenses/host-rust/`, `licenses/tauri-web/`에 포함한다. 원본 패키지에 고지 파일이 없는 의존성은 동일 버전의 공식 원본 커밋 또는 공식 라이선스 문서에서 확보한 고지를 제공하며, `upstream.json`에 출처와 SHA-256을 기록한다. 보완 원본은 소스의 `src/EzShot.Desktop/licenses/rust-supplemental/`에 보존한다. MPL-2.0 의존성은 각 패키지 원본과 개별 라이선스 조건을 유지하며 `selectors`의 해당 버전 소스 경로는 해당 `NOTICE.txt`에 기록한다.
