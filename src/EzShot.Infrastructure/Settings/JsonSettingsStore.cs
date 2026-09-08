using System.Text.Json;
using EzShot.Core.Recording;
using EzShot.Core.Settings;

namespace EzShot.Infrastructure.Settings;

public sealed class JsonSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _settingsPath;

    public JsonSettingsStore(string settingsPath)
    {
        if (string.IsNullOrWhiteSpace(settingsPath))
        {
            throw new ArgumentException("설정 파일 경로는 비어 있을 수 없습니다.", nameof(settingsPath));
        }

        _settingsPath = settingsPath;
    }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_settingsPath))
        {
            return new AppSettings();
        }

        await using var stream = File.OpenRead(_settingsPath);
        var settings = await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonOptions, cancellationToken);

        return Normalize(settings);
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var parentDirectory = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrWhiteSpace(parentDirectory))
        {
            Directory.CreateDirectory(parentDirectory);
        }

        await using var stream = File.Create(_settingsPath);
        await JsonSerializer.SerializeAsync(stream, Normalize(settings), JsonOptions, cancellationToken);
    }

    private static AppSettings Normalize(AppSettings? settings)
    {
        if (settings is null)
        {
            return new AppSettings();
        }

        return settings with
        {
            DirectCaptureHotkey = settings.DirectCaptureHotkey ?? HotkeyGesture.None,
            RegionCaptureHotkey = settings.RegionCaptureHotkey ?? HotkeyGesture.None,
            FullscreenCaptureHotkey = settings.FullscreenCaptureHotkey ?? HotkeyGesture.None,
            MonitorCaptureHotkey = settings.MonitorCaptureHotkey ?? HotkeyGesture.None,
            UnitRegionCaptureHotkey = settings.UnitRegionCaptureHotkey ?? HotkeyGesture.None,
            AreaRecordingHotkey = settings.AreaRecordingHotkey ?? HotkeyGesture.None,
            UnitRegionRecordingHotkey = settings.UnitRegionRecordingHotkey ?? HotkeyGesture.None,
            MonitorRecordingHotkey = settings.MonitorRecordingHotkey ?? HotkeyGesture.None,
            CaptureHistoryHotkey = settings.CaptureHistoryHotkey ?? HotkeyGesture.None,
            ShowMainWindowHotkey = settings.ShowMainWindowHotkey ?? HotkeyGesture.None,
            RecordingFrameRate = settings.RecordingFrameRate > 0 ? settings.RecordingFrameRate : 30,
            RecordingQualityProfile = Enum.IsDefined(settings.RecordingQualityProfile)
                ? settings.RecordingQualityProfile
                : RecordingQualityProfile.Standard
        };
    }
}
