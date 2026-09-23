# EzShot 라이선스 및 소스 안내

이 EzShot 빌드는 ShareX의 스크롤 합성 코드와 ShareX.ImageEditor의 편집 코드를 포함하며 GNU General Public License 버전 3 조건으로 제공한다. 라이선스 전문은 `LICENSE.txt`, 스크롤 원본 저작권·출처·변경 내역은 `licenses/sharex/` 또는 소스의 `third_party/sharex/`에서 확인할 수 있다. 편집 원본 기준은 `ShareX/ShareX.ImageEditor`의 `651b1d8de4bc1f874790870560314670cd038684`이며 `licenses/sharex-image-editor/` 또는 `third_party/sharex-image-editor/`에 원본 라이선스·해시·변경 안내를 보존한다. ShareX 파생 파일의 원본 고지는 유지한다. 보증 범위는 GPL 전문을 따른다.

설치 파일과 함께 제공되는 `EzShot-Source.zip`에는 해당 빌드의 수정 가능한 애플리케이션 소스, 프로젝트, 검사 코드, 빌드·설치 스크립트, 사용한 ShareX 원본과 고지가 들어 있다. 소스 묶음의 `SOURCE-BUILD.md`를 따라 의존성을 복원하고 빌드할 수 있다. 이 묶음 없이 설치 파일만 재배포하지 않는다.

FFmpeg, .NET, Windows App SDK와 다른 의존성의 저작권 및 개별 라이선스는 그대로 유지한다. FFmpeg 고지와 대응 소스 정보는 배포물의 `licenses/ffmpeg/`에 포함한다. 타사 파일에 대한 별도 권리를 EzShot이 부여한다는 뜻은 아니다.

편집 합성에는 SkiaSharp 및 SkiaSharp.HarfBuzz 3.119.4와 HarfBuzzSharp 8.3.1.5를 사용한다. 해당 패키지와 네이티브 그래픽·글꼴 라이브러리의 라이선스 및 제삼자 고지는 `licenses/graphics/`에 포함한다. 소스에는 `src/EzShot.ImageEditing.ShareX/Licenses/`에 보존한다. Avalonia 편집 창·앱 호스트·별도 AI 도구는 제품에 초기화하지 않는다.
