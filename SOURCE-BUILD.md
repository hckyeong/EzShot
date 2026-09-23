# 이 빌드의 소스와 재빌드

이 소스 묶음은 설치 파일과 함께 생성한 현재 작업 트리의 스냅샷이다. 파일별 SHA-256은 묶음 안의 `source-files.sha256.json`, 대응 설치 파일 해시는 `source-build.json`에 있다. 사용자 캡처·설정·작업 로그·Git 내부 데이터·로컬 캐시는 포함하지 않는다.

## 빌드 환경

- Windows x64, `global.json`에 지정한 .NET SDK 10.0.401. 앱과 ShareX 편집 프로젝트는 .NET 10이며 기존 Core·Infrastructure 라이브러리는 .NET 8 대상 참조를 유지한다.
- 기존 .NET 8 검사 프로젝트 실행에는 .NET 8 런타임을 함께 사용하거나, 새 앱과 같은 런타임에서 검증할 때만 `DOTNET_ROLL_FORWARD=Major`를 지정한다.
- Windows 10/11 SDK 및 .NET용 Windows 데스크톱 빌드 도구.
- 설치 파일 생성에는 Inno Setup 6이 필요하다.
- NuGet 의존성 버전은 각 `.csproj`에 고정돼 있다. `dotnet restore EzShot.sln`으로 복원한다.

PowerShell에서 소스 루트로 이동한 뒤 실행한다.

```powershell
dotnet test tests/EzShot.Core.Tests/EzShot.Core.Tests.csproj -c Release
dotnet test tests/EzShot.Infrastructure.Tests/EzShot.Infrastructure.Tests.csproj -c Release
dotnet test tests/EzShot.ScrollTarget.Tests/EzShot.ScrollTarget.Tests.csproj -c Release
dotnet test tests/EzShot.ImageEditing.ShareX.Tests/EzShot.ImageEditing.ShareX.Tests.csproj -c Release
dotnet publish src/EzShot.App/EzShot.App.csproj -c Release -r win-x64 -p:PublishProfile=win-x64-portable
```

## 자체 포함 설치 파일

2026-09-10 사용자 요청으로 현재 버전의 설치 파일과 대응 소스 ZIP 생성을 재개했다. 이후 앱 검사·빌드만 요청된 작업에서는 설치 파일을 자동 생성하지 않는다.

함께 제공한 설치 파일에 포함된 `tools/ffmpeg/ffmpeg.exe`를 사용하려면 소스의 `third_party/ffmpeg/bin/` 폴더를 만들고 복사한다. 이 소스 묶음에는 바이너리를 중복 포함하지 않는다. FFmpeg 원본 소스의 고정 URL·해시와 바이너리의 빌드 설정은 `third_party/ffmpeg/licenses/`에 있다. 별도로 준비한 LGPL 바이너리도 쓸 수 있지만 해당 버전의 소스 정보·고지를 함께 갱신해야 한다. `Verify-FfmpegLgpl.ps1`는 해당 고지, 해시 정보, GPL/nonfree 미활성화, 필요한 인코더·필터를 검사한다.

```powershell
powershell -NoProfile -File scripts/Build-SelfContainedInstaller.ps1 -Configuration Release
```

완료 시 `artifacts/installer/EzShotSetup.exe`와 `artifacts/installer/EzShot-Source.zip`이 생성된다. 소스 묶음을 다시 만들 때도 설치 파일과 DLL 해시를 기록하므로 서로 다른 빌드를 섞지 않는다. 빌드 스크립트는 게시 폴더를 비우므로 해당 폴더에서 실행 중인 앱이 없는 환경에서 실행한다. 화면 검수는 별도다.

## 라이선스

EzShot과 ShareX 파생 코드에는 GPL v3를 적용하며 `LICENSE.txt`·`NOTICE.md`·`third_party/sharex/`·`third_party/sharex-image-editor/`를 보존한다. 새 편집 프로젝트는 고정 원본 파일을 직접 링크하고 변경이 필요한 코어·호환 파일은 `src/EzShot.ImageEditing.ShareX/Upstream/`에서 별도로 이식한다. 원본 폴더가 빠지면 재빌드할 수 없다. Microsoft/.NET/NuGet/FFmpeg/SkiaSharp 등 별도 의존성의 라이선스는 각 배포물에 따른다.
