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
    public void AppServices_Searches_Bundled_FFmpeg_Before_External_Install_Locations()
    {
        var code = File.ReadAllText(FindRepoFilePath("src", "EzShot.App", "Services", "AppServices.cs"));

        Assert.Contains("GetBundledFfmpegPath()", code);
        Assert.Contains("AppContext.BaseDirectory", code);
        Assert.Contains("\"tools\"", code);
        Assert.Contains("\"ffmpeg\"", code);
        Assert.Contains("FindExecutableOnPath(\"ffmpeg.exe\")", code);
        Assert.Contains(@"C:\ffmpeg\bin\ffmpeg.exe", code);
        Assert.Contains("\"WinGet\"", code);
        Assert.Contains("\"Links\"", code);
        Assert.Contains("\"WindowsApps\"", code);
        AssertAppearsBefore(code, "GetBundledFfmpegPath()", "FindExecutableOnPath(\"ffmpeg.exe\")");
    }

    [Fact]
    public void Installer_Script_Bundles_Runtime_Installers_And_Uses_Bootstrap_For_FFmpeg()
    {
        var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));

        Assert.Contains("prerequisites\\windowsdesktop-runtime-8.0-win-x64.exe", installer);
        Assert.Contains("prerequisites\\WindowsAppRuntimeInstall-x64.exe", installer);
        Assert.Contains("DestDir: \"{tmp}\"", installer);
        Assert.Contains("Flags: deleteafterinstall", installer);
        Assert.DoesNotContain("tools\\ffmpeg\\ffmpeg.exe", installer);
        Assert.DoesNotContain("Source: \"{#FfmpegDir}", installer);
        Assert.DoesNotContain("DestDir: \"{app}\\licenses\\ffmpeg", installer);
        Assert.Contains("tools\\ffmpeg", installer);
        Assert.Contains("licenses\\ffmpeg", installer);
        Assert.Contains("[InstallDelete]", installer);
        Assert.Contains("Install-EzShotDependencies.ps1", installer);
        Assert.DoesNotContain("Install-EzShotDependencies.cmd", installer);
        Assert.DoesNotContain("{sys}\\cmd.exe", installer);
        Assert.DoesNotContain("/c \"\"{tmp}\\Install-EzShotDependencies.cmd\"\"", installer);
        Assert.Contains("{sys}\\WindowsPowerShell\\v1.0\\powershell.exe", installer);
        Assert.Contains("-WindowStyle Hidden", installer);
        Assert.Contains("-File \"\"{tmp}\\Install-EzShotDependencies.ps1\"\"", installer);
        Assert.Contains("StatusMsg: \"필수 구성 요소를 설치하는 중입니다...\"", installer);
        Assert.Contains("Flags: waituntilterminated", installer);
        Assert.DoesNotContain("-ConsoleMode", installer);
        Assert.DoesNotContain("runhidden", installer);
        Assert.DoesNotContain("Flags: dontcopy", installer);
        Assert.DoesNotContain("PrepareToInstall", installer);
        Assert.DoesNotContain("ExtractTemporaryFile('Install-EzShotDependencies.ps1')", installer);
        Assert.DoesNotContain("필수 구성 요소 설치에 실패했습니다", installer);
        Assert.Contains("EzShot.App.exe", installer);
        Assert.Contains("OutputBaseFilename=EzShotSetup", installer);
        Assert.DoesNotContain("NeedsDotNetDesktopRuntime", installer);
        Assert.DoesNotContain("NeedsWindowsAppRuntime", installer);
        Assert.DoesNotContain("Check: Needs", installer);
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
    public void Installer_Script_Stops_Running_EzShot_Before_Install_And_Uninstall()
    {
        var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));

        Assert.Contains("CloseApplications=force", installer);
        Assert.Contains("CloseApplicationsFilter={#MyAppExeName}", installer);
        Assert.Contains("RestartApplications=no", installer);
        Assert.Contains("StopEzShotProcessForSetup", installer);
        Assert.Contains("CurStepChanged(CurStep: TSetupStep)", installer);
        Assert.Contains("CurStep = ssInstall", installer);
        Assert.Contains("CurUninstallStepChanged(CurUninstallStep: TUninstallStep)", installer);
        Assert.Contains("CurUninstallStep = usUninstall", installer);
        Assert.Contains("taskkill.exe", installer);
        Assert.Contains("/IM \"{#MyAppExeName}\" /T", installer);
        Assert.Contains("/IM \"{#MyAppExeName}\" /T /F", installer);
        Assert.Contains("Sleep(1500)", installer);
        AssertAppearsBefore(installer, "/IM \"{#MyAppExeName}\" /T", "/IM \"{#MyAppExeName}\" /T /F");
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
    public void Installer_Script_Offers_Optional_Shared_Dependency_Removal_On_Uninstall()
    {
        var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));

        Assert.Contains("Uninstall-EzShotDependencies.ps1", installer);
        Assert.Contains("DestDir: \"{app}\"", installer);
        Assert.Contains("[UninstallRun]", installer);
        Assert.Contains("ShouldRemoveSharedDependencies", installer);
        Assert.Contains("RunOnceId: \"RemoveEzShotSharedDependencies\"", installer);
        Assert.Contains("RemoveSharedDependenciesOnUninstall", installer);
        Assert.Contains("InitializeUninstall(): Boolean", installer);
        Assert.Contains("MsgBox(", installer);
        Assert.Contains("MB_YESNO", installer);
        Assert.Contains("MB_DEFBUTTON2", installer);
        Assert.Contains(".NET Desktop Runtime 8", installer);
        Assert.Contains("Windows App Runtime 1.8", installer);
        Assert.Contains("FFmpeg", installer);
        Assert.Contains("다른 프로그램", installer);
        Assert.DoesNotContain("Check: ShouldRemoveSharedDependencies", GetInstallerRunSection(installer));
    }

    [Fact]
    public void Uninstall_Bootstrap_Script_Removes_Runtime_And_FFmpeg_With_Winget_Best_Effort()
    {
        var script = File.ReadAllText(FindRepoFilePath("installer", "bootstrap", "Uninstall-EzShotDependencies.ps1"));

        Assert.Contains("Get-Command 'winget.exe'", script);
        Assert.Contains("Microsoft.DotNet.DesktopRuntime.8", script);
        Assert.Contains("Microsoft.WindowsAppRuntime.1.8", script);
        Assert.Contains("BtbN.FFmpeg.LGPL.8.1", script);
        Assert.Contains("Invoke-RegistryUninstallByDisplayNamePattern", script);
        Assert.Contains("Microsoft Windows Desktop Runtime - 8.*(x64)*", script);
        Assert.Contains("Get-AppxPackage -AllUsers -Name 'Microsoft.WindowsAppRuntime.1.8'", script);
        Assert.Contains("Remove-AppxPackage", script);
        Assert.Contains("uninstall", script);
        Assert.Contains("--id", script);
        Assert.Contains("-e", script);
        Assert.Contains("--silent", script);
        Assert.Contains("--disable-interactivity", script);
        Assert.Contains("--accept-source-agreements", script);
        Assert.Contains("--source", script);
        Assert.Contains("winget", script);
        Assert.Contains("EzShotDependencyUninstall.log", script);
        Assert.Contains("Exit code:", script);
        Assert.Contains("catch", script);
        Assert.DoesNotContain("throw", script);
    }

    [Fact]
    public void Lightweight_Installer_Build_Script_Requires_Bundled_Runtime_Installers_But_Not_FFmpeg_Binaries()
    {
        var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-LightweightInstaller.ps1"));

        Assert.Contains("Assert-MicrosoftSignedInstaller", script);
        Assert.Contains("Get-AuthenticodeSignature", script);
        Assert.Contains("O=Microsoft Corporation", script);
        Assert.Contains("installer\\prerequisites\\windowsdesktop-runtime-8.0-win-x64.exe", script);
        Assert.Contains("installer\\prerequisites\\WindowsAppRuntimeInstall-x64.exe", script);
        Assert.DoesNotContain("Verify-FfmpegLgpl.ps1", script);
        Assert.DoesNotContain("FfmpegPath", script);
        Assert.DoesNotContain("LicenseDirectory", script);
        Assert.Contains("Stop-PublishOutputEzShotProcesses", script);
        Assert.Contains("Get-Process -Name 'EzShot.App'", script);
        Assert.Contains("Clear-PublishOutputDirectory", script);
        Assert.Contains("Get-RepoChildPath", script);
        Assert.Contains("Remove-Item -LiteralPath $safePath -Recurse -Force", script);
        AssertAppearsBefore(script, "Stop-PublishOutputEzShotProcesses -Path $publishOutputDirectory", "Clear-PublishOutputDirectory -Path $publishOutputDirectory");
        AssertAppearsBefore(script, "Clear-PublishOutputDirectory -Path $publishOutputDirectory", "dotnet publish");
    }

    [Fact]
    public void Online_Bootstrap_Script_Uses_Bundled_Runtime_Installers_And_External_LGPL_FFmpeg()
    {
        var script = File.ReadAllText(FindRepoFilePath("installer", "bootstrap", "Install-EzShotDependencies.ps1"));

        Assert.Contains("Test-DotNetDesktopRuntime8Installed", script);
        Assert.Contains("Test-WindowsAppRuntime18Installed", script);
        Assert.Contains("Test-FfmpegInstalled", script);
        Assert.Contains("Get-BundledInstallerPath", script);
        Assert.Contains("windowsdesktop-runtime-8.0-win-x64.exe", script);
        Assert.Contains("WindowsAppRuntimeInstall-x64.exe", script);
        Assert.Contains("Windows App Runtime all-users lookup failed", script);
        Assert.Contains("Get-AppxPackage -Name 'Microsoft.WindowsAppRuntime.1.8'", script);
        Assert.DoesNotContain("https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/8.0/releases.json", script);
        Assert.DoesNotContain("https://aka.ms/windowsappsdk/1.8/1.8.260529003/windowsappruntimeinstall-x64.exe", script);
        Assert.DoesNotContain("Invoke-RestMethod", script);
        Assert.Contains("BtbN.FFmpeg.LGPL.8.1", script);
        Assert.Contains("--accept-package-agreements", script);
        Assert.Contains("--accept-source-agreements", script);
        Assert.Contains("--disable-interactivity", script);
        Assert.Contains("WaitForExit", script);
        Assert.Contains("Install timed out", script);
        Assert.Contains("h264_mf", script);
        Assert.Contains("EzShotBootstrap.log", script);
        Assert.DoesNotContain("Gyan.FFmpeg", script);
        Assert.DoesNotContain("BtbN.FFmpeg.GPL", script);
    }

    [Fact]
    public void Installer_Does_Not_Show_Cmd_Window_For_Bundled_Runtime_Bootstrap()
    {
        var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));
        var script = File.ReadAllText(FindRepoFilePath("installer", "bootstrap", "Install-EzShotDependencies.ps1"));

        Assert.DoesNotContain("Install-EzShotDependencies.cmd", installer);
        Assert.DoesNotContain("{sys}\\cmd.exe", installer);
        Assert.DoesNotContain("-ConsoleMode", installer);
        Assert.Contains("-WindowStyle Hidden", installer);
        Assert.Contains("Start-ProgressWindow", script);
        Assert.Contains("[switch] $ConsoleMode", script);
        Assert.Contains("Write-ConsoleProgress", script);
        Assert.Contains("if ($ConsoleMode)", script);
    }

    [Fact]
    public void Online_Bootstrap_Script_Shows_Visible_Progress_Window()
    {
        var script = File.ReadAllText(FindRepoFilePath("installer", "bootstrap", "Install-EzShotDependencies.ps1"));

        Assert.Contains("Start-ProgressWindow", script);
        Assert.Contains("Set-BootstrapProgress", script);
        Assert.Contains("Close-ProgressWindow", script);
        Assert.Contains("Show-BootstrapFailure", script);
        Assert.Contains("System.Windows.Forms", script);
        Assert.Contains("System.Windows.Forms.ProgressBar", script);
        Assert.Contains("System.Windows.Forms.Label", script);
        Assert.Contains("System.Windows.Forms.Timer", script);
        Assert.Contains("Application]::Run($form)", script);
        Assert.Contains("Start-Process", script);
        Assert.Contains("Show-EzShotBootstrapProgress.ps1", script);
        Assert.Contains("$progressStatePath", script);
        Assert.Contains("Set-BootstrapProgressState", script);
        Assert.DoesNotContain("Application]::DoEvents", script);
        Assert.Contains("-Percent 35", script);
        Assert.Contains("-Percent 60", script);
        Assert.Contains("-Percent 90", script);
        Assert.Contains("-Percent 100", script);
        Assert.Contains("DotNetInstall", script);
        Assert.Contains("WindowsAppRuntimeInstall", script);
        Assert.Contains("FfmpegInstall", script);
    }

    [Fact]
    public void Online_Bootstrap_Progress_Window_Does_Not_Embed_Direct_Korean_Text()
    {
        var script = File.ReadAllText(FindRepoFilePath("installer", "bootstrap", "Install-EzShotDependencies.ps1"));

        Assert.Contains("New-ProgressWindowText", script);
        Assert.Contains("0xD544", script);
        Assert.DoesNotContain("$form.Text = 'EzShot 필수 구성 요소 설치'", script);
        Assert.DoesNotContain("$statusLabel.Text = '필수 구성 요소 확인 중...'", script);
    }

    [Fact]
    public void Lightweight_Installer_Build_Script_Resolves_Inno_Setup_From_Standard_Locations()
    {
        var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-LightweightInstaller.ps1"));

        Assert.Contains("Resolve-InnoCompilerPath", script);
        Assert.Contains("ProgramFiles(x86)", script);
        Assert.Contains("ProgramFiles", script);
        Assert.Contains("LOCALAPPDATA", script);
        Assert.Contains("Programs", script);
        Assert.Contains(@"Inno Setup 6\ISCC.exe", script);
        AssertAppearsBefore(script, "$resolvedInnoCompilerPath = Resolve-InnoCompilerPath", "& $resolvedInnoCompilerPath 'installer\\EzShot.iss'");
    }

    [Fact]
    public void Lightweight_Installer_Build_Script_Uses_System_Windows_Sdk_Path_For_Publish()
    {
        var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-LightweightInstaller.ps1"));

        Assert.Contains("Resolve-WindowsSdkPath", script);
        Assert.Contains(@"Windows Kits\10", script);
        Assert.Contains("-p:TargetPlatformSdkPath=$resolvedWindowsSdkPath", script);
        Assert.Contains("-p:WindowsSdkPath=$resolvedWindowsSdkPath", script);
        Assert.Contains("-p:TargetPlatformDisplayName=Windows", script);
        AssertAppearsBefore(script, "$resolvedWindowsSdkPath = Resolve-WindowsSdkPath", "dotnet publish");
    }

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
        Assert.DoesNotContain("Join-Path $safeLicenseDirectory '*'", script);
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

    private static string GetInstallerRunSection(string installer)
    {
        var runStart = installer.IndexOf("[Run]", StringComparison.Ordinal);
        Assert.True(runStart >= 0, "[Run] section was not found.");

        var nextSectionStart = installer.IndexOf("\n[", runStart + "[Run]".Length, StringComparison.Ordinal);
        return nextSectionStart < 0 ? installer[runStart..] : installer[runStart..nextSectionStart];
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
