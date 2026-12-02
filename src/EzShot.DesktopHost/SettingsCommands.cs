using System.Diagnostics;
using System.Text.Json;
using EzShot.App.Services;
using EzShot.Core.Recording;
using EzShot.Core.Settings;
using EzShot.Core.Windowing;
using EzShot.Infrastructure.Settings;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.Win32;

namespace EzShot.DesktopHost;

public sealed partial class DesktopBackend
{
    private readonly SemaphoreSlim _settingsGate = new(1, 1);
    private readonly SemaphoreSlim _preferencesGate = new(1, 1);
    private JsonSettingsStore _settingsStore = null!;
    private AtomicJsonStore<EditorPreferences> _preferencesStore = null!;
    private WindowStateStore _windowStates = null!;
    private StartupRegistrationService _startup = null!;
    private AppSettings CurrentSettings { get; set; } = new();
    private EditorPreferences Preferences { get; set; } = new();

    // 기존 사용자별 ACL과 파일 스키마 검사로 세 종류 설정을 읽습니다.
    private async Task InitializeSettingsAsync()
    {
        _paths.EnsureWritable();
        _settingsStore = new JsonSettingsStore(_paths.FilePath("settings.json"));
        _preferencesStore = new AtomicJsonStore<EditorPreferences>(_paths.FilePath("editor-preferences.json"), EditorPreferences.Normalize);
        _windowStates = new WindowStateStore(_paths.FilePath("window-state.json"));
        _startup = new StartupRegistrationService(ReadDesktopStartup, WriteDesktopStartup, () => Path.Combine(AppDirectory, "EzShot.App.exe"));
        CurrentSettings = await _settingsStore.LoadAsync().ConfigureAwait(false);
        Preferences = await _preferencesStore.LoadAsync().ConfigureAwait(false);
        await _windowStates.LoadAsync().ConfigureAwait(false);
        Directory.CreateDirectory(WorkspaceRoot);
        var boot = await Task.Run(_readBootIdentity).ConfigureAwait(false);
        var session = new WindowsSessionWorkspace(Path.Combine(WorkspaceRoot, "Video"), Path.Combine(WorkspaceRoot, "Recordings"), VideoLibrary);
        await session.InitializeAsync(boot).ConfigureAwait(false);
        if (Preferences.RecordingLibraryDirectory is { } directory && Directory.Exists(directory))
            await VideoLibrary.ChangeRecordingDirectoryAsync(directory).ConfigureAwait(false);
    }

    // 동시에 열린 두 편집기의 변경을 최신 설정에 병합하고 저장 성공 뒤 반영합니다.
    private async Task ChangeSettingsAsync(Func<AppSettings, AppSettings> change, CancellationToken token)
    {
        await _settingsGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var next = change(CurrentSettings);
            await _settingsStore.SaveAsync(next, token).ConfigureAwait(false);
            CurrentSettings = await _settingsStore.LoadAsync().ConfigureAwait(false);
        }
        finally { _settingsGate.Release(); }
    }

    // 기존 편집기 환경설정 정책으로 보정한 값을 원자적으로 게시합니다.
    private async Task ChangePreferencesAsync(Func<EditorPreferences, EditorPreferences> change, CancellationToken token)
    {
        await _preferencesGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var next = EditorPreferences.Normalize(change(Preferences));
            await _preferencesStore.SaveAsync(next, token).ConfigureAwait(false);
            Preferences = next;
        }
        finally { _preferencesGate.Release(); }
    }

    // 설정 화면의 항목과 창 크기만 지정된 명령으로 변경합니다.
    private async Task<HostResponse> HandleSettingsAsync(string method, JsonElement args, CancellationToken token)
    {
        switch (method)
        {
            case "settings.get":
                return new(CurrentSettings);
            case "settings.startup":
                var start = args.GetProperty("enabled").GetBoolean();
                await _startup.SetRegisteredAsync(start, () => ChangeSettingsAsync(value => value with { StartWithWindows = start }, token)).ConfigureAwait(false);
                return new(CurrentSettings);
            case "settings.startupStatus":
                return new(new { registered = _startup.IsRegistered() });
            case "settings.update":
                await ChangeSettingsAsync(settings => ApplySetting(settings, args), token).ConfigureAwait(false);
                return new(CurrentSettings);
            case "settings.keyboard":
                Process.Start(new ProcessStartInfo("ms-settings:easeofaccess-keyboard") { UseShellExecute = true })?.Dispose();
                return new(null);
            case "window.default":
                var monitor = new WindowWorkArea(args.GetProperty("workWidth").GetInt32(), args.GetProperty("workHeight").GetInt32());
                var size = WindowKey(args) switch
                {
                    "Main" => AdaptiveWindowSizeCalculator.CalculateMainWindowSize(monitor),
                    "ImageEditor" or "VideoEditor" => AdaptiveWindowSizeCalculator.CalculateImageEditorWindowSize(monitor),
                    _ => throw new ArgumentException("지원하지 않는 창 기본 크기입니다.")
                };
                return new(size);
            case "window.get":
                return new(_windowStates.Get(WindowKey(args)));
            case "window.update":
                var key = WindowKey(args);
                var old = _windowStates.Get(key);
                var maximized = args.GetProperty("maximized").GetBoolean();
                var dpi = args.GetProperty("dpi").GetUInt32();
                var fallback = key == "Main" ? new WindowState(540, 650) : new WindowState(1150, 760);
                var next = maximized ? (old ?? fallback) with { Maximized = true } :
                    new WindowState(args.GetProperty("width").GetDouble(), args.GetProperty("height").GetDouble(), dpi);
                await _windowStates.UpdateAsync(key, next).ConfigureAwait(false);
                return new(next);
            default:
                throw new ArgumentException("지원하지 않는 설정 요청입니다.");
        }
    }

    // 표시되지 않는 설정과 기존 다른 편집기 값은 그대로 병합합니다.
    private static AppSettings ApplySetting(AppSettings settings, JsonElement args)
    {
        var key = ReadRequiredText(args, "key");
        var value = args.GetProperty("value");
        return key switch
        {
            "recordingFrameRate" => settings with { RecordingFrameRate = value.GetInt32() },
            "recordingQualityProfile" => settings with { RecordingQualityProfile = (RecordingQualityProfile)value.GetInt32() },
            "includeSystemAudio" => settings with { IncludeSystemAudio = value.GetBoolean() },
            _ => ApplyHotkey(settings, key, value.Deserialize<HotkeyGesture>(HostProtocol.Json) ?? HotkeyGesture.None)
        };
    }

    // 저장된 단축키 속성 이름과 같은 동작 하나에 제스처를 지정합니다.
    private static AppSettings ApplyHotkey(AppSettings settings, string key, HotkeyGesture gesture) => key switch
    {
        "showMainWindowHotkey" => settings with { ShowMainWindowHotkey = gesture },
        "directCaptureHotkey" => settings with { DirectCaptureHotkey = gesture },
        "regionCaptureHotkey" => settings with { RegionCaptureHotkey = gesture },
        "fullscreenCaptureHotkey" => settings with { FullscreenCaptureHotkey = gesture },
        "monitorCaptureHotkey" => settings with { MonitorCaptureHotkey = gesture },
        "unitRegionCaptureHotkey" => settings with { UnitRegionCaptureHotkey = gesture },
        "areaRecordingHotkey" => settings with { AreaRecordingHotkey = gesture },
        "unitRegionRecordingHotkey" => settings with { UnitRegionRecordingHotkey = gesture },
        "monitorRecordingHotkey" => settings with { MonitorRecordingHotkey = gesture },
        "captureHistoryHotkey" => settings with { CaptureHistoryHotkey = gesture },
        _ => throw new ArgumentException("지원하지 않는 설정입니다.")
    };

    // 기존 창 설정의 이름을 재사용해 논리 크기를 같은 파일 형태로 기록합니다.
    private static string WindowKey(JsonElement args) => ReadRequiredText(args, "key") switch
    {
        "main" => "Main", "image" => "ImageEditor", "video" => "VideoEditor",
        _ => throw new ArgumentException("지원하지 않는 창 크기 설정입니다.")
    };

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string DesktopRunValue = "EzShot Desktop";

    // 독립 Tauri 실행 파일의 시작프로그램 항목만 읽습니다.
    private static string? ReadDesktopStartup()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        return run?.GetValue(DesktopRunValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    // 기존 설치본의 EzShot 항목과 분리해 이 실행 파일의 등록만 변경합니다.
    private static void WriteDesktopStartup(string? command)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey, writable: true)
            ?? throw new InvalidOperationException("Windows 시작프로그램 키를 열 수 없습니다.");
        if (command is null) run.DeleteValue(DesktopRunValue, throwOnMissingValue: false);
        else run.SetValue(DesktopRunValue, command, RegistryValueKind.String);
    }
}
