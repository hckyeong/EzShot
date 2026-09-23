using EzShot.Core.Capture;
using EzShot.Core.History;
using EzShot.Core.Recording;
using EzShot.Core.Settings;
using EzShot.Infrastructure.Recording;
using EzShot.Infrastructure.Settings;
using EzShot.Infrastructure.VideoLibrary;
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

    private static readonly FfmpegRecordingDiagnosticsStore RecordingDiagnosticsStore = new(
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EzShot",
            "recording-diagnostics.json"));

    public static SessionHistoryStore History { get; } = new();

    public static ClipboardService Clipboard { get; } = new();

    public static ScreenshotCaptureService ScreenshotCapture { get; } = new();

    public static BrowserScrollCaptureService BrowserScrollCapture { get; } = new(ScreenshotCapture);

    public static DisplayMonitorService DisplayMonitors { get; } = new();

    public static StartupRegistrationService StartupRegistration { get; } = new();

    public static TempRecordingStore RecordingStore { get; } = new(RecordingTempDirectory);

    public static string VideoWorkspaceDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EzShot", "VideoEditor");

    public static VideoLibraryStore VideoLibrary { get; } = new(Path.Combine(VideoWorkspaceDirectory, "MediaLibrary"));

    public static string? FfmpegPath { get; } = ResolveFfmpegPath();

    public static Window? MainWindow { get; set; }

    public static ScreenRect? LastCaptureRect { get; set; }

    public static string? LastRecordingSaveDirectory { get; set; }

    public static AppSettings CurrentSettings { get; private set; } = new();

    private static Task<FfmpegEncoderCapabilities>? _encoderCapabilitiesTask;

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
        return FfmpegPath is null ? null : new FfmpegScreenRecorder(FfmpegPath, RecordingDiagnosticsStore);
    }

    public static RecordingPreviewService? CreateRecordingPreviewService()
    {
        return FfmpegPath is null
            ? null
            : new RecordingPreviewService(
                RecordingStore,
                new FfmpegProcessRunner(FfmpegPath));
    }

    public static FfmpegMediaMetadataProbe? CreateMediaMetadataProbe()
    {
        return FfmpegPath is null ? null : new FfmpegMediaMetadataProbe(FfmpegPath);
    }

    public static async Task<RealtimeRecordingEncodingOptions> CreateRealtimeEncodingOptionsAsync(
        ScreenRect sourceRect,
        int frameRate,
        CancellationToken cancellationToken)
    {
        if (FfmpegPath is null)
        {
            throw new InvalidOperationException("FFmpeg 실행 파일을 찾을 수 없어 화면 녹화를 시작할 수 없습니다.");
        }

        var capabilities = await GetEncoderCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        if (capabilities.SupportedEncoders.Count == 0)
        {
            throw new InvalidOperationException("현재 FFmpeg에서 사용 가능한 H.264 인코더를 찾을 수 없어 화면 녹화를 시작할 수 없습니다. 설치 폴더의 tools\\ffmpeg\\ffmpeg.exe를 확인해 주세요.");
        }

        return RealtimeRecordingProfilePolicy.CreateOptions(
            sourceRect,
            frameRate,
            CurrentSettings.RecordingQualityProfile,
            capabilities.SupportedEncoders,
            useMediaFoundationHardwareEncoding: capabilities.SupportsHardwareEncoding);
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

    private static Task<FfmpegEncoderCapabilities> GetEncoderCapabilitiesAsync(CancellationToken cancellationToken)
    {
        if (FfmpegPath is null)
        {
            return Task.FromResult(new FfmpegEncoderCapabilities(
                SupportsH264MediaFoundation: false,
                SupportsHardwareEncoding: false,
                SupportedEncoders: new HashSet<RealtimeRecordingEncoderKind>()));
        }

        if (_encoderCapabilitiesTask is null
            || _encoderCapabilitiesTask.IsCanceled
            || _encoderCapabilitiesTask.IsFaulted)
        {
            _encoderCapabilitiesTask = new FfmpegEncoderCapabilityProbe()
                .DetectAsync(FfmpegPath, cancellationToken);
        }

        return _encoderCapabilitiesTask;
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
