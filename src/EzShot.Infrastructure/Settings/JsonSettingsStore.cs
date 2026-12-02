using EzShot.Core.Recording;
using EzShot.Core.Settings;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Settings;

public sealed class JsonSettingsStore
{
    private readonly AtomicJsonStore<AppSettings> _store;

    // 기존 호출 계약을 유지하며 원자적 JSON 저장기를 준비한다.
    public JsonSettingsStore(string settingsPath)
    {
        if (string.IsNullOrWhiteSpace(settingsPath))
        {
            throw new ArgumentException("설정 파일 경로는 비어 있을 수 없습니다.", nameof(settingsPath));
        }

        _store = new(settingsPath, Normalize);
    }

    // 정상 설정 또는 검증된 백업을 읽는다.
    public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => _store.LoadAsync(cancellationToken);

    // 검증된 새 설정을 기존 정상 백업과 함께 저장한다.
    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) => _store.SaveAsync(settings, cancellationToken);

    // 숫자 보정은 Rust에 맡기고 기존 단축키와 표시 모델을 유지합니다.
    private static AppSettings Normalize(AppSettings? settings)
    {
        if (settings is null)
        {
            return new AppSettings();
        }

        var values = NativeSettingsPolicy.Normalize(new NativeAppSettings { RecordingFps = settings.RecordingFrameRate,
            Quality = (int)settings.RecordingQualityProfile, Ram = settings.VideoPreviewRamPercent,
            Divisor = settings.VideoPreviewDivisor, PreviewFps = settings.VideoPreviewFrameRateLimit });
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
            RecordingFrameRate = values.RecordingFps,
            VideoPreviewRamPercent = values.Ram,
            VideoPreviewDivisor = values.Divisor,
            VideoPreviewFrameRateLimit = values.PreviewFps,
            RecordingQualityProfile = (RecordingQualityProfile)values.Quality
        };
    }
}
