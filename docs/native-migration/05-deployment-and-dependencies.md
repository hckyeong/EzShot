# Deployment And Dependencies

## 현재 런타임/패키징 상태

현재 앱은 `net8.0-windows10.0.22621.0` 기반 WinUI 3 앱이다.

주요 빌드 설정:

- `TargetFramework`: `net8.0-windows10.0.22621.0`
- `TargetPlatformMinVersion`: `10.0.22621.0`
- `WindowsPackageType`: `None`
- `EnableMsixTooling`: `false`
- app icon: `src/EzShot.App/Assets/AppIcon.ico`

`EzShot.App.csproj`에는 다음 의존성이 있다.

- `Microsoft.WindowsAppSDK`
- `Microsoft.Windows.SDK.BuildTools`
- `Microsoft.Windows.SDK.BuildTools.WinApp`
- `Microsoft.WindowsDesktop.App.WindowsForms`
- `Microsoft.WindowsDesktop.App.WPF`

WindowsForms는 tray icon, WPF/desktop framework는 일부 Windows desktop integration 때문에 참조된다.

## Publish 프로필

### Lightweight installer publish

파일:

- `src/EzShot.App/Properties/PublishProfiles/win-x64-lightweight.pubxml`

특징:

- framework-dependent
- self-contained 아님
- Windows App SDK self-contained 아님
- publish dir: `artifacts\publish\EzShot-win-x64`
- WinUI `.pri`, `.xbf`, `Assets`, `Views`, `Overlays` 리소스를 publish 폴더로 복사하는 target 포함

### Portable folder publish

파일:

- `src/EzShot.App/Properties/PublishProfiles/win-x64-portable.pubxml`
- `scripts/Build-PortableFolder.ps1`

특징:

- self-contained
- Windows App SDK self-contained
- publish dir: `artifacts\publish\EzShot-win-x64-portable`
- staged FFmpeg와 license 파일을 app-local `tools\ffmpeg`와 `licenses\ffmpeg`에 복사 가능

현재 확인된 portable 산출물:

- 위치: `artifacts\publish\EzShot-win-x64-portable`
- 파일 수: 814개
- 전체 크기: 약 406 MiB
- .NET self-contained 런타임 포함 확인: `hostfxr.dll`
- Windows App SDK app-local 파일 포함 확인: `Microsoft.ui.xaml.dll`
- FFmpeg 포함 확인: `tools\ffmpeg\ffmpeg.exe`
- FFmpeg LGPL 고지 포함 확인: `licenses\ffmpeg\LGPL-2.1.txt`

폴더째 배포할 경우 이 `EzShot-win-x64-portable` 폴더 전체를 압축해서 전달한다. `EzShot.App.exe`만 따로 빼서 전달하면 런타임, WinUI 리소스, FFmpeg, license 파일이 빠지므로 실행 또는 저장 기능이 깨질 수 있다.

## Installer

파일:

- `installer/EzShot.iss`
- `scripts/Build-LightweightInstaller.ps1`
- `installer/bootstrap/Install-EzShotDependencies.ps1`
- `installer/bootstrap/Uninstall-EzShotDependencies.ps1`
- `installer/prerequisites/README.md`

현재 설치 프로그램:

- Inno Setup 기반
- output: `artifacts\installer\EzShotSetup.exe`
- admin 권한 필요
- 설치/제거 시 실행 중인 `EzShot.App.exe`를 taskkill로 종료
- desktop shortcut task 제공
- 설치 후 앱 실행 옵션 제공
- 제거 시 시작프로그램 등록값 삭제

현재 prerequisite 정책:

- .NET Desktop Runtime 8 x64 설치 파일은 installer에 포함
- Windows App Runtime 1.8 x64 설치 파일은 installer에 포함
- FFmpeg는 installer에 포함하지 않고, 없으면 winget으로 LGPL FFmpeg 설치

필수 파일:

- `installer/prerequisites/windowsdesktop-runtime-8.0-win-x64.exe`
- `installer/prerequisites/WindowsAppRuntimeInstall-x64.exe`

`Build-LightweightInstaller.ps1`는 위 runtime installer가 Microsoft 서명인지 검사한다.

## Bootstrap 설치 흐름

`Install-EzShotDependencies.ps1` 흐름:

```text
Start progress window
  -> Test-DotNetDesktopRuntime8Installed
      -> 없으면 bundled windowsdesktop-runtime-8.0-win-x64.exe 실행
  -> Test-WindowsAppRuntime18Installed
      -> 없으면 bundled WindowsAppRuntimeInstall-x64.exe 실행
  -> Test-FfmpegInstalled
      -> 없으면 winget install BtbN.FFmpeg.LGPL.8.1
  -> close progress window
```

진행 표시:

- 별도 WinForms progress window
- `%TEMP%\EzShotBootstrap.progress.json`으로 percent/message 전달
- `%TEMP%\EzShotBootstrap.log`에 로그 기록

주의:

- 스크립트에는 한글 깨짐 방지를 위해 일부 UI 텍스트를 Unicode code point 배열로 생성하는 로직이 있다.
- Inno Setup 쪽 문자열은 파일 인코딩과 Korean `.isl` 처리에 영향을 받을 수 있으므로 C++/설치 전환 시 UTF-8 BOM 또는 Inno Unicode compiler 사용 여부를 확인해야 한다.

## FFmpeg 정책

현재 app runtime에서 FFmpeg 탐색 순서:

1. app-local `tools\ffmpeg\ffmpeg.exe`
2. `PATH`
3. `C:\ffmpeg\bin\ffmpeg.exe`
4. `%LOCALAPPDATA%\Microsoft\WinGet\Links\ffmpeg.exe`
5. `%LOCALAPPDATA%\Microsoft\WindowsApps\ffmpeg.exe`

현재 installer:

- FFmpeg를 포함하지 않는다.
- winget으로 `BtbN.FFmpeg.LGPL.8.1` 설치를 시도한다.
- 이미 `h264_mf` encoder가 있는 FFmpeg가 발견되면 설치를 건너뛴다.

portable 산출물:

- FFmpeg를 app-local `tools\ffmpeg\ffmpeg.exe`로 포함한다.
- 앱의 FFmpeg 탐색 순서상 app-local FFmpeg가 `PATH`나 `C:\ffmpeg\bin`보다 먼저 사용된다.
- GPL/nonfree 빌드가 섞이지 않도록 `scripts/Verify-FfmpegLgpl.ps1` 검증 결과를 배포 전 다시 확인해야 한다.

검증 스크립트:

- `scripts/Verify-FfmpegLgpl.ps1`

검증 항목:

- `--enable-gpl` 없어야 함
- `--enable-nonfree` 없어야 함
- `h264_mf` encoder 있어야 함
- `palettegen`, `paletteuse` filter 있어야 함
- LGPL 전문 존재
- FFmpeg source URL/hash가 binary version과 일치해야 함

## 라이선스 자료

위치:

- `third_party/ffmpeg/licenses/LGPL-2.1.txt`
- `third_party/ffmpeg/licenses/FFmpeg_NOTICE.txt`
- `third_party/ffmpeg/licenses/ffmpeg-source-url.txt`
- `third_party/ffmpeg/licenses/ffmpeg-source-sha256.txt`
- `third_party/ffmpeg/licenses/ffmpeg-build-info.txt`

현재 정책:

- LGPL FFmpeg만 허용한다.
- GPL/nonfree build는 차단한다.
- source URL/hash를 기록한다.

## C++ 전환 시 배포 선택지

### 순수 Win32 C++ + FFmpeg 외부 설치

장점:

- .NET Desktop Runtime 제거
- Windows App Runtime 제거 가능
- 설치 용량 최소화

남는 의존성:

- Visual C++ Redistributable 또는 static CRT 링크 정책
- FFmpeg 설치 또는 내장

### 순수 Win32 C++ + LGPL FFmpeg 내장

장점:

- 네트워크 없는 환경에서도 영상 저장 가능
- winget 실패 리스크 제거

주의:

- installer 용량 증가
- FFmpeg LGPL 고지와 source 제공 의무 유지
- FFmpeg 업데이트 프로세스 필요

### C++/WinUI 3 유지

장점:

- 현재 UI 구조와 XAML 이식이 비교적 수월

단점:

- Windows App Runtime 의존성이 남음
- 설치 독립성 개선 폭이 제한적

## 배포 산출물 위치

현재 산출물 후보:

- `artifacts\publish\EzShot-win-x64\EzShot.App.exe`
- `artifacts\publish\EzShot-win-x64-portable\`
- `artifacts\installer\EzShotSetup.exe`

`artifacts`는 빌드 산출물 성격이므로, 인수인계자는 현재 파일이 최신인지 반드시 다시 빌드해서 확인해야 한다.

현재 폴더째 배포 기준의 우선 전달 대상은 `artifacts\publish\EzShot-win-x64-portable\` 전체다. 이 폴더는 런타임과 FFmpeg를 포함하지만, 깨끗한 Windows Sandbox에서의 최종 smoke test는 별도로 수행해야 한다.
