using EzShot.Core.Settings;
using EzShot.Infrastructure.Hotkeys;

namespace EzShot.App.Services;

public sealed class HotkeyRegistrationManager : IDisposable
{
    private readonly Win32HotkeyService _hotkeyService = new();
    private readonly Dictionary<int, AppCommandKind> _commandsById = new();
    private nint _windowHandle;

    public void RegisterAll(nint windowHandle, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        UnregisterAll();
        _windowHandle = windowHandle;

        Register(AppCommandKind.DirectCapture, settings.DirectCaptureHotkey);
        Register(AppCommandKind.RegionCapture, settings.RegionCaptureHotkey);
        Register(AppCommandKind.FullscreenCapture, settings.FullscreenCaptureHotkey);
        Register(AppCommandKind.MonitorCapture, settings.MonitorCaptureHotkey);
        Register(AppCommandKind.UnitRegionCapture, settings.UnitRegionCaptureHotkey);
        Register(AppCommandKind.AreaRecording, settings.AreaRecordingHotkey);
        Register(AppCommandKind.UnitRegionRecording, settings.UnitRegionRecordingHotkey);
        Register(AppCommandKind.MonitorRecording, settings.MonitorRecordingHotkey);
        Register(AppCommandKind.CaptureHistory, settings.CaptureHistoryHotkey);
    }

    public bool TryGetCommand(int id, out AppCommandKind commandKind)
    {
        return _commandsById.TryGetValue(id, out commandKind);
    }

    public void UnregisterAll()
    {
        if (_windowHandle == nint.Zero)
        {
            _commandsById.Clear();
            return;
        }

        foreach (var id in _commandsById.Keys.ToArray())
        {
            _hotkeyService.Unregister(_windowHandle, id);
        }

        _commandsById.Clear();
    }

    public void Dispose()
    {
        UnregisterAll();
    }

    private void Register(AppCommandKind commandKind, HotkeyGesture gesture)
    {
        if (!gesture.IsAssigned)
        {
            return;
        }

        var id = (int)commandKind;
        if (_hotkeyService.Register(_windowHandle, id, gesture))
        {
            _commandsById[id] = commandKind;
        }
    }
}
