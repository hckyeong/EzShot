using EzShot.Core.Recording;

namespace EzShot.Core.Settings;

public sealed record AppSettings
{
    public int SchemaVersion { get; init; } = 1;
    public HotkeyGesture DirectCaptureHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture RegionCaptureHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture FullscreenCaptureHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture MonitorCaptureHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture UnitRegionCaptureHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture AreaRecordingHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture UnitRegionRecordingHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture MonitorRecordingHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture CaptureHistoryHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture ShowMainWindowHotkey { get; init; } = HotkeyGesture.None;

    public int RecordingFrameRate { get; init; } = 30;

    public RecordingQualityProfile RecordingQualityProfile { get; init; } = RecordingQualityProfile.Standard;

    public bool CopyScreenshotToClipboard { get; init; } = true;

    public bool IncludeSystemAudio { get; init; }

    public bool StartWithWindows { get; init; }

    public int VideoPreviewRamPercent { get; init; } = 20;

    public int VideoPreviewDivisor { get; init; } = 2;

    public int VideoPreviewFrameRateLimit { get; init; } = 0;
}
