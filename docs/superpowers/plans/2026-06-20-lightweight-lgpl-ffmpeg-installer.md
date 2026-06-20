# Lightweight LGPL FFmpeg Installer Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** EzShot을 C# WinUI 구조로 유지하면서 앱 본체는 framework-dependent로 가볍게 배포하고, LGPL FFmpeg는 앱 설치 폴더에 내장하며, .NET Desktop Runtime과 Windows App Runtime은 설치 프로그램이 외부 런타임으로 설치하게 만든다.

**Architecture:** `win-x64` 전용 경량 publish 프로필을 추가하고, Inno Setup 설치 파일이 EzShot 산출물, 내장 LGPL FFmpeg, 런타임 설치 프로그램을 함께 배포한다. EzShot은 `tools\ffmpeg\ffmpeg.exe`를 최우선으로 찾고, MP4 저장은 GPL 위험이 있는 `libx264` 대신 Windows Media Foundation 기반 `h264_mf`를 사용한다.

**Tech Stack:** .NET 8, WinUI 3, Windows App SDK 1.8, FFmpeg LGPL build, Inno Setup 6, PowerShell, xUnit.

## 구현 중 보강 결정

- 런타임 설치 감지는 레지스트리 추정 대신 설치 프로그램을 항상 실행하는 방식으로 단순화한다. `.NET Desktop Runtime`과 `Windows App Runtime` 설치 프로그램은 이미 설치된 런타임을 자체 처리한다.
- 설치 파일 빌드 전 prerequisite `.exe`는 Microsoft Authenticode 서명이 유효한지 확인한다.
- publish 출력 폴더는 repository 내부 경로인지 확인한 뒤 publish 전에 비워 이전 빌드 산출물이 설치 파일에 섞이지 않게 한다.
- LGPL FFmpeg 검증은 일반 다운로드 페이지를 허용하지 않고, `https://ffmpeg.org/releases/ffmpeg-*.tar.*` 형식의 공식 소스 아카이브 URL과 SHA256을 요구한다.
- `ffmpeg -version`에서 파싱한 바이너리 버전과 소스 아카이브 URL의 버전을 대조한다.
- FFmpeg 검증 스크립트는 fake ffmpeg 실행 파일을 이용한 계약 테스트로 정상 케이스, generic URL 실패, GPL 빌드 실패, `h264_mf` 누락 실패, 바이너리/소스 버전 불일치 실패를 고정한다.
- 실제 `third_party/ffmpeg/bin/ffmpeg.exe`와 `installer/prerequisites/*.exe`는 Git에 커밋하지 않고, 각 폴더의 README와 `.gitkeep`만 추적한다.

---

## 현재 전제

- 현재 `src/EzShot.App/EzShot.App.csproj`는 `WindowsAppSDKSelfContained=true`, Release `PublishReadyToRun=true`, Release `PublishTrimmed=true`다.
- 실제 배포 검토에서 Release trim은 WinUI/WPF/WinForms/System.Text.Json 조합 때문에 실패했다.
- FFmpeg 제외 기준 실측 publish 용량은 framework-dependent 방식이 약 38.6 MB, self-contained 방식이 약 297.5 MB 이상이다.
- 현재 `src/EzShot.App/Services/AppServices.cs`는 `PATH`, `C:\ffmpeg\bin\ffmpeg.exe`, 일부 WinGet 경로만 찾는다.
- 현재 `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`는 MP4와 미리보기 MP4에 `-c:v libx264`를 사용한다.
- FFmpeg 공식 LGPL 체크리스트 기준으로 LGPL 빌드는 `--enable-gpl`, `--enable-nonfree` 없이 빌드되어야 하며, GPL 라이브러리인 `libx264`를 사용하면 안 된다.
- Windows App SDK 공식 문서 기준으로 unpackaged/framework-dependent 앱은 Windows App Runtime 배포가 필요하고 `WindowsAppRuntimeInstall.exe --quiet` 설치가 가능하다.
- .NET 공식 문서 기준으로 EzShot 같은 데스크톱 앱 실행에는 `.NET Desktop Runtime`이 필요하다.

## 변경 파일 구조

- Modify: `src/EzShot.App/EzShot.App.csproj`
- Create: `src/EzShot.App/Properties/PublishProfiles/win-x64-lightweight.pubxml`
- Modify: `src/EzShot.App/Services/AppServices.cs`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`
- Modify: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`
- Modify: `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`
- Create: `tests/EzShot.Core.Tests/App/DeploymentPackagingTests.cs`
- Create: `third_party/ffmpeg/README.md`
- Create: `third_party/ffmpeg/bin/.gitkeep`
- Create: `third_party/ffmpeg/licenses/FFmpeg_NOTICE.txt`
- Create: `third_party/ffmpeg/licenses/LGPL-2.1.txt`
- Create: `third_party/ffmpeg/licenses/ffmpeg-source-url.txt`
- Create: `third_party/ffmpeg/licenses/ffmpeg-build-info.txt`
- Create: `scripts/Verify-FfmpegLgpl.ps1`
- Create: `scripts/Build-LightweightInstaller.ps1`
- Create: `installer/EzShot.iss`
- Create: `installer/prerequisites/README.md`
- Create: `installer/prerequisites/.gitkeep`

---

### Task 1: 배포 계약 테스트 추가

**Files:**
- Create: `tests/EzShot.Core.Tests/App/DeploymentPackagingTests.cs`

- [ ] **Step 1: 실패하는 테스트 작성**

Create `tests/EzShot.Core.Tests/App/DeploymentPackagingTests.cs`:

```csharp
using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class DeploymentPackagingTests
{
    [Fact]
    public void Lightweight_Publish_Profile_Is_Framework_Dependent_Win_X64()
    {
        var profile = XDocument.Load(FindRepoFilePath(
            "src", "EzShot.App", "Properties", "PublishProfiles", "win-x64-lightweight.pubxml"));

        var properties = profile.Descendants("PropertyGroup").Elements()
            .ToDictionary(element => element.Name.LocalName, element => element.Value);

        Assert.Equal("Release", properties["Configuration"]);
        Assert.Equal("win-x64", properties["RuntimeIdentifier"]);
        Assert.Equal("false", properties["SelfContained"]);
        Assert.Equal("false", properties["WindowsAppSDKSelfContained"]);
        Assert.Equal("false", properties["PublishReadyToRun"]);
        Assert.Equal("false", properties["PublishTrimmed"]);
        Assert.Equal("False", properties["PublishSingleFile"]);
    }

    [Fact]
    public void App_Project_Disables_Release_Trim_For_Installer_Build()
    {
        var projectText = File.ReadAllText(FindRepoFilePath("src", "EzShot.App", "EzShot.App.csproj"));

        Assert.DoesNotContain("<PublishTrimmed Condition=\"'$(Configuration)' != 'Debug'\">True</PublishTrimmed>", projectText);
        Assert.Contains("<PublishTrimmed Condition=\"'$(Configuration)' != 'Debug'\">False</PublishTrimmed>", projectText);
    }

    [Fact]
    public void AppServices_Searches_Bundled_FFmpeg_Before_System_Fallbacks()
    {
        var code = File.ReadAllText(FindRepoFilePath("src", "EzShot.App", "Services", "AppServices.cs"));

        Assert.Contains("GetBundledFfmpegPath()", code);
        Assert.Contains("AppContext.BaseDirectory", code);
        Assert.Contains("\"tools\"", code);
        Assert.Contains("\"ffmpeg\"", code);
        AssertAppearsBefore(code, "GetBundledFfmpegPath()", "FindExecutableOnPath(\"ffmpeg.exe\")");
    }

    [Fact]
    public void Installer_Script_Includes_Prerequisites_App_FFmpeg_And_Licenses()
    {
        var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));

        Assert.Contains("windowsdesktop-runtime-8.0-win-x64.exe", installer);
        Assert.Contains("WindowsAppRuntimeInstall-x64.exe", installer);
        Assert.Contains("tools\\ffmpeg\\ffmpeg.exe", installer);
        Assert.Contains("licenses\\ffmpeg", installer);
        Assert.Contains("EzShot.App.exe", installer);
        Assert.Contains("OutputBaseFilename=EzShotSetup", installer);
    }

    [Fact]
    public void FFmpeg_Verification_Script_Blocks_GPL_Nonfree_And_Requires_H264_MF()
    {
        var script = File.ReadAllText(FindRepoFilePath("scripts", "Verify-FfmpegLgpl.ps1"));

        Assert.Contains("--enable-gpl", script);
        Assert.Contains("--enable-nonfree", script);
        Assert.Contains("h264_mf", script);
        Assert.Contains("palettegen", script);
        Assert.Contains("paletteuse", script);
    }

    private static void AssertAppearsBefore(string text, string first, string second)
    {
        var firstIndex = text.IndexOf(first, StringComparison.Ordinal);
        var secondIndex = text.IndexOf(second, StringComparison.Ordinal);

        Assert.True(firstIndex >= 0, $"'{first}' was not found.");
        Assert.True(secondIndex >= 0, $"'{second}' was not found.");
        Assert.True(firstIndex < secondIndex, $"'{first}' should appear before '{second}'.");
    }

    private static string FindRepoFilePath(params string[] relativePathParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(new[] { directory.FullName }.Concat(relativePathParts).ToArray());
            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"{Path.Combine(relativePathParts)} was not found.");
    }
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter DeploymentPackagingTests
```

Expected: `win-x64-lightweight.pubxml`, `installer/EzShot.iss`, `scripts/Verify-FfmpegLgpl.ps1`, 내장 FFmpeg 탐색 코드가 없어서 FAIL.

- [ ] **Step 3: 테스트만 커밋**

```powershell
git add tests\EzShot.Core.Tests\App\DeploymentPackagingTests.cs
git commit -m "test: add lightweight installer packaging contract"
```

---

### Task 2: framework-dependent publish 프로필 추가

**Files:**
- Modify: `src/EzShot.App/EzShot.App.csproj`
- Create: `src/EzShot.App/Properties/PublishProfiles/win-x64-lightweight.pubxml`

- [ ] **Step 1: Release trimming과 ReadyToRun 기본값 변경**

In `src/EzShot.App/EzShot.App.csproj`, replace the final `PropertyGroup`:

```xml
  <PropertyGroup>
    <PublishReadyToRun Condition="'$(Configuration)' == 'Debug'">False</PublishReadyToRun>
    <PublishReadyToRun Condition="'$(Configuration)' != 'Debug'">False</PublishReadyToRun>
    <PublishTrimmed Condition="'$(Configuration)' == 'Debug'">False</PublishTrimmed>
    <PublishTrimmed Condition="'$(Configuration)' != 'Debug'">False</PublishTrimmed>
  </PropertyGroup>
```

- [ ] **Step 2: 경량 publish 프로필 생성**

Create `src/EzShot.App/Properties/PublishProfiles/win-x64-lightweight.pubxml`:

```xml
<?xml version="1.0" encoding="utf-8"?>
<Project>
  <PropertyGroup>
    <Configuration>Release</Configuration>
    <Platform>x64</Platform>
    <RuntimeIdentifier>win-x64</RuntimeIdentifier>
    <SelfContained>false</SelfContained>
    <WindowsPackageType>None</WindowsPackageType>
    <WindowsAppSDKSelfContained>false</WindowsAppSDKSelfContained>
    <PublishReadyToRun>false</PublishReadyToRun>
    <PublishTrimmed>false</PublishTrimmed>
    <PublishSingleFile>False</PublishSingleFile>
    <PublishDir>$(MSBuildProjectDirectory)\..\..\artifacts\publish\EzShot-win-x64\</PublishDir>
  </PropertyGroup>
</Project>
```

- [ ] **Step 3: 테스트와 publish 검증**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "DeploymentPackagingTests.Lightweight_Publish_Profile_Is_Framework_Dependent_Win_X64|DeploymentPackagingTests.App_Project_Disables_Release_Trim_For_Installer_Build"
dotnet publish src\EzShot.App\EzShot.App.csproj -p:PublishProfile=win-x64-lightweight
```

Expected: 테스트 PASS, publish PASS, `artifacts\publish\EzShot-win-x64\EzShot.App.exe` 생성.

- [ ] **Step 4: 커밋**

```powershell
git add src\EzShot.App\EzShot.App.csproj src\EzShot.App\Properties\PublishProfiles\win-x64-lightweight.pubxml
git commit -m "build: add lightweight framework dependent publish profile"
```

---

### Task 3: 내장 FFmpeg 우선 탐색 적용

**Files:**
- Modify: `src/EzShot.App/Services/AppServices.cs`
- Modify: `src/EzShot.App/Views/RecordingPage.xaml.cs`

- [ ] **Step 1: FFmpeg 경로 탐색 교체**

In `src/EzShot.App/Services/AppServices.cs`, replace `ResolveFfmpegPath()` with:

```csharp
    private static string? ResolveFfmpegPath()
    {
        var bundledPath = GetBundledFfmpegPath();
        if (File.Exists(bundledPath))
        {
            return bundledPath;
        }

        var pathCommand = FindExecutableOnPath("ffmpeg.exe");
        if (pathCommand is not null)
        {
            return pathCommand;
        }

        var commonPaths = new[]
        {
            @"C:\ffmpeg\bin\ffmpeg.exe",
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft",
                "WinGet",
                "Packages",
                "ffmpeg.exe")
        };

        return commonPaths.FirstOrDefault(File.Exists);
    }

    private static string GetBundledFfmpegPath()
    {
        return Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg", "ffmpeg.exe");
    }
```

- [ ] **Step 2: FFmpeg 누락 메시지 수정**

In `src/EzShot.App/Views/RecordingPage.xaml.cs`, replace the current FFmpeg missing status with:

```csharp
SetStatus(@"FFmpeg 실행 파일을 찾을 수 없습니다. 설치 폴더의 tools\ffmpeg\ffmpeg.exe가 누락되었거나 PATH에서 FFmpeg를 찾을 수 없습니다.");
```

- [ ] **Step 3: 검증**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter DeploymentPackagingTests.AppServices_Searches_Bundled_FFmpeg_Before_System_Fallbacks
dotnet build EzShot.sln
```

Expected: 테스트 PASS, 빌드 PASS.

- [ ] **Step 4: 커밋**

```powershell
git add src\EzShot.App\Services\AppServices.cs src\EzShot.App\Views\RecordingPage.xaml.cs
git commit -m "feat: prefer bundled ffmpeg executable"
```

---

### Task 4: MP4 인코더를 libx264에서 h264_mf로 전환

**Files:**
- Modify: `tests/EzShot.Core.Tests/Recording/FfmpegCommandBuilderTests.cs`
- Modify: `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`

- [ ] **Step 1: 테스트 기대값 변경**

In `BuildMp4Args_Includes_Region_Size_Fps_And_Bitrate()`, replace:

```csharp
Assert.Contains("-c:v libx264", args);
Assert.Contains("-preset veryfast", args);
```

with:

```csharp
Assert.Contains("-c:v h264_mf", args);
Assert.DoesNotContain("libx264", args);
Assert.DoesNotContain("-preset", args);
Assert.DoesNotContain("-crf", args);
```

Add this test:

```csharp
[Fact]
public void BuildPreviewMp4Args_Uses_H264_MF_Without_GPL_Only_Options()
{
    var rect = new ScreenRect(0, 0, 1920, 1080);

    var args = FfmpegCommandBuilder.BuildPreviewMp4Args("temp.raw", "preview.mp4", rect, inputFrameRate: 60);

    Assert.Contains("-c:v h264_mf", args);
    Assert.Contains("-b:v 2000000", args);
    Assert.DoesNotContain("libx264", args);
    Assert.DoesNotContain("-preset", args);
    Assert.DoesNotContain("-crf", args);
}
```

- [ ] **Step 2: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter FfmpegCommandBuilderTests
```

Expected: 현재 코드가 `libx264`, `-preset`, preview `-crf`를 사용하므로 FAIL.

- [ ] **Step 3: FFmpeg 명령 교체**

In both MP4 `BuildMp4Args` paths in `src/EzShot.Core/Recording/FfmpegCommandBuilder.cs`, replace:

```csharp
"-c:v libx264",
"-preset veryfast",
$"-b:v {quality.VideoBitrateBitsPerSecond}",
```

with:

```csharp
"-c:v h264_mf",
$"-b:v {quality.VideoBitrateBitsPerSecond}",
```

In `BuildPreviewMp4Args`, replace:

```csharp
"-c:v libx264",
"-preset ultrafast",
"-crf 30",
```

with:

```csharp
"-c:v h264_mf",
"-b:v 2000000",
```

- [ ] **Step 4: 검증**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter FfmpegCommandBuilderTests
```

Expected: PASS.

- [ ] **Step 5: 커밋**

```powershell
git add tests\EzShot.Core.Tests\Recording\FfmpegCommandBuilderTests.cs src\EzShot.Core\Recording\FfmpegCommandBuilder.cs
git commit -m "feat: use media foundation h264 encoder"
```

---

### Task 5: LGPL FFmpeg 스테이징과 검증 스크립트 추가

**Files:**
- Create: `third_party/ffmpeg/README.md`
- Create: `third_party/ffmpeg/bin/.gitkeep`
- Create: `third_party/ffmpeg/licenses/FFmpeg_NOTICE.txt`
- Create: `third_party/ffmpeg/licenses/LGPL-2.1.txt`
- Create: `third_party/ffmpeg/licenses/ffmpeg-source-url.txt`
- Create: `third_party/ffmpeg/licenses/ffmpeg-build-info.txt`
- Create: `scripts/Verify-FfmpegLgpl.ps1`

- [ ] **Step 1: FFmpeg 스테이징 문서 추가**

Create `third_party/ffmpeg/README.md`:

```markdown
# FFmpeg Staging

EzShot installer builds expect an LGPL-compatible FFmpeg binary at:

`third_party/ffmpeg/bin/ffmpeg.exe`

The selected FFmpeg build must satisfy these checks:

- `ffmpeg -version` does not include `--enable-gpl`.
- `ffmpeg -version` does not include `--enable-nonfree`.
- `ffmpeg -encoders` includes `h264_mf`.
- `ffmpeg -filters` includes `palettegen`.
- `ffmpeg -filters` includes `paletteuse`.

Do not commit `ffmpeg.exe` unless the repository policy explicitly changes. Store the binary in this folder locally before running `scripts/Build-LightweightInstaller.ps1`.
```

Create empty file `third_party/ffmpeg/bin/.gitkeep`.

- [ ] **Step 2: 라이선스 파일 생성**

Create `third_party/ffmpeg/licenses/FFmpeg_NOTICE.txt`:

```text
EzShot uses FFmpeg.

FFmpeg is licensed under the GNU Lesser General Public License (LGPL) version 2.1 or later.
FFmpeg source code is available at https://ffmpeg.org/download.html

The bundled FFmpeg binary for EzShot must be built without --enable-gpl and without --enable-nonfree.
FFmpeg is a trademark of Fabrice Bellard, originator of the FFmpeg project.
```

Create `third_party/ffmpeg/licenses/ffmpeg-source-url.txt`:

```text
FFmpeg source code:
https://ffmpeg.org/download.html

The exact source archive corresponding to the bundled binary must be hosted with the EzShot installer or linked from the same release page.
```

Create `third_party/ffmpeg/licenses/LGPL-2.1.txt`:

```powershell
Invoke-WebRequest -Uri "https://www.gnu.org/licenses/old-licenses/lgpl-2.1.txt" -OutFile "third_party\ffmpeg\licenses\LGPL-2.1.txt"
```

Create `third_party/ffmpeg/licenses/ffmpeg-build-info.txt` after staging `ffmpeg.exe`:

```powershell
third_party\ffmpeg\bin\ffmpeg.exe -version | Out-File -Encoding utf8 third_party\ffmpeg\licenses\ffmpeg-build-info.txt
```

- [ ] **Step 3: 검증 스크립트 추가**

Create `scripts/Verify-FfmpegLgpl.ps1`:

```powershell
param(
    [Parameter(Mandatory = $true)]
    [string] $FfmpegPath,

    [Parameter(Mandatory = $true)]
    [string] $LicenseDirectory
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $FfmpegPath)) {
    throw "FFmpeg executable was not found: $FfmpegPath"
}

foreach ($fileName in @('FFmpeg_NOTICE.txt', 'LGPL-2.1.txt', 'ffmpeg-source-url.txt', 'ffmpeg-build-info.txt')) {
    $path = Join-Path $LicenseDirectory $fileName
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Required FFmpeg license file is missing: $path"
    }
}

$lgplText = Get-Content -LiteralPath (Join-Path $LicenseDirectory 'LGPL-2.1.txt') -Raw
if ($lgplText -notmatch 'GNU LESSER GENERAL PUBLIC LICENSE') {
    throw 'LGPL-2.1.txt does not contain the LGPL heading.'
}

if ($lgplText.Length -lt 20000) {
    throw 'LGPL-2.1.txt is too short to be the complete LGPL 2.1 text.'
}

$versionOutput = & $FfmpegPath -version 2>&1 | Out-String
if ($LASTEXITCODE -ne 0) {
    throw "ffmpeg -version failed with exit code $LASTEXITCODE"
}

if ($versionOutput -match '--enable-gpl') {
    throw 'Bundled FFmpeg is not LGPL-compatible because it was built with --enable-gpl.'
}

if ($versionOutput -match '--enable-nonfree') {
    throw 'Bundled FFmpeg is not LGPL-compatible because it was built with --enable-nonfree.'
}

$encodersOutput = & $FfmpegPath -hide_banner -encoders 2>&1 | Out-String
if ($encodersOutput -notmatch '\bh264_mf\b') {
    throw 'Bundled FFmpeg does not provide h264_mf encoder.'
}

$filtersOutput = & $FfmpegPath -hide_banner -filters 2>&1 | Out-String
if ($filtersOutput -notmatch '\bpalettegen\b') {
    throw 'Bundled FFmpeg does not provide palettegen filter.'
}

if ($filtersOutput -notmatch '\bpaletteuse\b') {
    throw 'Bundled FFmpeg does not provide paletteuse filter.'
}

Write-Host 'FFmpeg LGPL verification passed.'
```

- [ ] **Step 4: 검증**

Run:

```powershell
powershell -NoProfile -File scripts\Verify-FfmpegLgpl.ps1 -FfmpegPath third_party\ffmpeg\bin\ffmpeg.exe -LicenseDirectory third_party\ffmpeg\licenses
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter DeploymentPackagingTests.FFmpeg_Verification_Script_Blocks_GPL_Nonfree_And_Requires_H264_MF
```

Expected: FFmpeg 바이너리를 아직 두지 않았다면 첫 명령은 `FFmpeg executable was not found`로 FAIL. 테스트는 PASS.

- [ ] **Step 5: 커밋**

```powershell
git add third_party\ffmpeg scripts\Verify-FfmpegLgpl.ps1
git commit -m "build: add lgpl ffmpeg staging checks"
```

---

### Task 6: Inno Setup 설치 스크립트 추가

**Files:**
- Create: `installer/EzShot.iss`
- Create: `installer/prerequisites/README.md`
- Create: `installer/prerequisites/.gitkeep`

- [ ] **Step 1: prerequisite 문서 추가**

Create `installer/prerequisites/README.md`:

```markdown
# EzShot Runtime Prerequisites

Place these official runtime installers in this folder before building `EzShotSetup.exe`:

- `windowsdesktop-runtime-8.0-win-x64.exe`
- `WindowsAppRuntimeInstall-x64.exe`

The setup script runs them silently:

- .NET Desktop Runtime: `/install /quiet /norestart`
- Windows App Runtime: `--quiet`

These installers are external runtimes. They are installed by their own installers and are not copied into the EzShot app folder as private runtime DLLs.
```

Create empty file `installer/prerequisites/.gitkeep`.

- [ ] **Step 2: Inno Setup 스크립트 추가**

Create `installer/EzShot.iss`:

```iss
#define MyAppName "EzShot"
#define MyAppVersion "0.1.0"
#define MyAppPublisher "EzShot"
#define MyAppExeName "EzShot.App.exe"
#define PublishDir "..\artifacts\publish\EzShot-win-x64"
#define FfmpegDir "..\third_party\ffmpeg"
#define PrereqDir "prerequisites"

[Setup]
AppId={{A2B57A8E-6C1D-421A-B7E6-E8D1D20C2E91}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=EzShotSetup
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
PrivilegesRequired=lowest
SetupIconFile=..\src\EzShot.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
WizardStyle=modern

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Tasks]
Name: "desktopicon"; Description: "바탕화면 바로가기 만들기"; GroupDescription: "추가 아이콘:"; Flags: unchecked

[Files]
Source: "{#PrereqDir}\windowsdesktop-runtime-8.0-win-x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
Source: "{#PrereqDir}\WindowsAppRuntimeInstall-x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#FfmpegDir}\bin\ffmpeg.exe"; DestDir: "{app}\tools\ffmpeg"; Flags: ignoreversion
Source: "{#FfmpegDir}\licenses\*"; DestDir: "{app}\licenses\ffmpeg"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{tmp}\windowsdesktop-runtime-8.0-win-x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: ".NET Desktop Runtime 8을 설치하는 중입니다..."; Check: NeedsDotNetDesktopRuntime
Filename: "{tmp}\WindowsAppRuntimeInstall-x64.exe"; Parameters: "--quiet"; StatusMsg: "Windows App Runtime을 설치하는 중입니다..."; Check: NeedsWindowsAppRuntime
Filename: "{app}\{#MyAppExeName}"; Description: "{#MyAppName} 실행"; Flags: nowait postinstall skipifsilent

[Code]
function RegKeyExistsAnyRoot(SubKeyName: string; ValueName: string): Boolean;
begin
  Result :=
    RegValueExists(HKLM64, SubKeyName, ValueName) or
    RegValueExists(HKLM32, SubKeyName, ValueName) or
    RegValueExists(HKCU, SubKeyName, ValueName);
end;

function NeedsDotNetDesktopRuntime(): Boolean;
begin
  Result := not RegKeyExistsAnyRoot('SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', 'Version');
end;

function NeedsWindowsAppRuntime(): Boolean;
begin
  Result := not RegKeyExistsAnyRoot('Software\Microsoft\WindowsAppRuntime', 'InstallLocation');
end;
```

- [ ] **Step 3: 검증**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter DeploymentPackagingTests.Installer_Script_Includes_Prerequisites_App_FFmpeg_And_Licenses
```

Expected: PASS.

- [ ] **Step 4: 커밋**

```powershell
git add installer\EzShot.iss installer\prerequisites
git commit -m "build: add lightweight inno setup installer"
```

---

### Task 7: 설치 파일 빌드 스크립트 추가

**Files:**
- Create: `scripts/Build-LightweightInstaller.ps1`

- [ ] **Step 1: 빌드 스크립트 추가**

Create `scripts/Build-LightweightInstaller.ps1`:

```powershell
param(
    [string] $Configuration = 'Release',
    [string] $RuntimeIdentifier = 'win-x64',
    [string] $FfmpegPath = 'third_party\ffmpeg\bin\ffmpeg.exe',
    [string] $LicenseDirectory = 'third_party\ffmpeg\licenses',
    [string] $PublishProfile = 'win-x64-lightweight',
    [string] $InnoCompilerPath = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
)

$ErrorActionPreference = 'Stop'

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')
Set-Location $repoRoot

$dotNetRuntimeInstaller = Join-Path $repoRoot 'installer\prerequisites\windowsdesktop-runtime-8.0-win-x64.exe'
$windowsAppRuntimeInstaller = Join-Path $repoRoot 'installer\prerequisites\WindowsAppRuntimeInstall-x64.exe'

if (-not (Test-Path -LiteralPath $dotNetRuntimeInstaller)) {
    throw "Missing prerequisite installer: $dotNetRuntimeInstaller"
}

if (-not (Test-Path -LiteralPath $windowsAppRuntimeInstaller)) {
    throw "Missing prerequisite installer: $windowsAppRuntimeInstaller"
}

if (-not (Test-Path -LiteralPath $InnoCompilerPath)) {
    throw "Inno Setup compiler was not found: $InnoCompilerPath"
}

& powershell -NoProfile -File 'scripts\Verify-FfmpegLgpl.ps1' `
    -FfmpegPath $FfmpegPath `
    -LicenseDirectory $LicenseDirectory

dotnet publish 'src\EzShot.App\EzShot.App.csproj' `
    -c $Configuration `
    -r $RuntimeIdentifier `
    -p:PublishProfile=$PublishProfile

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

& $InnoCompilerPath 'installer\EzShot.iss'

if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup compiler failed with exit code $LASTEXITCODE"
}

$installerPath = Join-Path $repoRoot 'artifacts\installer\EzShotSetup.exe'
if (-not (Test-Path -LiteralPath $installerPath)) {
    throw "Installer was not produced: $installerPath"
}

$installerSizeMb = [Math]::Round((Get-Item -LiteralPath $installerPath).Length / 1MB, 1)
Write-Host "Installer created: $installerPath ($installerSizeMb MB)"
```

- [ ] **Step 2: prerequisite 누락 실패 확인**

Run:

```powershell
powershell -NoProfile -File scripts\Build-LightweightInstaller.ps1
```

Expected: prerequisite installer가 없으면 `Missing prerequisite installer`로 FAIL.

- [ ] **Step 3: 로컬 바이너리 배치 후 설치 파일 빌드**

Place files locally:

```text
installer\prerequisites\windowsdesktop-runtime-8.0-win-x64.exe
installer\prerequisites\WindowsAppRuntimeInstall-x64.exe
third_party\ffmpeg\bin\ffmpeg.exe
third_party\ffmpeg\licenses\LGPL-2.1.txt
third_party\ffmpeg\licenses\ffmpeg-build-info.txt
```

Run:

```powershell
powershell -NoProfile -File scripts\Verify-FfmpegLgpl.ps1 -FfmpegPath third_party\ffmpeg\bin\ffmpeg.exe -LicenseDirectory third_party\ffmpeg\licenses
powershell -NoProfile -File scripts\Build-LightweightInstaller.ps1
```

Expected: `FFmpeg LGPL verification passed.`, `artifacts\installer\EzShotSetup.exe` 생성.

- [ ] **Step 4: 커밋**

```powershell
git add scripts\Build-LightweightInstaller.ps1
git commit -m "build: automate lightweight installer creation"
```

---

### Task 8: 전체 검증

**Files:**
- No new files.

- [ ] **Step 1: 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj
dotnet test tests\EzShot.Infrastructure.Tests\EzShot.Infrastructure.Tests.csproj
```

Expected: both PASS.

- [ ] **Step 2: 솔루션 빌드**

Run:

```powershell
dotnet build EzShot.sln
```

Expected: PASS with 0 errors.

- [ ] **Step 3: publish 용량 확인**

Run:

```powershell
dotnet publish src\EzShot.App\EzShot.App.csproj -p:PublishProfile=win-x64-lightweight
Get-ChildItem artifacts\publish\EzShot-win-x64 -Recurse -File |
    Measure-Object -Property Length -Sum |
    Select-Object Count,@{Name='SizeMB';Expression={[math]::Round($_.Sum / 1MB, 1)}}
```

Expected: FFmpeg 제외 publish 폴더는 기존 framework-dependent 실측값인 약 38.6 MB에 가깝다.

- [ ] **Step 4: GPL 인코더 잔존 여부 확인**

Run:

```powershell
rg -n "libx264" src tests
rg -n "--enable-gpl|--enable-nonfree" src tests installer scripts third_party
```

Expected:

- `libx264` is not found in `src`.
- `--enable-gpl` and `--enable-nonfree` appear only in verification scripts, tests, or documentation as forbidden flags.

- [ ] **Step 5: 공백 오류 확인**

Run:

```powershell
git diff --check
```

Expected: no whitespace errors.

---

## 수동 QA

- [ ] 런타임이 이미 설치된 PC에서 `EzShotSetup.exe` 설치 성공 확인.
- [ ] 런타임이 없는 Windows VM에서 설치 프로그램이 .NET Desktop Runtime과 Windows App Runtime을 설치하는지 확인.
- [ ] 설치 후 시작 메뉴 바로가기 실행 확인.
- [ ] 설치 폴더에 `tools\ffmpeg\ffmpeg.exe` 존재 확인.
- [ ] 시스템 `PATH`에 FFmpeg가 없어도 MP4 저장 성공 확인.
- [ ] 시스템 `PATH`에 FFmpeg가 없어도 GIF 저장 성공 확인.
- [ ] 미리보기 생성 성공 확인.
- [ ] 제거 시 앱 파일과 내장 FFmpeg 파일 제거 확인.
- [ ] 제거 시 `%LOCALAPPDATA%\EzShot` 사용자 설정과 기록 정책 확인.
- [ ] 제거 시 전역 .NET Desktop Runtime과 Windows App Runtime을 제거하지 않는지 확인.

## 위험과 보완

- `h264_mf`는 Windows Media Foundation 인코더라 `libx264`와 품질, bitrate 제어, 호환성이 다를 수 있다. 팀원 배포 전 최소 2대 이상의 Windows PC에서 MP4 저장 결과를 확인한다.
- LGPL 준수는 고지 파일만으로 끝나지 않는다. 배포 페이지 또는 릴리스 폴더에 내장 FFmpeg 바이너리와 정확히 대응되는 소스 코드 링크 또는 소스 아카이브를 함께 제공한다.
- 이 계획은 x64 전용이다. x86과 ARM64 배포는 별도 publish 프로필, 런타임 설치 파일, FFmpeg 바이너리가 필요하다.
- prerequisite 설치 파일을 설치 EXE에 포함하면 설치 파일 크기는 늘지만, 네트워크와 winget 유무에 의존하지 않는다.

## 자체 검토

- 요구사항 반영: C# 유지, 외부 런타임 설치, LGPL FFmpeg 내장, 내장 FFmpeg 우선 탐색, `libx264` 제거, 설치 파일 생성까지 포함했다.
- 모호성 제거: 필요한 바이너리 파일명, publish 프로필명, 설치 스크립트명, 검증 명령을 고정했다.
- 범위 제한: C++ 네이티브 재작성, 온라인 부트스트래퍼, x86/ARM64 배포는 이번 계획에 포함하지 않았다.
