using EzShot.Core.Settings;
using EzShot.Infrastructure.Hotkeys;

namespace EzShot.App.Services;

public sealed class HotkeyRegistrationManager : IDisposable
{
    private readonly Win32HotkeyService _hotkeyService = new();
    private readonly PrintScreenHotkeyInterceptor _printScreenInterceptor;
    private readonly Dictionary<int, AppCommandKind> _commandsById = new();
    private readonly List<HotkeyRegistrationFailure> _failures = new();
    private nint _windowHandle;

    public HotkeyRegistrationManager(Action<AppCommandKind> commandDispatcher)
    {
        _printScreenInterceptor = new PrintScreenHotkeyInterceptor(commandDispatcher);
    }

    public IReadOnlyList<HotkeyRegistrationFailure> RegisterAll(nint windowHandle, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        UnregisterAll();
        _failures.Clear();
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
        Register(AppCommandKind.ShowMainWindow, settings.ShowMainWindowHotkey);

        return _failures.ToArray();
    }

    public bool TryGetCommand(int id, out AppCommandKind commandKind)
    {
        return _commandsById.TryGetValue(id, out commandKind);
    }

    public void UnregisterAll()
    {
        _printScreenInterceptor.Clear();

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
        _printScreenInterceptor.Dispose();
    }

    private void Register(AppCommandKind commandKind, HotkeyGesture gesture)
    {
        if (!gesture.IsAssigned)
        {
            return;
        }

        if (gesture.Key == HotkeyGesture.PrintScreenKey)
        {
            if (_printScreenInterceptor.Register(commandKind, gesture))
            {
                return;
            }

            _failures.Add(new HotkeyRegistrationFailure(commandKind, gesture));
            return;
        }

        var id = (int)commandKind;
        if (_hotkeyService.Register(_windowHandle, id, gesture))
        {
            _commandsById[id] = commandKind;
            return;
        }

        _failures.Add(new HotkeyRegistrationFailure(commandKind, gesture));
    }
}
