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

    public static SettingsPathProvider SettingsPaths { get; } = new(AppContext.BaseDirectory);
    private static readonly JsonSettingsStore SettingsStore = new(SettingsPaths.FilePath("settings.json"));
    public static WindowStateStore WindowStates { get; } = new(SettingsPaths.FilePath("window-state.json"));
    private static readonly AtomicJsonStore<EditorPreferences> PreferencesStore = new(SettingsPaths.FilePath("editor-preferences.json"), EditorPreferences.Normalize);
    private static readonly SemaphoreSlim SettingsGate = new(1, 1);
    private static readonly SemaphoreSlim PreferencesGate = new(1, 1);
    public static EditorPreferences Preferences { get; private set; } = new();
    public static bool SettingsLoaded { get; private set; }
    private static bool _settingsErrorShown;
    private static readonly List<Func<EditorPreferences, EditorPreferences>> PendingPreferences = new();
    private static Task _preferencesSaveTask = Task.CompletedTask;
    private static string? _lastRecordingSaveDirectory;

    private static readonly FfmpegRecordingDiagnosticsStore RecordingDiagnosticsStore = new(
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EzShot",
            "recording-diagnostics.json"));

    public static SessionHistoryStore History { get; } = new();

    public static ClipboardService Clipboard { get; } = new();

    public static CaptureTransferFileStore CaptureTransfers { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EzShot", "CaptureTransfers"));

    public static ScreenshotCaptureService ScreenshotCapture { get; } = new();

    public static BrowserScrollCaptureService BrowserScrollCapture { get; } = new(ScreenshotCapture);

    public static DisplayMonitorService DisplayMonitors { get; } = new();

    public static StartupRegistrationService StartupRegistration { get; } = new();

    public static TempRecordingStore RecordingStore { get; } = new(RecordingTempDirectory);

    public static string VideoWorkspaceDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EzShot", "VideoEditor");

    public static VideoLibraryStore VideoLibrary { get; } = new(Path.Combine(VideoWorkspaceDirectory, "MediaLibrary"));

    public static Window? MainWindow { get; set; }

    public static ScreenRect? LastCaptureRect { get; set; }

    public static string? LastRecordingSaveDirectory
    {
        get => _lastRecordingSaveDirectory ?? Preferences.RecordingSaveDirectory;
        set
        {
            _lastRecordingSaveDirectory = value;
            ChangePreferences(p => p with { RecordingSaveDirectory = value });
        }
    }

    public static AppSettings CurrentSettings { get; private set; } = new();

    private static Task<FfmpegEncoderCapabilities>? _encoderCapabilitiesTask;

    private static readonly Lazy<RecordingStartupCoordinator> RecordingStartup = new(() =>
        new RecordingStartupCoordinator(
            new NativeRecordingEncoderProbe(),
            new RecordingEncoderPreferenceStore(SettingsPaths.FilePath("recording-encoder-preference.json")),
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
        await CaptureTransfers.InitializeAsync(identity).ConfigureAwait(false);
    });

    // 사용자별 설치 폴더를 준비하고 이전 설정을 한 번 이관한 뒤 첫 창의 기본값을 읽는다.
    public static async Task LoadSettingsAsync()
    {
        SettingsPaths.EnsureWritable();
        var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EzShot");
        await SettingsPaths.MigrateAsync<AppSettings>("settings.json", legacy);
        var encoderPath = SettingsPaths.FilePath("recording-encoder-preference.json");
        if (!File.Exists(encoderPath) && await new RecordingEncoderPreferenceStore(Path.Combine(legacy, "recording-encoder-preference.json")).LoadAsync() is { } encoder)
            await new RecordingEncoderPreferenceStore(encoderPath).SaveAsync(encoder);
        CurrentSettings = await SettingsStore.LoadAsync();
        Preferences = await PreferencesStore.LoadAsync();
        if (Preferences.RecordingLibraryDirectory is { } recordingDirectory && Directory.Exists(recordingDirectory))
            await VideoLibrary.ChangeRecordingDirectoryAsync(recordingDirectory);
        await WindowStates.LoadAsync();
        SettingsLoaded = true;
    }

    // 디스크 저장이 성공한 뒤에만 현재 설정을 변경하여 실패 시 원래 값을 보존합니다.
    public static async Task SaveSettingsAsync(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var baseline = CurrentSettings;
        var changes = typeof(AppSettings).GetProperties().Where(p => !Equals(p.GetValue(baseline), p.GetValue(settings))).ToArray();
        await SettingsGate.WaitAsync();
        try
        {
            var next = CurrentSettings with { };
            foreach (var property in changes) property.SetValue(next, property.GetValue(settings));
            await SettingsStore.SaveAsync(next);
            CurrentSettings = next;
        }
        finally { SettingsGate.Release(); }
    }

    // 도구 선택값은 최신 기본값에 병합하고 저장 오류를 한 번 안내한다.
    public static void ChangePreferences(Func<EditorPreferences, EditorPreferences> change)
    {
        if (!SettingsLoaded) return;
        PendingPreferences.Add(change);
        if (_preferencesSaveTask.IsCompleted) _preferencesSaveTask = SavePendingPreferencesAsync();
    }

    // 연속 숫자 드래그는 하나의 쓰기로 병합하고 저장 중 들어온 변경도 순서대로 반영한다.
    private static async Task SavePendingPreferencesAsync()
    {
        while (PendingPreferences.Count > 0)
        {
            await Task.Delay(250);
            var changes = PendingPreferences.ToArray();
            PendingPreferences.Clear();
            try { await UpdatePreferencesAsync(value => changes.Aggregate(value, (current, change) => change(current))); }
            catch (Exception error) { ReportSettingsError(error); }
        }
    }

    // 서로 다른 창의 옵션 변경을 직렬화하여 다른 설정을 덮어쓰지 않는다.
    public static async Task UpdatePreferencesAsync(Func<EditorPreferences, EditorPreferences> change)
    {
        await PreferencesGate.WaitAsync();
        try
        {
            var next = EditorPreferences.Normalize(change(Preferences));
            await PreferencesStore.SaveAsync(next);
            Preferences = next;
        }
        finally { PreferencesGate.Release(); }
    }

    // 저장 실패를 숨기지 않고 실제 설정 경로와 함께 사용자에게 알린다.
    public static void ReportSettingsError(Exception error)
    {
        if (_settingsErrorShown) return;
        _settingsErrorShown = true;
        System.Windows.Forms.MessageBox.Show($"설정을 저장하지 못했습니다. 기존 정상 설정은 보존됩니다.\n{SettingsPaths.Root}\n\n{error.Message}",
            "EzShot 설정 저장", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
    }

    // 정상 종료 전에 이미 예약된 설정 저장이 끝날 때까지 비동기로 기다린다.
    public static async Task FlushSettingsAsync()
    {
        await _preferencesSaveTask;
        await PreferencesGate.WaitAsync();
        PreferencesGate.Release();
        await SettingsGate.WaitAsync();
        SettingsGate.Release();
    }

    // 화면 녹화는 외부 FFmpeg 설치 여부와 무관하게 Rust 엔진으로 시작합니다.
    public static NativeScreenRecorder CreateScreenRecorder()
    {
        return new NativeScreenRecorder(RecordingDiagnosticsStore);
    }

    // 녹화 미리보기는 Rust 변환기를 사용하여 외부 실행 파일 경로와 분리합니다.
    public static RecordingPreviewService CreateRecordingPreviewService()
    {
        return new RecordingPreviewService(RecordingStore);
    }

    // 가져오기 정보 조회는 외부 실행 파일 없이 Rust 읽기 경로를 제공합니다.
    public static FfmpegMediaMetadataProbe CreateMediaMetadataProbe()
    {
        return new FfmpegMediaMetadataProbe();
    }

    // 직접 옵션을 요청하는 호출도 현재 Rust 녹화 엔진의 등록 제조사를 기준으로 선택합니다.
    public static async Task<RealtimeRecordingEncodingOptions> CreateRealtimeEncodingOptionsAsync(
        ScreenRect sourceRect,
        int frameRate,
        CancellationToken cancellationToken)
    {
        var capabilities = await GetEncoderCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        if (capabilities.SupportedEncoders.Count == 0)
        {
            throw new InvalidOperationException("현재 Windows에서 사용 가능한 H.264 인코더를 찾을 수 없습니다.");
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

    // 등록 상태 조회는 재사용하되 실패·취소된 작업은 다음 요청에서 다시 확인합니다.
    private static Task<FfmpegEncoderCapabilities> GetEncoderCapabilitiesAsync(CancellationToken cancellationToken)
    {
        if (_encoderCapabilitiesTask is null
            || _encoderCapabilitiesTask.IsCanceled
            || _encoderCapabilitiesTask.IsFaulted)
        {
            _encoderCapabilitiesTask = ReadNativeEncoderCapabilitiesAsync(cancellationToken);
        }

        return _encoderCapabilitiesTask;
    }

    // 기존 옵션 응답 형식을 유지하며 실제 제조사 목록은 네이티브 엔진에서 가져옵니다.
    private static async Task<FfmpegEncoderCapabilities> ReadNativeEncoderCapabilitiesAsync(CancellationToken cancellationToken)
    {
        var available = await new NativeRecordingEncoderProbe().ReadAvailableEncodersAsync(cancellationToken).ConfigureAwait(false);
        return new(available.Contains(RealtimeRecordingEncoderKind.MediaFoundationH264), false, available);
    }

}
