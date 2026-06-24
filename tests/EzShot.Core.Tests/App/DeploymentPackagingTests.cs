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
        Assert.DoesNotContain("NeedsDotNetDesktopRuntime", installer);
        Assert.DoesNotContain("NeedsWindowsAppRuntime", installer);
        Assert.DoesNotContain("Check: Needs", installer);
    }

    [Fact]
    public void Lightweight_Installer_Build_Script_Verifies_Prerequisites_And_Cleans_Publish_Output()
    {
        var script = File.ReadAllText(FindRepoFilePath("scripts", "Build-LightweightInstaller.ps1"));

        Assert.Contains("Get-AuthenticodeSignature", script);
        Assert.Contains("O=Microsoft Corporation", script);
        Assert.Contains("Clear-PublishOutputDirectory", script);
        Assert.Contains("Get-RepoChildPath", script);
        Assert.Contains("Remove-Item -LiteralPath $safePath -Recurse -Force", script);
        AssertAppearsBefore(script, "Assert-MicrosoftSignedInstaller -Path $dotNetRuntimeInstaller", "dotnet publish");
        AssertAppearsBefore(script, "Clear-PublishOutputDirectory -Path $publishOutputDirectory", "dotnet publish");
        AssertAppearsBefore(script, "scripts\\Verify-FfmpegLgpl.ps1", "dotnet publish");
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
