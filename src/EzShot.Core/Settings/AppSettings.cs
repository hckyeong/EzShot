using EzShot.Core.Recording;

namespace EzShot.Core.Settings;

public sealed record AppSettings
{
    public HotkeyGesture AreaCaptureHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture FullscreenCaptureHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture AreaRecordingHotkey { get; init; } = HotkeyGesture.None;

    public HotkeyGesture FullscreenRecordingHotkey { get; init; } = HotkeyGesture.None;

    public RecordingPreset RecordingPreset { get; init; } = RecordingPreset.Balanced;

    public bool CopyScreenshotToClipboard { get; init; } = true;

    public bool IncludeSystemAudio { get; init; }
}
