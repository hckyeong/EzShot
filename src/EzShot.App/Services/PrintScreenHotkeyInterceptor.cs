using System.Diagnostics;
using System.Runtime.InteropServices;
using EzShot.Core.Settings;

namespace EzShot.App.Services;

public sealed class PrintScreenHotkeyInterceptor : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeydown = 0x0100;
    private const int WmKeyup = 0x0101;
    private const int WmSysKeydown = 0x0104;
    private const int WmSysKeyup = 0x0105;
    private const int VkSnapshot = 0x2C;
    private const int VkControl = 0x11;
    private const int VkShift = 0x10;
    private const int VkMenu = 0x12;
    private const int VkLeftWin = 0x5B;
    private const int VkRightWin = 0x5C;

    private readonly Action<AppCommandKind> _commandDispatcher;
    private readonly Dictionary<AppCommandKind, HotkeyGesture> _gesturesByCommand = new();
    private readonly LowLevelKeyboardProc _hookProc;
    private AppCommandKind? _activePrintScreenCommand;
    private nint _hookHandle;

    public PrintScreenHotkeyInterceptor(Action<AppCommandKind> commandDispatcher)
    {
        _commandDispatcher = commandDispatcher ?? throw new ArgumentNullException(nameof(commandDispatcher));
        _hookProc = HookCallback;
    }

    public bool Register(AppCommandKind commandKind, HotkeyGesture gesture)
    {
        ArgumentNullException.ThrowIfNull(gesture);

        if (gesture.Key != HotkeyGesture.PrintScreenKey)
        {
            throw new ArgumentException("PrintScreen 단축키만 저수준 훅으로 등록할 수 있습니다.", nameof(gesture));
        }

        if (ContainsGesture(commandKind, gesture))
        {
            return false;
        }

        _gesturesByCommand[commandKind] = gesture;

        if (_hookHandle != nint.Zero)
        {
            return true;
        }

        _hookHandle = SetWindowsHookEx(WhKeyboardLl, _hookProc, GetCurrentModuleHandle(), 0);
        if (_hookHandle != nint.Zero)
        {
            return true;
        }

        _gesturesByCommand.Remove(commandKind);
        return false;
    }

    public void Clear()
    {
        _gesturesByCommand.Clear();
        _activePrintScreenCommand = null;

        if (_hookHandle == nint.Zero)
        {
            return;
        }

        UnhookWindowsHookEx(_hookHandle);
        _hookHandle = nint.Zero;
    }

    public void Dispose()
    {
        Clear();
    }

    private nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode < 0 || !IsPrintScreenMessage(wParam))
        {
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        var hookInfo = Marshal.PtrToStructure<Kbdllhookstruct>(lParam);
        if (hookInfo.VkCode != VkSnapshot)
        {
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        if (IsKeyUpMessage(wParam))
        {
            if (_activePrintScreenCommand is not null)
            {
                _activePrintScreenCommand = null;
                return 1;
            }

            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        if (!TryGetMatchingCommand(out var commandKind))
        {
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        if (_activePrintScreenCommand is not null)
        {
            return 1;
        }

        _activePrintScreenCommand = commandKind;

        if (IsKeyDownMessage(wParam))
        {
            try
            {
                _commandDispatcher(commandKind);
            }
            catch (Exception)
            {
                // 훅 콜백 예외가 Windows 입력 처리 흐름으로 전파되지 않도록 막습니다.
            }
        }

        return 1;
    }

    private bool TryGetMatchingCommand(out AppCommandKind commandKind)
    {
        var ctrl = IsModifierDown(VkControl);
        var shift = IsModifierDown(VkShift);
        var alt = IsModifierDown(VkMenu);
        var win = IsModifierDown(VkLeftWin) || IsModifierDown(VkRightWin);

        foreach (var pair in _gesturesByCommand)
        {
            var gesture = pair.Value;
            if (gesture.Ctrl == ctrl
                && gesture.Shift == shift
                && gesture.Alt == alt
                && gesture.Win == win)
            {
                commandKind = pair.Key;
                return true;
            }
        }

        commandKind = default;
        return false;
    }

    private bool ContainsGesture(AppCommandKind commandKind, HotkeyGesture gesture)
    {
        foreach (var pair in _gesturesByCommand)
        {
            if (pair.Key != commandKind
                && pair.Value.Ctrl == gesture.Ctrl
                && pair.Value.Shift == gesture.Shift
                && pair.Value.Alt == gesture.Alt
                && pair.Value.Win == gesture.Win)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsKeyDownMessage(nint wParam)
    {
        var message = wParam.ToInt32();
        return message is WmKeydown or WmSysKeydown;
    }

    private static bool IsKeyUpMessage(nint wParam)
    {
        var message = wParam.ToInt32();
        return message is WmKeyup or WmSysKeyup;
    }

    private static bool IsPrintScreenMessage(nint wParam)
    {
        var message = wParam.ToInt32();
        return message is WmKeydown or WmKeyup or WmSysKeydown or WmSysKeyup;
    }

    private static bool IsModifierDown(int virtualKey)
    {
        return (GetAsyncKeyState(virtualKey) & 0x8000) != 0;
    }

    private static nint GetCurrentModuleHandle()
    {
        using var currentProcess = Process.GetCurrentProcess();
        var moduleName = currentProcess.MainModule?.ModuleName;
        return string.IsNullOrWhiteSpace(moduleName)
            ? nint.Zero
            : GetModuleHandle(moduleName);
    }

    private delegate nint LowLevelKeyboardProc(int nCode, nint wParam, nint lParam);

#pragma warning disable CS0649
    [StructLayout(LayoutKind.Sequential)]
    private struct Kbdllhookstruct
    {
        public int VkCode;
        public int ScanCode;
        public int Flags;
        public int Time;
        public nint ExtraInfo;
    }
#pragma warning restore CS0649

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(
        int idHook,
        LowLevelKeyboardProc lpfn,
        nint hmod,
        uint dwThreadId);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint GetModuleHandle(string lpModuleName);
}
