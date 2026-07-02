using System.Diagnostics;
using System.Runtime.InteropServices;

namespace EzShot.App.Services;

internal static class ShellFlyoutDismissalService
{
    private const int DismissSettleDelayMilliseconds = 80;
    private const int ShellFlyoutClosePollIntervalMilliseconds = 16;
    private const int ShellFlyoutCloseMaxWaitMilliseconds = 800;
    private const int DwmwaCloaked = 14;
    private const uint InputKeyboard = 1;
    private const ushort VkEscape = 0x1B;
    private const uint KeyeventfKeyup = 0x0002;

    private static readonly HashSet<string> ShellFlyoutProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "StartMenuExperienceHost",
        "SearchHost",
        "ShellExperienceHost"
    };

    public static async Task DismissIfForegroundShellFlyoutAsync()
    {
        if (!IsForegroundShellFlyout() && !HasVisibleShellFlyoutWindow())
        {
            return;
        }

        SendEscapeKeyPress();
        await WaitForShellFlyoutToCloseAsync();
        await WaitForDesktopCompositionToSettleAsync();
    }

    internal static bool IsShellFlyoutProcessName(string? processName)
    {
        return !string.IsNullOrWhiteSpace(processName)
            && ShellFlyoutProcessNames.Contains(processName);
    }

    private static bool IsForegroundShellFlyout()
    {
        var foregroundWindow = GetForegroundWindow();
        if (foregroundWindow == nint.Zero)
        {
            return false;
        }

        _ = GetWindowThreadProcessId(foregroundWindow, out var processId);
        if (processId == 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);
            return IsShellFlyoutProcessName(process.ProcessName);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static bool HasVisibleShellFlyoutWindow()
    {
        var state = new ShellFlyoutWindowSearchState();
        var stateHandle = GCHandle.Alloc(state);

        try
        {
            EnumWindows(ShellFlyoutWindowCallback, GCHandle.ToIntPtr(stateHandle));
            return state.Found;
        }
        finally
        {
            stateHandle.Free();
        }
    }

    private static bool ShellFlyoutWindowCallback(nint hwnd, nint stateHandle)
    {
        if (!IsWindowVisible(hwnd) || IsWindowCloaked(hwnd))
        {
            return true;
        }

        _ = GetWindowThreadProcessId(hwnd, out var processId);
        if (processId == 0)
        {
            return true;
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);
            if (!IsShellFlyoutProcessName(process.ProcessName))
            {
                return true;
            }
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (InvalidOperationException)
        {
            return true;
        }

        var handle = GCHandle.FromIntPtr(stateHandle);
        if (handle.Target is ShellFlyoutWindowSearchState state)
        {
            state.Found = true;
        }

        return false;
    }

    private static bool IsWindowCloaked(nint hwnd)
    {
        var result = DwmGetWindowAttribute(hwnd, DwmwaCloaked, out var cloaked, Marshal.SizeOf<int>());
        return result == 0 && cloaked != 0;
    }

    private static void SendEscapeKeyPress()
    {
        var inputs = new[]
        {
            CreateKeyboardInput(VkEscape, 0),
            CreateKeyboardInput(VkEscape, KeyeventfKeyup)
        };

        var sentInputCount = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sentInputCount == inputs.Length)
        {
            return;
        }

        var error = Marshal.GetLastWin32Error();
        throw new InvalidOperationException($"시작 메뉴를 닫기 위한 Escape 입력을 전송하지 못했습니다. Win32 오류: {error}.");
    }

    private static async Task WaitForShellFlyoutToCloseAsync()
    {
        var maxAttempts = Math.Max(1, ShellFlyoutCloseMaxWaitMilliseconds / ShellFlyoutClosePollIntervalMilliseconds);

        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            FlushDesktopComposition();
            if (!HasVisibleShellFlyoutWindow())
            {
                return;
            }

            await Task.Delay(ShellFlyoutClosePollIntervalMilliseconds);
        }

        FlushDesktopComposition();
        if (HasVisibleShellFlyoutWindow())
        {
            throw new TimeoutException("시작 메뉴가 제한 시간 안에 닫히지 않았습니다.");
        }
    }

    private static async Task WaitForDesktopCompositionToSettleAsync()
    {
        FlushDesktopComposition();
        await Task.Delay(DismissSettleDelayMilliseconds);
        FlushDesktopComposition();
    }

    private static Input CreateKeyboardInput(ushort virtualKey, uint flags)
    {
        return new Input
        {
            Type = InputKeyboard,
            Union = new InputUnion
            {
                KeyboardInput = new KeyboardInput
                {
                    VirtualKey = virtualKey,
                    Flags = flags
                }
            }
        };
    }

    private static void FlushDesktopComposition()
    {
        var hresult = DwmFlush();
        if (hresult == 0)
        {
            return;
        }

        throw new InvalidOperationException($"시작 메뉴 닫기 후 화면 합성 대기 중 실패했습니다. HRESULT: 0x{hresult:X8}");
    }

    private sealed class ShellFlyoutWindowSearchState
    {
        public bool Found { get; set; }
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInput MouseInput;

        [FieldOffset(0)]
        public KeyboardInput KeyboardInput;

        [FieldOffset(0)]
        public HardwareInput HardwareInput;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint Message;
        public ushort ParamL;
        public ushort ParamH;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc enumProc, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint cInputs, Input[] pInputs, int cbSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
}
