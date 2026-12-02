using System.Buffers.Binary;
using System.IO.Compression;
using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class DeploymentPackagingTests
{
    [Fact]
    public void Lightweight_Publish_Profile_Is_Framework_Dependent_Win_X64()
    {
        var profile = XDocument.Load(FindRepoFilePath(
            "src", "EzShot.App", "Properties", "PublishProfiles", "win-x64-lightweight.pubxml"));

        Assert.Equal("Release", GetProfilePropertyValue(profile, "Configuration"));
        Assert.Equal("win-x64", GetProfilePropertyValue(profile, "RuntimeIdentifier"));
        Assert.Equal("false", GetProfilePropertyValue(profile, "SelfContained"));
        Assert.Equal("false", GetProfilePropertyValue(profile, "WindowsAppSDKSelfContained"));
        Assert.Equal("false", GetProfilePropertyValue(profile, "PublishReadyToRun"));
        Assert.Equal("false", GetProfilePropertyValue(profile, "PublishTrimmed"));
        Assert.Equal("False", GetProfilePropertyValue(profile, "PublishSingleFile"));
    }

    [Fact]
    public void Lightweight_Publish_Profile_Copies_WinUI_Xaml_Resources_To_Publish_Directory()
    {
        var profileText = File.ReadAllText(FindRepoFilePath(
            "src", "EzShot.App", "Properties", "PublishProfiles", "win-x64-lightweight.pubxml"));

        Assert.Contains("CopyWinUIResourcesToLightweightPublish", profileText);
        Assert.Contains("EzShot.App.pri", profileText);
        Assert.Contains("App.xbf", profileText);
        Assert.Contains("MainPage.xbf", profileText);
        Assert.Contains("MainWindow.xbf", profileText);
        Assert.Contains("WinUIRootPublishResource", profileText);
        Assert.Contains("WinUIAssetPublishResource", profileText);
        Assert.Contains("WinUIViewPublishResource", profileText);
        Assert.Contains("WinUIOverlayPublishResource", profileText);
        Assert.Contains(@"Assets\**\*", profileText);
        Assert.Contains(@"Views\**\*", profileText);
        Assert.Contains(@"Overlays\**\*", profileText);
        Assert.Contains("DestinationFiles", profileText);
    }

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

    [Fact]
    public void Portable_Publish_Profile_Copies_WinUI_Xaml_Resources_To_Publish_Directory()
    {
        var profileText = File.ReadAllText(FindRepoFilePath(
            "src", "EzShot.App", "Properties", "PublishProfiles", "win-x64-portable.pubxml"));

        Assert.Contains("CopyWinUIResourcesToPortablePublish", profileText);
        Assert.Contains("EzShot.App.pri", profileText);
        Assert.Contains("App.xbf", profileText);
        Assert.Contains("MainPage.xbf", profileText);
        Assert.Contains("MainWindow.xbf", profileText);
        Assert.Contains(@"Assets\**\*", profileText);
        Assert.Contains(@"Views\**\*", profileText);
        Assert.Contains(@"Overlays\**\*", profileText);
        Assert.Contains("DestinationFiles", profileText);
    }

    [Fact]
    public void App_Project_Disables_Release_Trim_For_Installer_Build()
    {
        var project = XDocument.Load(FindRepoFilePath("src", "EzShot.App", "EzShot.App.csproj"));
        var publishTrimmed = FindProjectProperty(project, "PublishTrimmed", "'$(Configuration)' != 'Debug'");

        Assert.Equal("False", publishTrimmed.Value);
    }

    [Fact]
    public void App_Project_Embeds_AppIcon_For_Taskbar_And_Executable()
    {
        var project = XDocument.Load(FindRepoFilePath("src", "EzShot.App", "EzShot.App.csproj"));
        var applicationIcon = FindProjectProperty(project, "ApplicationIcon");

        Assert.Equal(@"Assets\AppIcon.ico", applicationIcon.Value);
    }

    [Fact]
    public void AppIcon_Uses_Transparent_Brand_Color_Small_Frames_For_Windows_File_Preview()
    {
        var iconPath = FindRepoFilePath("src", "EzShot.App", "Assets", "AppIcon.ico");

        AssertSmallIconFrameUsesTransparentBrandColor(
            iconPath,
            16,
            maximumSemiTransparentPixels: 8);
        AssertSmallIconFrameUsesTransparentBrandColor(
            iconPath,
            24,
            maximumSemiTransparentPixels: 16);
        AssertSmallIconFrameUsesTransparentBrandColor(
            iconPath,
            32,
            maximumSemiTransparentPixels: 48);
    }

    [Fact]
    // 제품 서비스가 외부 FFmpeg를 찾지 않고 Rust 녹화·조회 경로를 제공하는지 확인합니다.
    public void AppServices_Uses_Native_Backend_Without_External_Executable_Search()
    {
        var code = File.ReadAllText(FindRepoFilePath("src", "EzShot.App", "Services", "AppServices.cs"));

        Assert.DoesNotContain("ResolveFfmpegPath", code);
        Assert.DoesNotContain("ffmpeg.exe", code);
        Assert.DoesNotContain("FindExecutableOnPath", code);
        Assert.Contains("new NativeScreenRecorder", code);
        Assert.Contains("new NativeRecordingEncoderProbe", code);
    }

    [Fact]
    // 자체 포함 앱과 셸 확장을 설치하면서 사용자 설정·디버깅 심볼·공유 런타임 설치를 제외하는지 확인합니다.
    public void Installer_Script_Installs_Self_Contained_Portable_Output_Only()
    {
        var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));

        Assert.Contains(@"#define PublishDir ""..\artifacts\publish\EzShot-win-x64-portable""", installer);
        Assert.Contains(@"Source: ""{#PublishDir}\*""; DestDir: ""{app}""; Excludes: ""\Config\*,*.pdb""; Flags: ignoreversion recursesubdirs createallsubdirs", installer);
        Assert.Contains("EzShot.App.exe", installer);
        Assert.Contains("OutputBaseFilename=EzShotSetup", installer);

        Assert.DoesNotContain("prerequisites\\windowsdesktop-runtime-8.0-win-x64.exe", installer);
        Assert.DoesNotContain("prerequisites\\WindowsAppRuntimeInstall-x64.exe", installer);
        Assert.DoesNotContain(@"Source: ""bootstrap\Install-EzShotDependencies.ps1""", installer);
        Assert.DoesNotContain(@"Source: ""bootstrap\Uninstall-EzShotDependencies.ps1""", installer);
        Assert.DoesNotContain(@"Filename: ""{sys}\WindowsPowerShell\v1.0\powershell.exe""", installer);
        Assert.DoesNotContain("[UninstallRun]", installer);
        Assert.DoesNotContain("ShouldRemoveSharedDependencies", installer);
        Assert.DoesNotContain("RemoveSharedDependenciesOnUninstall", installer);
        Assert.DoesNotContain(".NET Desktop Runtime 8, Windows App Runtime 1.8, FFmpeg", installer);
    }

    [Fact]
    public void Installer_Script_Removes_Legacy_Bootstrap_Files_During_Upgrade()
    {
        var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));

        Assert.Contains(@"Type: files; Name: ""{app}\Install-EzShotDependencies.ps1""", installer);
        Assert.Contains(@"Type: files; Name: ""{app}\Uninstall-EzShotDependencies.ps1""", installer);
        Assert.Contains(@"Type: filesandordirs; Name: ""{app}\bootstrap""", installer);
        Assert.Contains(@"Type: filesandordirs; Name: ""{app}\prerequisites""", installer);
        AssertAppearsBefore(
            installer,
            "[InstallDelete]",
            @"Type: files; Name: ""{app}\Install-EzShotDependencies.ps1""");
        AssertAppearsBefore(
            installer,
            @"Type: filesandordirs; Name: ""{app}\prerequisites""",
            "[UninstallDelete]");
        AssertAppearsBefore(
            installer,
            @"Type: files; Name: ""{app}\Uninstall-EzShotDependencies.ps1""",
            "[Run]");
    }

    [Fact]
    // 설치 완료 실행은 원사용자 권한으로 자동 수행하고 한국어 안내를 유지합니다.
    public void Installer_Script_Uses_Readable_Korean_UI_Strings()
    {
        var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));

        Assert.Contains(
            @"Name: ""desktopicon""; Description: ""바탕화면 바로가기 만들기""; GroupDescription: ""추가 아이콘:""; Flags: unchecked",
            installer);
        Assert.Contains(
            @"Filename: ""{app}\{#MyAppExeName}""; Description: ""{#MyAppName} 실행""; Flags: nowait runasoriginaluser skipifsilent",
            installer);
    }

    [Fact]
    public void Installer_Script_Uses_Admin_Program_Files_Install_Mode()
    {
        var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));

        Assert.Contains(@"DefaultDirName={autopf}\{#MyAppName}", installer);
        Assert.Contains("PrivilegesRequired=admin", installer);
        Assert.Contains("ArchitecturesAllowed=x64os", installer);
        Assert.Contains("ArchitecturesInstallIn64BitMode=x64os", installer);
        Assert.DoesNotContain("ArchitecturesAllowed=x64" + Environment.NewLine, installer);
        Assert.DoesNotContain("ArchitecturesInstallIn64BitMode=x64" + Environment.NewLine, installer);
        Assert.DoesNotContain("PrivilegesRequired=lowest", installer);
    }

    [Fact]
    // 다른 설치 경로와 백엔드까지 종료 대상으로 등록하고 동의·취소와 자동 실행을 확인합니다.
    public void Installer_Script_Confirms_CloseApplications_Without_Blocking_Setup_At_Startup()
    {
        var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));

        Assert.Contains("CloseApplications=force", installer);
        Assert.Contains("CloseApplicationsFilter={#MyAppExeName},EzShot.DesktopHost.exe", installer);
        Assert.DoesNotContain("AppMutex=", installer);
        Assert.Contains("ApplicationsFound=EzShot이 실행 중입니다. 종료하시겠습니까?", installer);
        Assert.Contains("CloseApplications=예, EzShot을 종료하고 설치합니다", installer);
        Assert.Contains("DontCloseApplications=아니요, 종료하지 않습니다", installer);
        Assert.Contains("저장하지 않은 캡처 기록과 진행 중인 작업", installer);
        Assert.Contains("function NextButtonClick(CurPageID: Integer): Boolean;", installer);
        Assert.Contains("CurPageID = wpPreparing", installer);
        Assert.Contains("WizardForm.PreparingNoRadio.Checked", installer);
        Assert.Contains("SetupMessage(msgDontCloseApplications)", installer);
        var consentHandler = installer[installer.IndexOf("function NextButtonClick", StringComparison.Ordinal)..
            installer.IndexOf("function InitializeUninstall", StringComparison.Ordinal)];
        AssertAppearsBefore(consentHandler, "WizardForm.PreparingNoRadio.Checked", "Result := False;");
        Assert.Contains(@"CheckForMutexes('Local\EzShot.SingleInstance')", installer);
        Assert.Contains("SetupMessage(msgUninstallAppRunningError)", installer);
        Assert.Contains("RestartApplications=no", installer);
        Assert.Contains("procedure RegisterExtraCloseApplicationsResources;", installer);
        Assert.Contains("Process.Properties_.Item('SessionId').Value = SessionId", installer);
        Assert.Contains("RegisterExtraCloseApplicationsResource(True, AppPath)", installer);
        Assert.Contains("RegisterExtraCloseApplicationsResource(True, HostPath)", installer);
        Assert.Contains("Flags: nowait runasoriginaluser skipifsilent", installer);
        Assert.DoesNotContain("Flags: nowait postinstall", installer);
        Assert.DoesNotContain("StopEzShotProcessForSetup", installer);
        Assert.DoesNotContain("RunTaskKill", installer);
        Assert.DoesNotContain("taskkill.exe", installer);
        Assert.DoesNotContain("/IM \"{#MyAppExeName}\"", installer);
    }

    [Fact]
    public void Installer_Script_Removes_Startup_Registration_On_Uninstall()
    {
        var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));

        Assert.Contains("RemoveEzShotStartupRegistration", installer);
        Assert.Contains("RegDeleteValue", installer);
        Assert.Contains("HKCU", installer);
        Assert.Contains(@"Software\Microsoft\Windows\CurrentVersion\Run", installer);
        Assert.Contains("'EzShot'", installer);
        Assert.Contains("CurUninstallStep = usPostUninstall", installer);
    }

    [Fact]
    // 선택적 셸 패키지 인수를 전달해도 자체 포함 게시 후 설치기를 컴파일합니다.
    public void Self_Contained_Installer_Build_Script_Builds_Portable_Folder_Then_Compiles_Inno()
    {
        var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-SelfContainedInstaller.ps1"));

        Assert.Contains("scripts\\Build-PortableFolder.ps1", script);
        Assert.Contains("win-x64-portable", script);
        Assert.Contains("artifacts\\publish\\EzShot-win-x64-portable", script);
        Assert.Contains("Resolve-InnoCompilerPath", script);
        Assert.Contains(@"Inno Setup 6\ISCC.exe", script);
        Assert.Contains("& $resolvedInnoCompilerPath @innoArguments", script);
        Assert.Contains("artifacts\\installer\\EzShotSetup.exe", script);
        Assert.Contains("Portable publish output is missing EzShot.App.exe", script);
        Assert.Contains("'EzShot.App.exe'", script);
        Assert.Contains("Portable publish output is missing Rust backend", script);
        Assert.Contains("'ezshot_native.dll'", script);
        Assert.Contains("Portable publish output is missing Rust license directory", script);
        Assert.Contains("'licenses\\rust'", script);
        Assert.DoesNotContain("$FfmpegPath", script);
        Assert.DoesNotContain("windowsdesktop-runtime-8.0-win-x64.exe", script);
        Assert.DoesNotContain("WindowsAppRuntimeInstall-x64.exe", script);
        Assert.DoesNotContain("Assert-MicrosoftSignedInstaller", script);

        AssertAppearsBefore(
            script,
            "scripts\\Build-PortableFolder.ps1",
            "Portable publish output is missing EzShot.App.exe");
        AssertAppearsBefore(
            script,
            "Portable publish output is missing Rust license directory",
            "& $resolvedInnoCompilerPath @innoArguments");
    }

    [Fact]
    public void Bootstrap_And_Prerequisite_Files_Are_Removed_From_Self_Contained_Installer()
    {
        Assert.False(File.Exists(FindRepoPath("installer", "bootstrap", "Install-EzShotDependencies.ps1")));
        Assert.False(File.Exists(FindRepoPath("installer", "bootstrap", "Uninstall-EzShotDependencies.ps1")));
        Assert.False(File.Exists(FindRepoPath("installer", "prerequisites", "README.md")));
    }

    [Fact]
    // 이전 빌드 진입점도 FFmpeg 인수 없이 같은 Rust 게시 단계에 위임합니다.
    public void Legacy_Lightweight_Installer_Build_Script_Delegates_To_Self_Contained_Build()
    {
        var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-LightweightInstaller.ps1"));

        Assert.Contains("Build-SelfContainedInstaller.ps1", script);
        Assert.Contains("$PSBoundParameters", script);
        AssertAppearsBefore(script, "[string] $PublishProfile = 'win-x64-portable'", "[string] $InnoCompilerPath = ''");
        AssertAppearsBefore(script, "[string] $InnoCompilerPath = ''", "[string] $WindowsSdkPath = ''");
        Assert.DoesNotContain("$FfmpegPath", script);
        Assert.DoesNotContain("windowsdesktop-runtime-8.0-win-x64.exe", script);
        Assert.DoesNotContain("WindowsAppRuntimeInstall-x64.exe", script);
        Assert.DoesNotContain("Get-AuthenticodeSignature", script);
        Assert.DoesNotContain("Assert-MicrosoftSignedInstaller", script);
    }

    [Fact]
    public void Self_Contained_Installer_Build_Script_Rejects_Unsupported_Targets()
    {
        var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-SelfContainedInstaller.ps1"));

        Assert.Contains("Assert-SupportedSelfContainedInstallerTarget", script);
        Assert.Contains("$RuntimeIdentifier -ne 'win-x64'", script);
        Assert.Contains("Self-contained installer supports only RuntimeIdentifier win-x64", script);
        Assert.Contains("$PublishProfile -ne 'win-x64-portable'", script);
        Assert.Contains("Self-contained installer supports only PublishProfile win-x64-portable", script);
        AssertAppearsBefore(script, "Assert-SupportedSelfContainedInstallerTarget", "Resolve-InnoCompilerPath -RequestedPath $InnoCompilerPath");
    }

    [Fact]
    // 설치 컴파일러 경로 확인이 선택적 셸 인수와 함께 실행하는 단계보다 먼저인지 검사합니다.
    public void Self_Contained_Installer_Build_Script_Resolves_Inno_Setup_From_Standard_Locations()
    {
        var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-SelfContainedInstaller.ps1"));

        Assert.Contains("Resolve-InnoCompilerPath", script);
        Assert.Contains("ProgramFiles(x86)", script);
        Assert.Contains("ProgramFiles", script);
        Assert.Contains("LOCALAPPDATA", script);
        Assert.Contains("Programs", script);
        Assert.Contains(@"Inno Setup 6\ISCC.exe", script);
        AssertAppearsBefore(script, "$resolvedInnoCompilerPath = Resolve-InnoCompilerPath", "& $resolvedInnoCompilerPath @innoArguments");
    }

    [Fact]
    public void Self_Contained_Installer_Build_Script_Passes_System_Windows_Sdk_Path_To_Portable_Build()
    {
        var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-SelfContainedInstaller.ps1"));

        Assert.Contains("[string] $WindowsSdkPath = ''", script);
        Assert.Contains("scripts\\Build-PortableFolder.ps1", script);
        Assert.Contains("$portableBuildArguments", script);
        Assert.Contains("if (-not [string]::IsNullOrWhiteSpace($WindowsSdkPath))", script);
        Assert.Contains("'-WindowsSdkPath', $WindowsSdkPath", script);
        Assert.DoesNotContain("dotnet publish", script);
    }

    [Fact]
    // 자체 포함 게시 결과가 Rust 엔진·이미지 고지를 포함하고 제외 파일을 차단하는지 확인합니다.
    public void Portable_Folder_Build_Script_Publishes_And_Validates_Native_Runtime()
    {
        var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-PortableFolder.ps1"));

        Assert.Contains("$PublishProfile = 'win-x64-portable'", script);
        Assert.Contains("artifacts\\publish\\EzShot-win-x64-portable", script);
        Assert.Contains("Assert-SupportedPortableFolderTarget", script);
        Assert.Contains("$RuntimeIdentifier -ne 'win-x64'", script);
        Assert.Contains("Portable folder build supports only RuntimeIdentifier win-x64", script);
        Assert.Contains("$PublishProfile -ne 'win-x64-portable'", script);
        Assert.Contains("Portable folder build supports only PublishProfile win-x64-portable", script);
        Assert.DoesNotContain("Verify-FfmpegLgpl.ps1", script);
        Assert.DoesNotContain("Copy-PortableFfmpegFiles", script);
        Assert.Contains("'ezshot_native.dll'", script);
        Assert.Contains("'EzShot.ImageEditing.ShareX.dll'", script);
        Assert.Contains("'rust', 'graphics', 'sharex', 'sharex-image-editor'", script);
        Assert.Contains("$_.Extension -eq '.pdb'", script);
        Assert.Contains("(onnxruntime|DirectML)", script);
        Assert.Contains("(ffmpeg|ffprobe)", script);
        Assert.Contains("(avcodec|avformat|avutil|avfilter|avdevice|swscale|swresample|postproc)", script);
        Assert.Contains("'libSkiaSharp.dll'", script);
        Assert.Contains("'libHarfBuzzSharp.dll'", script);
        Assert.DoesNotContain("Stop-Process", script);
        Assert.Contains("Clear-PublishOutputDirectory", script);
        Assert.Contains("-p:PublishProfile=$PublishProfile", script);
        Assert.Contains("-p:TargetPlatformSdkPath=$resolvedWindowsSdkPath", script);
        Assert.Contains("-p:WarningsNotAsErrors=NU1900%3BNU1901%3BNU1902%3BNU1903%3BNU1904%3BNU1905", script);
        Assert.DoesNotContain("-p:NuGetAudit=false", script);
        Assert.DoesNotContain("Inno Setup", script);
        Assert.DoesNotContain("windowsdesktop-runtime-8.0-win-x64.exe", script);
        Assert.DoesNotContain("WindowsAppRuntimeInstall-x64.exe", script);
        AssertAppearsBefore(script, "Assert-SupportedPortableFolderTarget", "Resolve-WindowsSdkPath -RequestedPath $WindowsSdkPath");
        AssertAppearsBefore(script, "Assert-PublishOutputNotInUse -Path $publishOutputDirectory", "Clear-PublishOutputDirectory -Path $publishOutputDirectory");
        AssertAppearsBefore(script, "Clear-PublishOutputDirectory -Path $publishOutputDirectory", "dotnet publish");
        AssertAppearsBefore(script, "dotnet publish", "\nAssert-PortableRuntime\n");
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
        Assert.Contains("ffmpeg-source-sha256.txt", script);
        Assert.Contains("must not contain only the generic FFmpeg download page", script);
        Assert.Contains("https://ffmpeg.org/releases/ffmpeg-", script);
        Assert.Contains("exact official FFmpeg release source archive URL", script);
        Assert.Contains("ffmpeg version", script);
        Assert.Contains("RawVersion", script);
        Assert.Contains("TrimStart('n', 'N')", script);
        Assert.Contains("ReleaseVersion", script);
        Assert.Contains("version must match bundled FFmpeg binary version", script);
    }

    [Fact]
    public void FFmpeg_Verification_Script_Passes_For_LGPL_Fake_FFmpeg_With_Exact_Source_Metadata()
    {
        using var workspace = ScriptTestWorkspace.Create();
        workspace.WriteLicenseFiles(
            sourceUrl: "https://ffmpeg.org/releases/ffmpeg-7.1.1.tar.xz",
            sourceSha256: new string('a', 64));
        var fakeFfmpegPath = workspace.WriteFakeFfmpeg(
            versionOutput: "ffmpeg version 7.1.1 Copyright",
            encodersOutput: " V..... h264_mf MediaFoundation H.264 encoder",
            filtersOutput: " ... palettegen        V->V\n ... paletteuse        VV->V");

        var result = RunPowerShellScript(fakeFfmpegPath, workspace.LicenseDirectory);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("FFmpeg LGPL verification passed.", result.Output);
    }

    [Fact]
    public void FFmpeg_Verification_Script_Passes_For_N_Prefixed_Release_Build_With_Date_Suffix()
    {
        using var workspace = ScriptTestWorkspace.Create();
        workspace.WriteLicenseFiles(
            sourceUrl: "https://ffmpeg.org/releases/ffmpeg-8.1.2.tar.xz",
            sourceSha256: new string('a', 64));
        var fakeFfmpegPath = workspace.WriteFakeFfmpeg(
            versionOutput: "ffmpeg version n8.1.2-20260624 Copyright",
            encodersOutput: " V..... h264_mf MediaFoundation H.264 encoder",
            filtersOutput: " ... palettegen        V->V\n ... paletteuse        VV->V");

        var result = RunPowerShellScript(fakeFfmpegPath, workspace.LicenseDirectory);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("FFmpeg LGPL verification passed.", result.Output);
    }

    [Fact]
    public void FFmpeg_Verification_Script_Fails_For_Generic_Source_Url()
    {
        using var workspace = ScriptTestWorkspace.Create();
        workspace.WriteLicenseFiles(
            sourceUrl: "https://ffmpeg.org/download.html",
            sourceSha256: new string('a', 64));
        var fakeFfmpegPath = workspace.WriteFakeFfmpeg(
            versionOutput: "ffmpeg version 7.1.1 Copyright",
            encodersOutput: " V..... h264_mf MediaFoundation H.264 encoder",
            filtersOutput: " ... palettegen        V->V\n ... paletteuse        VV->V");

        var result = RunPowerShellScript(fakeFfmpegPath, workspace.LicenseDirectory);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("must not contain only the generic FFmpeg download page", result.Output);
    }

    [Fact]
    public void FFmpeg_Verification_Script_Fails_For_GPL_Build()
    {
        using var workspace = ScriptTestWorkspace.Create();
        workspace.WriteLicenseFiles(
            sourceUrl: "https://ffmpeg.org/releases/ffmpeg-7.1.1.tar.xz",
            sourceSha256: new string('a', 64));
        var fakeFfmpegPath = workspace.WriteFakeFfmpeg(
            versionOutput: "ffmpeg version 7.1.1 --enable-gpl",
            encodersOutput: " V..... h264_mf MediaFoundation H.264 encoder",
            filtersOutput: " ... palettegen        V->V\n ... paletteuse        VV->V");

        var result = RunPowerShellScript(fakeFfmpegPath, workspace.LicenseDirectory);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("--enable-gpl", result.Output);
    }

    [Fact]
    public void FFmpeg_Verification_Script_Fails_When_Source_Url_Version_Does_Not_Match_Binary()
    {
        using var workspace = ScriptTestWorkspace.Create();
        workspace.WriteLicenseFiles(
            sourceUrl: "https://ffmpeg.org/releases/ffmpeg-7.1.1.tar.xz",
            sourceSha256: new string('a', 64));
        var fakeFfmpegPath = workspace.WriteFakeFfmpeg(
            versionOutput: "ffmpeg version 6.1 Copyright",
            encodersOutput: " V..... h264_mf MediaFoundation H.264 encoder",
            filtersOutput: " ... palettegen        V->V\n ... paletteuse        VV->V");

        var result = RunPowerShellScript(fakeFfmpegPath, workspace.LicenseDirectory);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("version must match bundled FFmpeg binary version 6.1", result.Output);
    }

    [Fact]
    public void FFmpeg_Verification_Script_Fails_When_H264_MF_Is_Missing()
    {
        using var workspace = ScriptTestWorkspace.Create();
        workspace.WriteLicenseFiles(
            sourceUrl: "https://ffmpeg.org/releases/ffmpeg-7.1.1.tar.xz",
            sourceSha256: new string('a', 64));
        var fakeFfmpegPath = workspace.WriteFakeFfmpeg(
            versionOutput: "ffmpeg version 7.1.1 Copyright",
            encodersOutput: " V..... mpeg4 MPEG-4 encoder",
            filtersOutput: " ... palettegen        V->V\n ... paletteuse        VV->V");

        var result = RunPowerShellScript(fakeFfmpegPath, workspace.LicenseDirectory);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("h264_mf", result.Output);
    }

    private static void AssertAppearsBefore(string text, string first, string second)
    {
        var firstIndex = text.IndexOf(first, StringComparison.Ordinal);
        var secondIndex = text.IndexOf(second, StringComparison.Ordinal);

        Assert.True(firstIndex >= 0, $"'{first}' was not found.");
        Assert.True(secondIndex >= 0, $"'{second}' was not found.");
        Assert.True(firstIndex < secondIndex, $"'{first}' should appear before '{second}'.");
    }

    private static void AssertSmallIconFrameUsesTransparentBrandColor(
        string iconPath,
        int size,
        int maximumSemiTransparentPixels)
    {
        var frame = DecodePng(ExtractIconFramePngBytes(iconPath, size));

        Assert.Equal(size, frame.Width);
        Assert.Equal(size, frame.Height);

        Assert.True(
            CountNonTransparentPixels(frame) > size,
            $"{size}x{size} icon frame should contain visible pixels.");
        Assert.True(
            CountTransparentPixels(frame) > size,
            $"{size}x{size} icon frame should keep a transparent background.");
        Assert.Equal(0, CountVisibleEdgePixels(frame));
        Assert.True(
            CountOpaqueBrandPixels(frame) > size,
            $"{size}x{size} icon frame should contain the #B7443C brand glyph.");
        Assert.True(
            CountSemiTransparentPixels(frame) <= maximumSemiTransparentPixels,
            $"{size}x{size} icon frame should avoid blurry semi-transparent pixels.");
    }

    private static byte[] ExtractIconFramePngBytes(string iconPath, int size)
    {
        var bytes = File.ReadAllBytes(iconPath);
        Assert.True(bytes.Length > 6, "Icon file is too small.");
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(0, 2)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2, 2)));

        var frameCount = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4, 2));
        for (var index = 0; index < frameCount; index++)
        {
            var offset = 6 + index * 16;
            var width = bytes[offset] == 0 ? 256 : bytes[offset];
            var height = bytes[offset + 1] == 0 ? 256 : bytes[offset + 1];
            if (width != size || height != size)
            {
                continue;
            }

            var imageLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 8, 4)));
            var imageOffset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 12, 4)));
            return bytes.AsSpan(imageOffset, imageLength).ToArray();
        }

        throw new InvalidOperationException($"{size}x{size} icon frame was not found.");
    }

    private static DecodedPng DecodePng(byte[] pngBytes)
    {
        var png = pngBytes.AsSpan();
        Assert.True(png.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));

        var cursor = 8;
        var width = 0;
        var height = 0;
        var colorType = 0;
        using var compressedData = new MemoryStream();

        while (cursor < png.Length)
        {
            var chunkLength = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.Slice(cursor, 4)));
            var chunkType = System.Text.Encoding.ASCII.GetString(png.Slice(cursor + 4, 4));
            var chunkData = png.Slice(cursor + 8, chunkLength);

            if (chunkType == "IHDR")
            {
                width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(chunkData.Slice(0, 4)));
                height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(chunkData.Slice(4, 4)));
                Assert.Equal(8, chunkData[8]);
                colorType = chunkData[9];
                Assert.Equal(6, colorType);
            }
            else if (chunkType == "IDAT")
            {
                compressedData.Write(chunkData);
            }
            else if (chunkType == "IEND")
            {
                break;
            }

            cursor += 12 + chunkLength;
        }

        Assert.True(width > 0);
        Assert.True(height > 0);
        Assert.Equal(6, colorType);

        compressedData.Position = 0;
        using var zlibStream = new ZLibStream(compressedData, CompressionMode.Decompress);
        using var rawStream = new MemoryStream();
        zlibStream.CopyTo(rawStream);

        var raw = rawStream.ToArray();
        var stride = width * 4;
        var rgba = new byte[stride * height];
        var rawOffset = 0;

        for (var y = 0; y < height; y++)
        {
            var filter = raw[rawOffset++];
            var rowOffset = y * stride;
            for (var x = 0; x < stride; x++)
            {
                var left = x >= 4 ? rgba[rowOffset + x - 4] : (byte)0;
                var up = y > 0 ? rgba[rowOffset - stride + x] : (byte)0;
                var upLeft = x >= 4 && y > 0 ? rgba[rowOffset - stride + x - 4] : (byte)0;
                var value = raw[rawOffset++];
                rgba[rowOffset + x] = filter switch
                {
                    0 => value,
                    1 => unchecked((byte)(value + left)),
                    2 => unchecked((byte)(value + up)),
                    3 => unchecked((byte)(value + ((left + up) / 2))),
                    4 => unchecked((byte)(value + PaethPredictor(left, up, upLeft))),
                    _ => throw new InvalidDataException($"Unsupported PNG filter {filter}.")
                };
            }
        }

        return new DecodedPng(width, height, rgba);
    }

    private static int CountNonTransparentPixels(DecodedPng image)
    {
        return CountPixels(image, (_, _, _, alpha) => alpha > 0);
    }

    private static int CountOpaqueBrandPixels(DecodedPng image)
    {
        return CountPixels(image, (red, green, blue, alpha) =>
            alpha >= 240 &&
            red is >= 160 and <= 205 &&
            green is >= 45 and <= 95 &&
            blue is >= 35 and <= 85);
    }

    private static int CountTransparentPixels(DecodedPng image)
    {
        return CountPixels(image, (_, _, _, alpha) => alpha == 0);
    }

    private static int CountSemiTransparentPixels(DecodedPng image)
    {
        return CountPixels(image, (_, _, _, alpha) => alpha is > 0 and < 240);
    }

    private static int CountVisibleEdgePixels(DecodedPng image)
    {
        var count = 0;
        for (var x = 0; x < image.Width; x++)
        {
            if (image.AlphaAt(x, 0) > 0)
            {
                count++;
            }

            if (image.AlphaAt(x, image.Height - 1) > 0)
            {
                count++;
            }
        }

        for (var y = 1; y < image.Height - 1; y++)
        {
            if (image.AlphaAt(0, y) > 0)
            {
                count++;
            }

            if (image.AlphaAt(image.Width - 1, y) > 0)
            {
                count++;
            }
        }

        return count;
    }

    private static int CountPixels(
        DecodedPng image,
        Func<byte, byte, byte, byte, bool> predicate)
    {
        var count = 0;
        for (var index = 0; index < image.Rgba.Length; index += 4)
        {
            if (predicate(
                image.Rgba[index],
                image.Rgba[index + 1],
                image.Rgba[index + 2],
                image.Rgba[index + 3]))
            {
                count++;
            }
        }

        return count;
    }

    private static byte PaethPredictor(byte left, byte up, byte upLeft)
    {
        var prediction = left + up - upLeft;
        var distanceLeft = Math.Abs(prediction - left);
        var distanceUp = Math.Abs(prediction - up);
        var distanceUpLeft = Math.Abs(prediction - upLeft);

        if (distanceLeft <= distanceUp && distanceLeft <= distanceUpLeft)
        {
            return left;
        }

        return distanceUp <= distanceUpLeft ? up : upLeft;
    }

    private static string GetProfilePropertyValue(XDocument profile, string propertyName)
    {
        var property = profile
            .Descendants()
            .FirstOrDefault(element => element.Name.LocalName == propertyName);

        Assert.NotNull(property);

        return property!.Value;
    }

    private static XElement FindProjectProperty(XDocument project, string propertyName, string? condition = null)
    {
        var property = project
            .Descendants()
            .FirstOrDefault(element =>
                element.Name.LocalName == propertyName &&
                (condition is null || (string?)element.Attribute("Condition") == condition));

        Assert.NotNull(property);

        return property!;
    }

    private static string FindRepoFilePath(params string[] relativePathParts)
    {
        var path = FindRepoPath(relativePathParts);
        if (File.Exists(path))
        {
            return path;
        }

        throw new FileNotFoundException($"{Path.Combine(relativePathParts)} was not found.");
    }

    private static string FindRepoPath(params string[] relativePathParts)
    {
        var repoRoot = FindRepoRootDirectory();
        return Path.Combine(new[] { repoRoot.FullName }.Concat(relativePathParts).ToArray());
    }

    private static DirectoryInfo FindRepoRootDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "EzShot.sln")) ||
                Directory.Exists(Path.Combine(directory.FullName, ".git")))
            {
                return directory;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root was not found.");
    }

    private static ScriptRunResult RunPowerShellScript(string ffmpegPath, string licenseDirectory)
    {
        var scriptPath = FindRepoFilePath("scripts", "Verify-FfmpegLgpl.ps1");
        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "powershell",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add("-FfmpegPath");
        startInfo.ArgumentList.Add(ffmpegPath);
        startInfo.ArgumentList.Add("-LicenseDirectory");
        startInfo.ArgumentList.Add(licenseDirectory);

        using var process = System.Diagnostics.Process.Start(startInfo)
            ?? throw new InvalidOperationException("PowerShell process could not start.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();

        return new ScriptRunResult(process.ExitCode, output + error);
    }

    private sealed record ScriptRunResult(int ExitCode, string Output);

    private sealed record DecodedPng(int Width, int Height, byte[] Rgba)
    {
        public byte AlphaAt(int x, int y)
        {
            return Rgba[(y * Width + x) * 4 + 3];
        }
    }

    private sealed class ScriptTestWorkspace : IDisposable
    {
        private readonly string _root;

        private ScriptTestWorkspace(string root)
        {
            _root = root;
            LicenseDirectory = Path.Combine(root, "licenses");
            Directory.CreateDirectory(LicenseDirectory);
        }

        public string LicenseDirectory { get; }

        public static ScriptTestWorkspace Create()
        {
            var root = Path.Combine(Path.GetTempPath(), "EzShot.Tests", Guid.NewGuid().ToString("N"));
            return new ScriptTestWorkspace(root);
        }

        public void WriteLicenseFiles(string sourceUrl, string sourceSha256)
        {
            File.WriteAllText(Path.Combine(LicenseDirectory, "FFmpeg_NOTICE.txt"), "EzShot uses FFmpeg.");
            File.WriteAllText(Path.Combine(LicenseDirectory, "LGPL-2.1.txt"), BuildLgplText());
            File.WriteAllText(Path.Combine(LicenseDirectory, "ffmpeg-source-url.txt"), sourceUrl);
            File.WriteAllText(Path.Combine(LicenseDirectory, "ffmpeg-source-sha256.txt"), sourceSha256);
        }

        public string WriteFakeFfmpeg(string versionOutput, string encodersOutput, string filtersOutput)
        {
            var fakeFfmpegPath = Path.Combine(_root, "fake-ffmpeg.cmd");
            var versionFile = Path.Combine(_root, "version.txt");
            var encodersFile = Path.Combine(_root, "encoders.txt");
            var filtersFile = Path.Combine(_root, "filters.txt");

            File.WriteAllText(versionFile, versionOutput);
            File.WriteAllText(encodersFile, encodersOutput);
            File.WriteAllText(filtersFile, filtersOutput);
            File.WriteAllText(
                fakeFfmpegPath,
                string.Join(
                    Environment.NewLine,
                    "@echo off",
                    "if \"%~1\"==\"-version\" type \"%~dp0version.txt\"",
                    "if \"%~1\"==\"-version\" exit /b 0",
                    "if \"%~2\"==\"-encoders\" type \"%~dp0encoders.txt\"",
                    "if \"%~2\"==\"-encoders\" exit /b 0",
                    "if \"%~2\"==\"-filters\" type \"%~dp0filters.txt\"",
                    "if \"%~2\"==\"-filters\" exit /b 0",
                    "exit /b 1"));

            return fakeFfmpegPath;
        }

        public void Dispose()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }

        private static string BuildLgplText()
        {
            return "GNU LESSER GENERAL PUBLIC LICENSE" + Environment.NewLine + new string('L', 21000);
        }
    }
}
