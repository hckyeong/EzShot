using EzShot.Core.Capture;
using EzShot.Core.History;
using EzShot.Core.Settings;
using EzShot.Infrastructure.Recording;
using EzShot.Infrastructure.Settings;
using Microsoft.UI.Xaml;

namespace EzShot.App.Services;

public static class AppServices
{
    private static readonly string RecordingTempDirectory = Path.Combine(
        Path.GetTempPath(),
        "EzShot",
        "Recordings");

    private static readonly JsonSettingsStore SettingsStore = new(
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EzShot",
            "settings.json"));

    public static SessionHistoryStore History { get; } = new();

    public static ClipboardService Clipboard { get; } = new();

    public static ScreenshotCaptureService ScreenshotCapture { get; } = new();

    public static DisplayMonitorService DisplayMonitors { get; } = new();

    public static StartupRegistrationService StartupRegistration { get; } = new();

    public static TempRecordingStore RecordingStore { get; } = new(RecordingTempDirectory);

    public static string? FfmpegPath { get; } = ResolveFfmpegPath();

    public static Window? MainWindow { get; set; }

    public static ScreenRect? LastCaptureRect { get; set; }

    public static string? LastRecordingSaveDirectory { get; set; }

    public static AppSettings CurrentSettings { get; private set; } = new();

    public static async Task LoadSettingsAsync()
    {
        CurrentSettings = await SettingsStore.LoadAsync();
    }

    public static async Task SaveSettingsAsync(AppSettings settings)
    {
        CurrentSettings = settings ?? throw new ArgumentNullException(nameof(settings));
        await SettingsStore.SaveAsync(CurrentSettings);
    }

    public static FfmpegScreenRecorder? CreateScreenRecorder()
    {
        return FfmpegPath is null ? null : new FfmpegScreenRecorder(FfmpegPath);
    }

    public static RecordingPreviewService? CreateRecordingPreviewService()
    {
        return FfmpegPath is null
            ? null
            : new RecordingPreviewService(
                RecordingStore,
                new FfmpegProcessRunner(FfmpegPath));
    }

    public static string CreateSystemAudioWavPath()
    {
        Directory.CreateDirectory(RecordingTempDirectory);
        var path = Path.Combine(RecordingTempDirectory, $"{Guid.NewGuid():N}.system.wav");
        RecordingStore.DeleteIfExists(path);

        return path;
    }

    internal static WasapiLoopbackRecorder CreateSystemAudioRecorder()
    {
        return new WasapiLoopbackRecorder();
    }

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

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var commonPaths = new[]
        {
            @"C:\ffmpeg\bin\ffmpeg.exe",
            Path.Combine(localAppData, "Microsoft", "WinGet", "Links", "ffmpeg.exe"),
            Path.Combine(localAppData, "Microsoft", "WindowsApps", "ffmpeg.exe")
        };

        return commonPaths.FirstOrDefault(File.Exists);
    }

    private static string GetBundledFfmpegPath()
    {
        return Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg", "ffmpeg.exe");
    }

    private static string? FindExecutableOnPath(string fileName)
    {
        var pathValue = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathValue))
        {
            return null;
        }

        foreach (var directory in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory.Trim(), fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
