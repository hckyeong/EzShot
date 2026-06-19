using System.Runtime.InteropServices;
using EzShot.Core.Settings;

namespace EzShot.Infrastructure.Hotkeys;

public sealed class Win32HotkeyService
{
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkSnapshot = 0x2C;

    public bool Register(nint hwnd, int id, HotkeyGesture gesture)
    {
        ArgumentNullException.ThrowIfNull(gesture);

        if (!gesture.IsAssigned)
        {
            return false;
        }

        return RegisterHotKey(hwnd, id, BuildModifiers(gesture), BuildVirtualKey(gesture));
    }

    public void Unregister(nint hwnd, int id)
    {
        UnregisterHotKey(hwnd, id);
    }

    internal static uint BuildModifiers(HotkeyGesture gesture)
    {
        ArgumentNullException.ThrowIfNull(gesture);

        var modifiers = ModNoRepeat;

        if (gesture.Ctrl)
        {
            modifiers |= ModControl;
        }

        if (gesture.Shift)
        {
            modifiers |= ModShift;
        }

        if (gesture.Alt)
        {
            modifiers |= ModAlt;
        }

        if (gesture.Win)
        {
            modifiers |= ModWin;
        }

        return modifiers;
    }

    internal static uint BuildVirtualKey(HotkeyGesture gesture)
    {
        ArgumentNullException.ThrowIfNull(gesture);

        if (!gesture.IsAssigned)
        {
            throw new ArgumentException("할당되지 않은 단축키는 가상 키로 변환할 수 없습니다.", nameof(gesture));
        }

        if (gesture.Key == HotkeyGesture.PrintScreenKey)
        {
            return VkSnapshot;
        }

        var key = gesture.Key[0];
        if (key is >= 'A' and <= 'Z' || key is >= '0' and <= '9')
        {
            return key;
        }

        throw new ArgumentException("전역 단축키는 A-Z, 0-9, PrintScreen 키만 지원합니다.", nameof(gesture));
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint hWnd, int id);
}
