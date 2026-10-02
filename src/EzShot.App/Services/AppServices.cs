using EzShot.Core.Capture;
using EzShot.Core.History;
using EzShot.Core.Recording;
using EzShot.Core.Settings;
using EzShot.Infrastructure.Recording;
using EzShot.Infrastructure.Settings;
using EzShot.Infrastructure.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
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

    private static readonly Lazy<RecordingStartupCoordinator> RecordingStartup = new(() =>
        new RecordingStartupCoordinator(
            FfmpegPath ?? throw new InvalidOperationException("FFmpeg 실행 파일을 찾을 수 없습니다."),
            new FfmpegEncoderCapabilityProbe(),
            new RecordingEncoderPreferenceStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EzShot", "recording-encoder-preference.json")),
            RecordingDiagnosticsStore));

    // 앱 재실행 후에도 성공 인코더를 읽고 재사용하는 녹화 시작 서비스를 반환합니다.
    public static RecordingStartupCoordinator CreateRecordingStartupCoordinator() => RecordingStartup.Value;

    // 인코더 검사 전에 실제 녹화 폴더의 파일 생성 권한을 확인합니다.
    public static void VerifyRecordingStorageAccess()
    {
        var path = RecordingStore.CreateEncodedVideoPath();
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    // 캡처 서비스와 편집창을 사용하기 전에 이전 Windows 세션의 임시 작업을 정리한다.
    public static Task InitializeWindowsSessionAsync() => Task.Run(async () =>
    {
        var identity = WindowsBootSession.ReadIdentity();
        var session = new WindowsSessionWorkspace(VideoWorkspaceDirectory, RecordingTempDirectory, VideoLibrary);
        await session.InitializeAsync(identity).ConfigureAwait(false);
    });

    public static async Task LoadSettingsAsync()
    {
        CurrentSettings = await SettingsStore.LoadAsync();
    }

    // 디스크 저장이 성공한 뒤에만 현재 설정을 변경하여 실패 시 원래 값을 보존합니다.
    public static async Task SaveSettingsAsync(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await SettingsStore.SaveAsync(settings);
        CurrentSettings = settings;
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
