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
    public void Installer_Script_Installs_Self_Contained_Portable_Output_Only()
    {
        var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));

        Assert.Contains(@"#define PublishDir ""..\artifacts\publish\EzShot-win-x64-portable""", installer);
        Assert.Contains(@"Source: ""{#PublishDir}\*""; DestDir: ""{app}""; Flags: ignoreversion recursesubdirs createallsubdirs", installer);
        Assert.Contains("EzShot.App.exe", installer);
        Assert.Contains("OutputBaseFilename=EzShotSetup", installer);

        Assert.DoesNotContain("prerequisites\\windowsdesktop-runtime-8.0-win-x64.exe", installer);
        Assert.DoesNotContain("prerequisites\\WindowsAppRuntimeInstall-x64.exe", installer);
        Assert.DoesNotContain(@"Source: ""bootstrap\Install-EzShotDependencies.ps1""", installer);
        Assert.DoesNotContain(@"Source: ""bootstrap\Uninstall-EzShotDependencies.ps1""", installer);
        Assert.DoesNotContain(@"Filename: ""{sys}\WindowsPowerShell\v1.0\powershell.exe""", installer);
        Assert.DoesNotContain("WindowsPowerShell", installer);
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
    public void Installer_Script_Uses_Readable_Korean_UI_Strings()
    {
        var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));

        Assert.Contains(
            @"Name: ""desktopicon""; Description: ""바탕화면 바로가기 만들기""; GroupDescription: ""추가 아이콘:""; Flags: unchecked",
            installer);
        Assert.Contains(
            @"Filename: ""{app}\{#MyAppExeName}""; Description: ""{#MyAppName} 실행""; Flags: nowait postinstall skipifsilent",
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
    public void Installer_Script_Uses_AppMutex_And_CloseApplications_For_Running_EzShot()
    {
        var installer = File.ReadAllText(FindRepoFilePath("installer", "EzShot.iss"));

        Assert.Contains("CloseApplications=force", installer);
        Assert.Contains("CloseApplicationsFilter={#MyAppExeName}", installer);
        Assert.Contains(@"AppMutex=Local\EzShot.SingleInstance", installer);
        Assert.Contains("RestartApplications=no", installer);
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
        Assert.Contains("Portable publish output is missing EzShot.App.exe", script);
        Assert.Contains("'EzShot.App.exe'", script);
        Assert.Contains("Portable publish output is missing bundled FFmpeg", script);
        Assert.Contains("'tools\\ffmpeg\\ffmpeg.exe'", script);
        Assert.Contains("Portable publish output is missing FFmpeg license directory", script);
        Assert.Contains("'licenses\\ffmpeg'", script);
        Assert.DoesNotContain("windowsdesktop-runtime-8.0-win-x64.exe", script);
        Assert.DoesNotContain("WindowsAppRuntimeInstall-x64.exe", script);
        Assert.DoesNotContain("Assert-MicrosoftSignedInstaller", script);

        AssertAppearsBefore(
            script,
            "scripts\\Build-PortableFolder.ps1",
            "Portable publish output is missing EzShot.App.exe");
        AssertAppearsBefore(
            script,
            "Portable publish output is missing FFmpeg license directory",
            "& $resolvedInnoCompilerPath 'installer\\EzShot.iss'");
    }

    [Fact]
    public void Bootstrap_And_Prerequisite_Files_Are_Removed_From_Self_Contained_Installer()
    {
        Assert.False(File.Exists(FindRepoPath("installer", "bootstrap", "Install-EzShotDependencies.ps1")));
        Assert.False(File.Exists(FindRepoPath("installer", "bootstrap", "Uninstall-EzShotDependencies.ps1")));
        Assert.False(File.Exists(FindRepoPath("installer", "prerequisites", "README.md")));
    }

    [Fact]
    public void Legacy_Lightweight_Installer_Build_Script_Delegates_To_Self_Contained_Build()
    {
        var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-LightweightInstaller.ps1"));

        Assert.Contains("Build-SelfContainedInstaller.ps1", script);
        Assert.Contains("$PSBoundParameters", script);
        AssertAppearsBefore(script, "[string] $PublishProfile = 'win-x64-portable'", "[string] $InnoCompilerPath = ''");
        AssertAppearsBefore(script, "[string] $InnoCompilerPath = ''", "[string] $WindowsSdkPath = ''");
        AssertAppearsBefore(script, "[string] $WindowsSdkPath = ''", "[string] $FfmpegPath = 'third_party\\ffmpeg\\bin\\ffmpeg.exe'");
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
    public void Self_Contained_Installer_Build_Script_Resolves_Inno_Setup_From_Standard_Locations()
    {
        var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-SelfContainedInstaller.ps1"));

        Assert.Contains("Resolve-InnoCompilerPath", script);
        Assert.Contains("ProgramFiles(x86)", script);
        Assert.Contains("ProgramFiles", script);
        Assert.Contains("LOCALAPPDATA", script);
        Assert.Contains("Programs", script);
        Assert.Contains(@"Inno Setup 6\ISCC.exe", script);
        AssertAppearsBefore(script, "$resolvedInnoCompilerPath = Resolve-InnoCompilerPath", "& $resolvedInnoCompilerPath 'installer\\EzShot.iss'");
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
    public void Portable_Folder_Build_Script_Publishes_Self_Contained_And_Copies_FFmpeg()
    {
        var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-PortableFolder.ps1"));

        Assert.Contains("$PublishProfile = 'win-x64-portable'", script);
        Assert.Contains("artifacts\\publish\\EzShot-win-x64-portable", script);
        Assert.Contains("Assert-SupportedPortableFolderTarget", script);
        Assert.Contains("$RuntimeIdentifier -ne 'win-x64'", script);
        Assert.Contains("Portable folder build supports only RuntimeIdentifier win-x64", script);
        Assert.Contains("$PublishProfile -ne 'win-x64-portable'", script);
        Assert.Contains("Portable folder build supports only PublishProfile win-x64-portable", script);
        Assert.Contains("Verify-FfmpegLgpl.ps1", script);
        Assert.Contains("third_party\\ffmpeg\\bin\\ffmpeg.exe", script);
        Assert.Contains("third_party\\ffmpeg\\licenses", script);
        Assert.Contains("tools\\ffmpeg", script);
        Assert.Contains("licenses\\ffmpeg", script);
        Assert.Contains("Copy-Item", script);
        Assert.Contains("Get-ChildItem -LiteralPath $safeLicenseDirectory", script);
        Assert.Contains("FFmpeg LGPL verification failed with exit code $LASTEXITCODE", script);
        Assert.DoesNotContain("Join-Path $safeLicenseDirectory '*'", script);
        Assert.Contains("Clear-PublishOutputDirectory", script);
        Assert.Contains("-p:PublishProfile=$PublishProfile", script);
        Assert.Contains("-p:TargetPlatformSdkPath=$resolvedWindowsSdkPath", script);
        Assert.Contains("-p:WarningsNotAsErrors=NU1900%3BNU1901%3BNU1902%3BNU1903%3BNU1904%3BNU1905", script);
        Assert.DoesNotContain("-p:NuGetAudit=false", script);
        Assert.DoesNotContain("Inno Setup", script);
        Assert.DoesNotContain("windowsdesktop-runtime-8.0-win-x64.exe", script);
        Assert.DoesNotContain("WindowsAppRuntimeInstall-x64.exe", script);
        AssertAppearsBefore(script, "Assert-SupportedPortableFolderTarget", "Resolve-WindowsSdkPath -RequestedPath $WindowsSdkPath");
        AssertAppearsBefore(script, "scripts\\Verify-FfmpegLgpl.ps1", "FFmpeg LGPL verification failed with exit code $LASTEXITCODE");
        AssertAppearsBefore(script, "FFmpeg LGPL verification failed with exit code $LASTEXITCODE", "Clear-PublishOutputDirectory -Path $publishOutputDirectory");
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
