# 자체 포함 설치 파일 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** EzShot 설치 파일이 .NET 런타임, Windows App SDK 런타임, FFmpeg를 설치 폴더 안에 모두 포함하도록 구성한다.

**Architecture:** 기존 `win-x64-portable` publish 프로필을 installer 입력으로 승격한다. `SelfContained=true`로 .NET 런타임을 앱 폴더에 포함하고, `WindowsAppSDKSelfContained=true`로 Windows App SDK 런타임을 앱 폴더에 포함하며, `Build-PortableFolder.ps1`이 복사한 `tools\ffmpeg`와 `licenses\ffmpeg`를 Inno Setup이 그대로 설치한다.

**Tech Stack:** .NET 8, WinUI 3, Windows App SDK 1.8, self-contained publish, Inno Setup 6, PowerShell, FFmpeg LGPL build, xUnit.

---

## 현재 전제

- `src/EzShot.App/Properties/PublishProfiles/win-x64-portable.pubxml`은 이미 `SelfContained=true`, `WindowsAppSDKSelfContained=true`, `PublishSingleFile=False`로 설정되어 있다.
- `scripts/Build-PortableFolder.ps1`은 portable publish 후 `third_party\ffmpeg\bin\ffmpeg.exe`를 `artifacts\publish\EzShot-win-x64-portable\tools\ffmpeg\ffmpeg.exe`로 복사하고, FFmpeg 라이선스 폴더를 `licenses\ffmpeg`로 복사한다.
- 현재 `installer\EzShot.iss`는 framework-dependent publish 폴더를 설치하고, `.NET Desktop Runtime 8`과 `Windows App Runtime 1.8` 설치 프로그램을 `{tmp}`에 풀어 bootstrap으로 실행한다.
- 이번 계획에서는 런타임 설치 EXE, winget FFmpeg bootstrap, 공유 런타임 제거 프롬프트를 제거한다.
- 설치 위치는 계속 `{autopf}\EzShot`이고 관리자 권한 설치를 유지한다. 앱 폴더에 자체 포함 런타임 파일이 많기 때문에 Program Files 설치와 업그레이드 시 실행 중인 앱 종료 정책을 유지한다.
- 배포 용량 증가는 허용한다. 목표는 설치 파일 하나만 전달하면 네트워크, winget, 전역 런타임 설치 여부에 의존하지 않는 것이다.

## 변경 파일 구조

- Modify: `tests/EzShot.Core.Tests/App/DeploymentPackagingTests.cs`
- Modify: `installer/EzShot.iss`
- Create: `scripts/Build-SelfContainedInstaller.ps1`
- Modify: `scripts/Build-LightweightInstaller.ps1`
- Delete: `installer/bootstrap/Install-EzShotDependencies.ps1`
- Delete: `installer/bootstrap/Uninstall-EzShotDependencies.ps1`
- Delete: `installer/prerequisites/README.md`

---

### Task 1: 자체 포함 installer 계약 테스트로 전환

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/DeploymentPackagingTests.cs`

- [ ] **Step 1: 기존 bootstrap installer 테스트를 자체 포함 installer 테스트로 교체**

In `tests/EzShot.Core.Tests/App/DeploymentPackagingTests.cs`, replace `Installer_Script_Bundles_Runtime_Installers_And_Uses_Bootstrap_For_FFmpeg()` with:

```csharp
[Fact]
public void Installer_Script_Installs_Self_Contained_Portable_Output_Only()
{
    var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));

    Assert.Contains(@"#define PublishDir ""..\artifacts\publish\EzShot-win-x64-portable""", installer);
    Assert.Contains(@"Source: ""{#PublishDir}\*""; DestDir: ""{app}""", installer);
    Assert.Contains("recursesubdirs", installer);
    Assert.Contains("createallsubdirs", installer);
    Assert.Contains(@"tools\ffmpeg", installer);
    Assert.Contains(@"licenses\ffmpeg", installer);
    Assert.Contains("EzShot.App.exe", installer);
    Assert.Contains("OutputBaseFilename=EzShotSetup", installer);

    Assert.DoesNotContain("prerequisites\\windowsdesktop-runtime-8.0-win-x64.exe", installer);
    Assert.DoesNotContain("prerequisites\\WindowsAppRuntimeInstall-x64.exe", installer);
    Assert.DoesNotContain("Install-EzShotDependencies.ps1", installer);
    Assert.DoesNotContain("Uninstall-EzShotDependencies.ps1", installer);
    Assert.DoesNotContain("WindowsPowerShell", installer);
    Assert.DoesNotContain("[UninstallRun]", installer);
    Assert.DoesNotContain("ShouldRemoveSharedDependencies", installer);
    Assert.DoesNotContain("RemoveSharedDependenciesOnUninstall", installer);
    Assert.DoesNotContain(".NET Desktop Runtime 8, Windows App Runtime 1.8, FFmpeg", installer);
}
```

- [ ] **Step 2: 기존 공유 구성 요소 제거 테스트를 삭제**

Delete the entire `Installer_Script_Offers_Optional_Shared_Dependency_Removal_On_Uninstall()` test method.

- [ ] **Step 3: 기존 bootstrap 스크립트 테스트를 삭제**

Delete these test methods from `tests/EzShot.Core.Tests/App/DeploymentPackagingTests.cs`:

```csharp
Uninstall_Bootstrap_Script_Removes_Runtime_And_FFmpeg_With_Winget_Best_Effort
Online_Bootstrap_Script_Uses_Bundled_Runtime_Installers_And_External_LGPL_FFmpeg
Installer_Does_Not_Show_Cmd_Window_For_Bundled_Runtime_Bootstrap
Online_Bootstrap_Script_Shows_Visible_Progress_Window
Online_Bootstrap_Progress_Window_Does_Not_Embed_Direct_Korean_Text
```

- [ ] **Step 4: installer 빌드 스크립트 계약 테스트 추가**

Add this test method to `DeploymentPackagingTests`:

```csharp
[Fact]
public void Self_Contained_Installer_Build_Script_Builds_Portable_Folder_Then_Compiles_Inno()
{
    var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-SelfContainedInstaller.ps1"));

    Assert.Contains("scripts\\Build-PortableFolder.ps1", script);
    Assert.Contains("win-x64-portable", script);
    Assert.Contains("artifacts\\publish\\EzShot-win-x64-portable", script);
    Assert.Contains("Resolve-InnoCompilerPath", script);
    Assert.Contains(@"Inno Setup 6\ISCC.exe", script);
    Assert.Contains("& $resolvedInnoCompilerPath 'installer\\EzShot.iss'", script);
    Assert.Contains("artifacts\\installer\\EzShotSetup.exe", script);
    Assert.DoesNotContain("windowsdesktop-runtime-8.0-win-x64.exe", script);
    Assert.DoesNotContain("WindowsAppRuntimeInstall-x64.exe", script);
    Assert.DoesNotContain("Assert-MicrosoftSignedInstaller", script);

    AssertAppearsBefore(
        script,
        "scripts\\Build-PortableFolder.ps1",
        "& $resolvedInnoCompilerPath 'installer\\EzShot.iss'");
}
```

- [ ] **Step 5: 기존 lightweight 빌드 스크립트 테스트를 호환 래퍼 테스트로 교체**

Replace `Lightweight_Installer_Build_Script_Requires_Bundled_Runtime_Installers_But_Not_FFmpeg_Binaries()` with:

```csharp
[Fact]
public void Legacy_Lightweight_Installer_Build_Script_Delegates_To_Self_Contained_Build()
{
    var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-LightweightInstaller.ps1"));

    Assert.Contains("Build-SelfContainedInstaller.ps1", script);
    Assert.Contains("$PSBoundParameters", script);
    Assert.DoesNotContain("windowsdesktop-runtime-8.0-win-x64.exe", script);
    Assert.DoesNotContain("WindowsAppRuntimeInstall-x64.exe", script);
    Assert.DoesNotContain("Get-AuthenticodeSignature", script);
    Assert.DoesNotContain("Assert-MicrosoftSignedInstaller", script);
}
```

- [ ] **Step 6: 실패 확인**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter DeploymentPackagingTests
```

Expected: 현재 installer와 build script가 runtime installer/bootstrap 방식을 사용하므로 새 테스트가 FAIL.

- [ ] **Step 7: 테스트 변경 커밋**

```powershell
git add tests\EzShot.Core.Tests\App\DeploymentPackagingTests.cs
git commit -m "test: require self contained installer packaging"
```

---

### Task 2: Inno Setup 스크립트를 portable 폴더 복사 방식으로 변경

**Files:**
- Modify: `installer/EzShot.iss`
- Delete: `installer/bootstrap/Install-EzShotDependencies.ps1`
- Delete: `installer/bootstrap/Uninstall-EzShotDependencies.ps1`
- Delete: `installer/prerequisites/README.md`

- [ ] **Step 1: `installer\EzShot.iss`를 자체 포함 publish 입력으로 교체**

Replace the full contents of `installer/EzShot.iss` with:

```iss
#define MyAppName "EzShot"
#define MyAppVersion "0.1.0"
#define MyAppPublisher "EzShot"
#define MyAppExeName "EzShot.App.exe"
#define PublishDir "..\artifacts\publish\EzShot-win-x64-portable"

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
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
PrivilegesRequired=admin
SetupIconFile=..\src\EzShot.App\Assets\AppIcon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
WizardStyle=modern
CloseApplications=force
CloseApplicationsFilter={#MyAppExeName}
RestartApplications=no

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Tasks]
Name: "desktopicon"; Description: "바탕화면 바로가기 만들기"; GroupDescription: "추가 아이콘:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[InstallDelete]
Type: filesandordirs; Name: "{app}\tools\ffmpeg"
Type: filesandordirs; Name: "{app}\licenses\ffmpeg"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\tools\ffmpeg"
Type: filesandordirs; Name: "{app}\licenses\ffmpeg"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{#MyAppName} 실행"; Flags: nowait postinstall skipifsilent

[Code]
procedure RunTaskKill(Parameters: string);
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), Parameters, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure StopEzShotProcessForSetup();
begin
  RunTaskKill('/IM "{#MyAppExeName}" /T');
  Sleep(1500);
  RunTaskKill('/IM "{#MyAppExeName}" /T /F');
  Sleep(500);
end;

procedure RemoveEzShotStartupRegistration();
begin
  RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'EzShot');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
  begin
    StopEzShotProcessForSetup();
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    StopEzShotProcessForSetup();
  end;

  if CurUninstallStep = usPostUninstall then
  begin
    RemoveEzShotStartupRegistration();
  end;
end;
```

- [ ] **Step 2: 더 이상 실행되지 않는 bootstrap 파일 삭제**

Delete these files:

```text
installer/bootstrap/Install-EzShotDependencies.ps1
installer/bootstrap/Uninstall-EzShotDependencies.ps1
installer/prerequisites/README.md
```

- [ ] **Step 3: installer 계약 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter "DeploymentPackagingTests.Installer_Script_Installs_Self_Contained_Portable_Output_Only|DeploymentPackagingTests.Installer_Script_Uses_Admin_Program_Files_Install_Mode|DeploymentPackagingTests.Installer_Script_Stops_Running_EzShot_Before_Install_And_Uninstall|DeploymentPackagingTests.Installer_Script_Removes_Startup_Registration_On_Uninstall"
```

Expected: PASS.

- [ ] **Step 4: 커밋**

```powershell
git add installer\EzShot.iss tests\EzShot.Core.Tests\App\DeploymentPackagingTests.cs
git rm installer\bootstrap\Install-EzShotDependencies.ps1 installer\bootstrap\Uninstall-EzShotDependencies.ps1 installer\prerequisites\README.md
git commit -m "build: install self contained portable output"
```

---

### Task 3: 자체 포함 installer 빌드 스크립트 추가

**Files:**
- Create: `scripts/Build-SelfContainedInstaller.ps1`

- [ ] **Step 1: 새 빌드 스크립트 작성**

Create `scripts/Build-SelfContainedInstaller.ps1`:

```powershell
param(
    [string] $Configuration = 'Release',
    [string] $RuntimeIdentifier = 'win-x64',
    [string] $PublishProfile = 'win-x64-portable',
    [string] $FfmpegPath = 'third_party\ffmpeg\bin\ffmpeg.exe',
    [string] $LicenseDirectory = 'third_party\ffmpeg\licenses',
    [string] $InnoCompilerPath = '',
    [string] $WindowsSdkPath = ''
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $repoRoot

$publishOutputDirectory = Join-Path $repoRoot 'artifacts\publish\EzShot-win-x64-portable'

function Resolve-InnoCompilerPath([string] $RequestedPath) {
    if (-not [string]::IsNullOrWhiteSpace($RequestedPath)) {
        if (Test-Path -LiteralPath $RequestedPath -PathType Leaf) {
            return $RequestedPath
        }

        throw "Inno Setup compiler was not found: $RequestedPath"
    }

    $candidateRoots = @(
        ${env:ProgramFiles(x86)},
        $env:ProgramFiles,
        (Join-Path $env:LOCALAPPDATA 'Programs')
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }

    foreach ($root in $candidateRoots) {
        $candidate = Join-Path $root 'Inno Setup 6\ISCC.exe'
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return $candidate
        }
    }

    throw "Inno Setup compiler was not found. Install Inno Setup 6 or pass -InnoCompilerPath."
}

$resolvedInnoCompilerPath = Resolve-InnoCompilerPath -RequestedPath $InnoCompilerPath

& powershell -NoProfile -File 'scripts\Build-PortableFolder.ps1' `
    -Configuration $Configuration `
    -RuntimeIdentifier $RuntimeIdentifier `
    -PublishProfile $PublishProfile `
    -FfmpegPath $FfmpegPath `
    -LicenseDirectory $LicenseDirectory `
    -WindowsSdkPath $WindowsSdkPath

if ($LASTEXITCODE -ne 0) {
    throw "portable publish failed with exit code $LASTEXITCODE"
}

if (-not (Test-Path -LiteralPath (Join-Path $publishOutputDirectory 'EzShot.App.exe') -PathType Leaf)) {
    throw "Portable publish output is missing EzShot.App.exe: $publishOutputDirectory"
}

if (-not (Test-Path -LiteralPath (Join-Path $publishOutputDirectory 'tools\ffmpeg\ffmpeg.exe') -PathType Leaf)) {
    throw "Portable publish output is missing bundled FFmpeg: $publishOutputDirectory"
}

if (-not (Test-Path -LiteralPath (Join-Path $publishOutputDirectory 'licenses\ffmpeg') -PathType Container)) {
    throw "Portable publish output is missing FFmpeg license directory: $publishOutputDirectory"
}

& $resolvedInnoCompilerPath 'installer\EzShot.iss'

if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup compiler failed with exit code $LASTEXITCODE"
}

$installerPath = Join-Path $repoRoot 'artifacts\installer\EzShotSetup.exe'
if (-not (Test-Path -LiteralPath $installerPath -PathType Leaf)) {
    throw "Installer was not produced: $installerPath"
}

$installerSizeMb = [Math]::Round((Get-Item -LiteralPath $installerPath).Length / 1MB, 1)
Write-Host "Self-contained installer created: $installerPath ($installerSizeMb MB)"
```

- [ ] **Step 2: 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter DeploymentPackagingTests.Self_Contained_Installer_Build_Script_Builds_Portable_Folder_Then_Compiles_Inno
```

Expected: PASS.

- [ ] **Step 3: FFmpeg 누락 실패 확인**

Run:

```powershell
powershell -NoProfile -File scripts\Build-SelfContainedInstaller.ps1
```

Expected: `third_party\ffmpeg\bin\ffmpeg.exe`가 없으면 `FFmpeg executable was not found` 또는 `FFmpeg LGPL` 검증 오류로 FAIL.

- [ ] **Step 4: 커밋**

```powershell
git add scripts\Build-SelfContainedInstaller.ps1 tests\EzShot.Core.Tests\App\DeploymentPackagingTests.cs
git commit -m "build: add self contained installer script"
```

---

### Task 4: 기존 installer 빌드 스크립트를 호환 래퍼로 축소

**Files:**
- Modify: `scripts/Build-LightweightInstaller.ps1`

- [ ] **Step 1: 기존 스크립트를 새 스크립트 위임으로 교체**

Replace the full contents of `scripts/Build-LightweightInstaller.ps1` with:

```powershell
param(
    [string] $Configuration = 'Release',
    [string] $RuntimeIdentifier = 'win-x64',
    [string] $PublishProfile = 'win-x64-portable',
    [string] $FfmpegPath = 'third_party\ffmpeg\bin\ffmpeg.exe',
    [string] $LicenseDirectory = 'third_party\ffmpeg\licenses',
    [string] $InnoCompilerPath = '',
    [string] $WindowsSdkPath = ''
)

$ErrorActionPreference = 'Stop'

& powershell -NoProfile -File (Join-Path $PSScriptRoot 'Build-SelfContainedInstaller.ps1') @PSBoundParameters

if ($LASTEXITCODE -ne 0) {
    throw "self-contained installer build failed with exit code $LASTEXITCODE"
}
```

- [ ] **Step 2: 호환 래퍼 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter DeploymentPackagingTests.Legacy_Lightweight_Installer_Build_Script_Delegates_To_Self_Contained_Build
```

Expected: PASS.

- [ ] **Step 3: 커밋**

```powershell
git add scripts\Build-LightweightInstaller.ps1 tests\EzShot.Core.Tests\App\DeploymentPackagingTests.cs
git commit -m "build: delegate legacy installer script"
```

---

### Task 5: 자체 포함 publish 산출물 검증 강화

**Files:**
- Modify: `tests/EzShot.Core.Tests/App/DeploymentPackagingTests.cs`

- [ ] **Step 1: portable profile이 runtime 내장 조건을 유지하는지 확인**

Confirm this existing test remains in `DeploymentPackagingTests`:

```csharp
[Fact]
public void Portable_Publish_Profile_Is_Self_Contained_Win_X64()
{
    var profile = XDocument.Load(FindRepoFilePath(
        "src", "EzShot.App", "Properties", "PublishProfiles", "win-x64-portable.pubxml"));

    Assert.Equal("Release", GetProfilePropertyValue(profile, "Configuration"));
    Assert.Equal("win-x64", GetProfilePropertyValue(profile, "RuntimeIdentifier"));
    Assert.Equal("true", GetProfilePropertyValue(profile, "SelfContained"));
    Assert.Equal("true", GetProfilePropertyValue(profile, "WindowsAppSDKSelfContained"));
    Assert.Equal("false", GetProfilePropertyValue(profile, "PublishReadyToRun"));
    Assert.Equal("false", GetProfilePropertyValue(profile, "PublishTrimmed"));
    Assert.Equal("False", GetProfilePropertyValue(profile, "PublishSingleFile"));
    Assert.Equal(
        @"$(MSBuildProjectDirectory)\..\..\artifacts\publish\EzShot-win-x64-portable\",
        GetProfilePropertyValue(profile, "PublishDir"));
}
```

- [ ] **Step 2: portable 빌드 스크립트가 FFmpeg를 publish 폴더에 복사하는지 확인**

Confirm this existing test remains in `DeploymentPackagingTests`:

```csharp
[Fact]
public void Portable_Folder_Build_Script_Publishes_Self_Contained_And_Copies_FFmpeg()
{
    var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-PortableFolder.ps1"));

    Assert.Contains("$PublishProfile = 'win-x64-portable'", script);
    Assert.Contains("artifacts\\publish\\EzShot-win-x64-portable", script);
    Assert.Contains("Verify-FfmpegLgpl.ps1", script);
    Assert.Contains("third_party\\ffmpeg\\bin\\ffmpeg.exe", script);
    Assert.Contains("third_party\\ffmpeg\\licenses", script);
    Assert.Contains("tools\\ffmpeg", script);
    Assert.Contains("licenses\\ffmpeg", script);
    Assert.Contains("Copy-Item", script);
    Assert.Contains("Get-ChildItem -LiteralPath $safeLicenseDirectory", script);
    Assert.Contains("Clear-PublishOutputDirectory", script);
    Assert.Contains("-p:PublishProfile=$PublishProfile", script);
    Assert.Contains("-p:TargetPlatformSdkPath=$resolvedWindowsSdkPath", script);
    Assert.Contains("-p:WarningsNotAsErrors=NU1900%3BNU1901%3BNU1902%3BNU1903%3BNU1904%3BNU1905", script);
    Assert.DoesNotContain("-p:NuGetAudit=false", script);
    Assert.DoesNotContain("Inno Setup", script);
    Assert.DoesNotContain("windowsdesktop-runtime-8.0-win-x64.exe", script);
    Assert.DoesNotContain("WindowsAppRuntimeInstall-x64.exe", script);
    AssertAppearsBefore(script, "Clear-PublishOutputDirectory -Path $publishOutputDirectory", "dotnet publish");
    AssertAppearsBefore(script, "dotnet publish", "Copy-PortableFfmpegFiles -ResolvedFfmpegPath");
}
```

- [ ] **Step 3: 전체 packaging 테스트 실행**

Run:

```powershell
dotnet test tests\EzShot.Core.Tests\EzShot.Core.Tests.csproj --filter DeploymentPackagingTests
```

Expected: PASS.

- [ ] **Step 4: 커밋**

```powershell
git add tests\EzShot.Core.Tests\App\DeploymentPackagingTests.cs
git commit -m "test: keep self contained publish contract"
```

---

### Task 6: 설치 파일 생성과 자동 검증

**Files:**
- No new files.

- [ ] **Step 1: 전체 테스트 실행**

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

- [ ] **Step 3: 자체 포함 installer 빌드**

Run:

```powershell
powershell -NoProfile -File scripts\Build-SelfContainedInstaller.ps1
```

Expected:

```text
Portable folder created: C:\Users\gksru\Dev\MyDev\EzShot\artifacts\publish\EzShot-win-x64-portable
Self-contained installer created: C:\Users\gksru\Dev\MyDev\EzShot\artifacts\installer\EzShotSetup.exe
```

- [ ] **Step 4: publish 폴더에 내장 구성 요소가 있는지 확인**

Run:

```powershell
Test-Path artifacts\publish\EzShot-win-x64-portable\EzShot.App.exe
Test-Path artifacts\publish\EzShot-win-x64-portable\tools\ffmpeg\ffmpeg.exe
Test-Path artifacts\publish\EzShot-win-x64-portable\licenses\ffmpeg
Get-ChildItem artifacts\publish\EzShot-win-x64-portable -Filter hostfxr.dll -Recurse
Get-ChildItem artifacts\publish\EzShot-win-x64-portable -Filter Microsoft.WindowsAppRuntime.Bootstrap.dll -Recurse
```

Expected:

```text
True
True
True
```

The `Get-ChildItem` commands should each print at least one file.

- [ ] **Step 5: installer에 bootstrap/prerequisite 흔적이 없는지 확인**

Run:

```powershell
rg -n "windowsdesktop-runtime|WindowsAppRuntimeInstall|Install-EzShotDependencies|Uninstall-EzShotDependencies|winget|ShouldRemoveSharedDependencies" installer scripts
```

Expected: no matches in active installer scripts. Matches in historical plan documents are allowed because this command searches only `installer` and `scripts`.

- [ ] **Step 6: 공백 오류 확인**

Run:

```powershell
git diff --check
```

Expected: no whitespace errors.

---

## 수동 QA

- [ ] 깨끗한 Windows 11 x64 VM에서 `.NET Desktop Runtime 8`과 `Windows App Runtime 1.8`을 설치하지 않은 상태로 `EzShotSetup.exe`를 실행한다.
- [ ] 설치 중 별도 런타임 설치 창, winget 창, PowerShell bootstrap 창이 뜨지 않는지 확인한다.
- [ ] 설치 완료 후 `C:\Program Files\EzShot\EzShot.App.exe`가 실행되는지 확인한다.
- [ ] 설치 폴더 안에 `hostfxr.dll` 또는 .NET runtime 관련 파일이 존재하는지 확인한다.
- [ ] 설치 폴더 안에 Windows App SDK runtime 관련 DLL이 존재하는지 확인한다.
- [ ] 설치 폴더 안에 `tools\ffmpeg\ffmpeg.exe`와 `licenses\ffmpeg`가 존재하는지 확인한다.
- [ ] 시스템 `PATH`에 FFmpeg가 없어도 MP4 저장과 GIF 저장이 성공하는지 확인한다.
- [ ] 기존 EzShot이 실행 중일 때 installer를 다시 실행하면 기존 프로세스를 종료하고 업그레이드되는지 확인한다.
- [ ] 제거 후 `C:\Program Files\EzShot` 아래 앱 파일, 내장 런타임 파일, 내장 FFmpeg 파일이 제거되는지 확인한다.
- [ ] 제거 후 전역 `.NET Desktop Runtime`, 전역 `Windows App Runtime`, 전역 FFmpeg가 제거되지 않는지 확인한다.

## 위험과 보완

- 자체 포함 배포는 installer 크기가 크게 증가한다. 이 계획에서는 용량 증가를 의도적으로 수용한다.
- `PublishSingleFile=False`를 유지한다. WinUI 리소스, Windows App SDK self-contained 파일, FFmpeg 라이선스 파일을 설치 폴더 안에서 명확히 검증하기 위해 단일 파일 publish를 사용하지 않는다.
- `PublishTrimmed=false`를 유지한다. WinUI, WPF, Windows Forms, System.Text.Json 조합에서 trim으로 인한 런타임 누락 위험을 피한다.
- 기존 lightweight installer 이름을 바로 삭제하지 않는다. `Build-LightweightInstaller.ps1`은 새 self-contained script로 위임해 기존 호출자를 깨지 않게 한다.
- FFmpeg LGPL 검증은 계속 유지한다. 자체 포함 installer는 FFmpeg를 더 강하게 내장하므로 정확한 소스 URL, SHA256, `--enable-gpl`/`--enable-nonfree` 차단을 빌드 게이트로 유지한다.

## 참고 문서

- Windows App SDK 자체 포함 배포: https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps
- .NET self-contained 배포: https://learn.microsoft.com/en-us/dotnet/core/deploying/
- Inno Setup 관리자 권한 설치: https://jrsoftware.org/ishelp/topic_setup_privilegesrequired.htm

## 자체 검토

- 요구사항 반영: .NET 런타임, Windows App SDK 런타임, FFmpeg를 모두 설치 폴더에 포함하는 구조로 계획했다.
- 기존 구조 활용: 이미 존재하는 `win-x64-portable.pubxml`과 `Build-PortableFolder.ps1`을 installer 입력으로 사용한다.
- 불필요한 bootstrap 제거: runtime installer EXE, winget FFmpeg bootstrap, 공유 런타임 제거 프롬프트를 제거 대상으로 지정했다.
- 검증 가능성: xUnit 계약 테스트, publish 산출물 검사, installer script grep, clean VM 수동 QA를 포함했다.
