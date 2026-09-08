using System.Runtime.InteropServices;
using EzShot.Core.Capture;

namespace EzShot.App.Services;

public sealed class BrowserScrollInputService : IDisposable
{
    private const uint GaRoot = 2;
    private const uint InputMouse = 0;
    private const uint MouseEventfWheel = 0x0800;
    private const uint WmNull = 0x0000;
    private const uint SmtoBlock = 0x0001;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint SmtoErrorOnExit = 0x0020;
    private const int WheelDelta = 120;
    private const uint ForegroundActivationBarrierTimeoutMilliseconds = 2_000;
    private const int VirtualKeyEscape = 0x1B;
    private const int VirtualKeyShift = 0x10;
    private const int VirtualKeyControl = 0x11;
    private const int VirtualKeyMenu = 0x12;
    private const int KeyStatePressed = 0x8000;

    private readonly nint _targetWindow;
    private readonly nint _selectionWindow;
    private readonly uint _targetProcessId;
    private readonly uint _selectionWindowProcessId;
    private readonly ScreenRect _selectionBounds;
    private readonly NativePoint _selectionCenter;
    private readonly NativePoint _originalCursorPosition;
    private readonly bool _usesPersistedUnitRegionTarget;
    private bool _disposed;

    // 스크롤 입력 세션이 검증할 창 식별자와 커서 복원 위치를 보관합니다.
    private BrowserScrollInputService(
        nint targetWindow,
        NativePoint selectionCenter,
        NativePoint originalCursorPosition,
        nint selectionWindow = default,
        uint targetProcessId = default,
        uint selectionWindowProcessId = default,
        ScreenRect selectionBounds = default,
        bool usesPersistedUnitRegionTarget = false)
    {
        _targetWindow = targetWindow;
        _selectionWindow = selectionWindow;
        _targetProcessId = targetProcessId;
        _selectionWindowProcessId = selectionWindowProcessId;
        _selectionBounds = selectionBounds;
        _selectionCenter = selectionCenter;
        _originalCursorPosition = originalCursorPosition;
        _usesPersistedUnitRegionTarget = usesPersistedUnitRegionTarget;
    }

    // 기존 사각형 선택의 중앙점에서 루트 창을 찾는 호환 경로를 생성합니다.
    public static BrowserScrollInputService Create(ScreenRect selectionBounds)
    {
        var selectionCenter = GetSelectionCenter(selectionBounds);
        var hitWindow = WindowFromPoint(selectionCenter);
        if (hitWindow == nint.Zero)
        {
            throw new InvalidOperationException("선택 영역 중앙에서 대상 창을 찾지 못했습니다.");
        }

        if (hitWindow == GetDesktopWindow() || hitWindow == GetShellWindow())
        {
            throw new InvalidOperationException("Windows Shell 영역은 스크롤 캡처 대상으로 사용할 수 없습니다.");
        }

        Marshal.SetLastPInvokeError(0);
        var targetWindow = GetAncestor(hitWindow, GaRoot);
        if (targetWindow == nint.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            throw new InvalidOperationException($"대상 창의 최상위 창을 찾지 못했습니다. Win32 오류: {error}.");
        }

        if (!IsWindow(targetWindow))
        {
            throw new InvalidOperationException("선택한 스크롤 캡처 대상 창이 유효하지 않습니다.");
        }

        var targetProcessId = GetTargetProcessId(targetWindow);
        if (targetProcessId == (uint)Environment.ProcessId)
        {
            throw new InvalidOperationException("EzShot 자체 창은 스크롤 캡처 대상으로 사용할 수 없습니다.");
        }

        if (IsShellTarget(targetWindow, targetProcessId))
        {
            throw new InvalidOperationException("Windows Shell 창은 스크롤 캡처 대상으로 사용할 수 없습니다.");
        }

        if (!GetCursorPos(out var originalCursorPosition))
        {
            var error = Marshal.GetLastWin32Error();
            throw new InvalidOperationException($"현재 마우스 커서 위치를 읽지 못했습니다. Win32 오류: {error}.");
        }

        ActivateTargetWindow(targetWindow);

        var session = new BrowserScrollInputService(
            targetWindow,
            selectionCenter,
            originalCursorPosition,
            targetProcessId: targetProcessId);

        try
        {
            session.MoveCursorToSelectionPoint();
            session.EnsureTargetIsForeground("사각형 선택 세션 생성: 커서 이동 후");
            return session;
        }
        catch (Exception creationException)
        {
            try
            {
                session.Dispose();
            }
            catch (Exception restoreException)
            {
                creationException.Data[ScrollCaptureOperationException.CleanupFailureKey] = restoreException;
            }

            throw;
        }
    }

    // 확정된 단위영역의 창과 입력 위치를 그대로 사용하는 스크롤 입력 세션을 생성합니다.
    public static BrowserScrollInputService Create(UnitRegionSelectionResult selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(selection.Candidate);

        var selectionPoint = new NativePoint(selection.InputPoint.X, selection.InputPoint.Y);
        ValidatePersistedUnitRegionTarget(
            selection.WindowHandle,
            selection.RootWindowHandle,
            selection.WindowProcessId,
            selection.RootProcessId,
            selection.Candidate.Bounds,
            selectionPoint);

        if (!GetCursorPos(out var originalCursorPosition))
        {
            var error = Marshal.GetLastWin32Error();
            throw new InvalidOperationException($"현재 마우스 커서 위치를 읽지 못했습니다. Win32 오류: {error}.");
        }

        ActivateTargetWindow(selection.RootWindowHandle);

        var session = new BrowserScrollInputService(
            selection.RootWindowHandle,
            selectionPoint,
            originalCursorPosition,
            selection.WindowHandle,
            selection.RootProcessId,
            selection.WindowProcessId,
            selection.Candidate.Bounds,
            usesPersistedUnitRegionTarget: true);

        try
        {
            session.MoveCursorToSelectionPoint();
            session.EnsureTargetIsForeground("단위영역 선택 세션 생성: 커서 이동 후");
            return session;
        }
        catch (Exception creationException)
        {
            try
            {
                session.Dispose();
            }
            catch (Exception restoreException)
            {
                creationException.Data[ScrollCaptureOperationException.CleanupFailureKey] = restoreException;
            }

            throw;
        }
    }

    // 대상 루트 창이 전경에 있고 선택 시점의 단위영역 신원이 유지되는지 확인합니다.
    public void EnsureTargetIsForeground()
    {
        EnsureTargetIsForeground("공개 전경 확인");
    }

    // 호출 단계와 한 번 읽은 전경 상태를 보존하며 기존 대상 검증을 수행합니다.
    internal void EnsureTargetIsForeground(string stage)
    {
        ThrowIfDisposed();

        if (!IsWindow(_targetWindow))
        {
            throw new ScrollCaptureOperationException("SC-TARGET", "스크롤 캡처 대상 창이 더 이상 유효하지 않습니다.");
        }

        var actualWindow = GetForegroundWindow();
        if (actualWindow != _targetWindow)
        {
            uint actualProcessId = 0;
            if (actualWindow != nint.Zero
                && GetWindowThreadProcessId(actualWindow, out actualProcessId) == 0)
            {
                actualProcessId = 0;
            }

            throw new ScrollCaptureForegroundException(
                _targetWindow,
                actualWindow,
                _targetProcessId,
                actualProcessId,
                (uint)Environment.ProcessId,
                stage);
        }

        if (_usesPersistedUnitRegionTarget)
        {
            ValidatePersistedUnitRegionTarget(
                _selectionWindow,
                _targetWindow,
                _selectionWindowProcessId,
                _targetProcessId,
                _selectionBounds,
                _selectionCenter);
            return;
        }

        EnsureSelectionPointTargetsWindow();
    }

    public void ScrollUp(int detents)
    {
        SendWheel(GetWheelDelta(detents, 1));
    }

    public void ScrollDown(int detents)
    {
        SendWheel(GetWheelDelta(detents, -1));
    }

    public bool IsEscapePressed()
    {
        ThrowIfDisposed();
        return (GetAsyncKeyState(VirtualKeyEscape) & KeyStatePressed) != 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (!SetCursorPos(_originalCursorPosition.X, _originalCursorPosition.Y))
        {
            var error = Marshal.GetLastWin32Error();
            throw new InvalidOperationException($"원래 마우스 커서 위치를 복원하지 못했습니다. Win32 오류: {error}.");
        }

        _disposed = true;
    }

    // 입력 전과 커서 이동 후의 대상 상태를 구분해 검증한 뒤 휠 입력을 전송합니다.
    private void SendWheel(int wheelDelta)
    {
        ThrowIfDisposed();

        var inputSize = Marshal.SizeOf<Input>();
        ValidateInputSize(inputSize);

        var inputs = new[]
        {
            new Input
            {
                Type = InputMouse,
                Union = new InputUnion
                {
                    MouseInput = new MouseInput
                    {
                        MouseData = unchecked((uint)wheelDelta),
                        Flags = MouseEventfWheel
                    }
                }
            }
        };

        if (IsEscapePressed())
        {
            throw new OperationCanceledException("Escape 입력으로 스크롤 캡처가 취소되었습니다.");
        }

        EnsureNoModifierKeysPressed();
        EnsureTargetIsForeground("휠 입력: 커서 이동 전");
        MoveCursorToSelectionPoint();
        EnsureSelectionPointTargetsWindow();

        if (IsEscapePressed())
        {
            throw new OperationCanceledException("Escape 입력으로 스크롤 캡처가 취소되었습니다.");
        }

        EnsureNoModifierKeysPressed();
        EnsureTargetIsForeground("휠 입력: 커서 이동 후 전송 직전");
        var sentInputCount = SendInput((uint)inputs.Length, inputs, inputSize);
        if (sentInputCount != (uint)inputs.Length)
        {
            var error = Marshal.GetLastWin32Error();
            throw new ScrollCaptureOperationException("SC-INPUT", 
                $"마우스 휠 입력을 전송하지 못했습니다. 관리자 권한으로 실행된 브라우저의 UIPI 차단 여부를 확인해 주세요. " +
                $"전송: {sentInputCount}/{inputs.Length}, Win32 오류: {error}.");
        }
    }

    // 현재 입력 대상과 네이티브 호출 결과를 검증하고 확인된 실패를 구분합니다.
    private static void EnsureNoModifierKeysPressed()
    {
        if (IsKeyPressed(VirtualKeyShift)
            || IsKeyPressed(VirtualKeyControl)
            || IsKeyPressed(VirtualKeyMenu))
        {
            throw new ScrollCaptureOperationException("SC-INPUT", "스크롤 캡처 중에는 Ctrl, Shift, Alt 키를 놓아 주세요.");
        }
    }

    private static bool IsKeyPressed(int virtualKey)
    {
        return (GetAsyncKeyState(virtualKey) & KeyStatePressed) != 0;
    }

    // 현재 입력 대상과 네이티브 호출 결과를 검증하고 확인된 실패를 구분합니다.
    private void EnsureSelectionPointTargetsWindow()
    {
        var hitWindow = WindowFromPoint(_selectionCenter);
        if (hitWindow == nint.Zero)
        {
            throw new ScrollCaptureOperationException("SC-TARGET", "선택 영역 중앙에서 스크롤 캡처 대상 창을 다시 찾지 못했습니다.");
        }

        var rootWindow = GetAncestor(hitWindow, GaRoot);
        if (rootWindow != _targetWindow)
        {
            throw new ScrollCaptureOperationException("SC-TARGET", "다른 창이 스크롤 캡처 영역을 가려 입력을 중단했습니다.");
        }
    }

    // 저장된 창, 프로세스, 경계와 입력점이 현재 단위영역과 정확히 일치하는지 검증합니다.
    private static void ValidatePersistedUnitRegionTarget(
        nint selectionWindow,
        nint rootWindow,
        uint selectionWindowProcessId,
        uint rootProcessId,
        ScreenRect selectionBounds,
        NativePoint inputPoint)
    {
        ValidateSelectionBoundsAndInputPoint(selectionBounds, inputPoint);
        ValidateWindowIdentity(selectionWindow, selectionWindowProcessId, "선택한 단위영역 창");
        ValidateWindowIdentity(rootWindow, rootProcessId, "선택한 단위영역의 루트 창");

        Marshal.SetLastPInvokeError(0);
        var currentRootWindow = GetAncestor(selectionWindow, GaRoot);
        if (currentRootWindow == nint.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            throw new ScrollCaptureOperationException("SC-TARGET", $"선택한 단위영역의 루트 창을 다시 확인하지 못했습니다. Win32 오류: {error}.");
        }

        if (currentRootWindow != rootWindow)
        {
            throw new ScrollCaptureOperationException("SC-TARGET", "선택한 단위영역의 루트 창이 변경되어 스크롤 입력을 중단했습니다.");
        }

        if (!UnitRegionDetectionService.TryGetCurrentCandidateBounds(selectionWindow, out var currentBounds)
            || currentBounds != selectionBounds)
        {
            throw new ScrollCaptureOperationException("SC-TARGET", "선택한 단위영역의 현재 경계가 달라져 스크롤 입력을 중단했습니다.");
        }

        EnsureInputPointTargetsPersistedWindow(selectionWindow, rootWindow, inputPoint);
    }

    // 선택 경계의 메모리 상한과 입력점 포함 여부를 검증합니다.
    private static void ValidateSelectionBoundsAndInputPoint(ScreenRect selectionBounds, NativePoint inputPoint)
    {
        ScrollCaptureLimits.ValidateFrameSize(selectionBounds.Width, selectionBounds.Height);

        var right = (long)selectionBounds.X + selectionBounds.Width;
        var bottom = (long)selectionBounds.Y + selectionBounds.Height;
        if (right > int.MaxValue || bottom > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(selectionBounds),
                "선택한 단위영역 경계가 Win32 좌표 범위를 벗어났습니다.");
        }

        if (inputPoint.X < selectionBounds.X
            || inputPoint.X >= right
            || inputPoint.Y < selectionBounds.Y
            || inputPoint.Y >= bottom)
        {
            throw new ArgumentOutOfRangeException(
                nameof(inputPoint),
                "스크롤 입력 위치가 선택한 단위영역 경계 안에 있지 않습니다.");
        }
    }

    // 창 핸들과 저장된 프로세스 식별자가 현재 상태와 일치하고 허용 대상인지 확인합니다.
    private static void ValidateWindowIdentity(nint window, uint expectedProcessId, string targetName)
    {
        if (window == nint.Zero || !IsWindow(window))
        {
            throw new ScrollCaptureOperationException("SC-TARGET", $"{targetName}이 더 이상 유효하지 않습니다.");
        }

        var currentProcessId = GetTargetProcessId(window);
        if (expectedProcessId == 0 || currentProcessId != expectedProcessId)
        {
            throw new ScrollCaptureOperationException("SC-TARGET", $"{targetName}의 프로세스가 선택 시점과 달라졌습니다.");
        }

        if (currentProcessId == (uint)Environment.ProcessId)
        {
            throw new ScrollCaptureOperationException("SC-TARGET", "EzShot 자체 창은 스크롤 캡처 대상으로 사용할 수 없습니다.");
        }

        if (IsShellTarget(window, currentProcessId))
        {
            throw new ScrollCaptureOperationException("SC-TARGET", "Windows Shell 창은 스크롤 캡처 대상으로 사용할 수 없습니다.");
        }
    }

    // 입력점 아래 창이 선택 HWND 또는 그 자손이며 저장된 루트에 속하는지 확인합니다.
    private static void EnsureInputPointTargetsPersistedWindow(
        nint selectionWindow,
        nint rootWindow,
        NativePoint inputPoint)
    {
        var hitWindow = WindowFromPoint(inputPoint);
        if (hitWindow == nint.Zero)
        {
            throw new ScrollCaptureOperationException("SC-TARGET", "저장된 입력 위치에서 선택한 단위영역 창을 다시 찾지 못했습니다.");
        }

        var hitRootWindow = GetAncestor(hitWindow, GaRoot);
        if (hitRootWindow != rootWindow)
        {
            throw new ScrollCaptureOperationException("SC-TARGET", "다른 창이 선택한 단위영역의 입력 위치를 가려 스크롤 입력을 중단했습니다.");
        }

        if (hitWindow != selectionWindow && !IsChild(selectionWindow, hitWindow))
        {
            throw new ScrollCaptureOperationException("SC-TARGET", "같은 루트 창의 다른 단위영역이 입력 위치를 차지해 스크롤 입력을 중단했습니다.");
        }
    }

    // 현재 입력 대상과 네이티브 호출 결과를 검증하고 확인된 실패를 구분합니다.
    private void MoveCursorToSelectionPoint()
    {
        if (!SetCursorPos(_selectionCenter.X, _selectionCenter.Y))
        {
            var error = Marshal.GetLastWin32Error();
            throw new ScrollCaptureOperationException("SC-INPUT", $"마우스 커서를 선택 영역으로 이동하지 못했습니다. Win32 오류: {error}.");
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private static NativePoint GetSelectionCenter(ScreenRect selectionBounds)
    {
        if (selectionBounds.Width <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(selectionBounds),
                selectionBounds.Width,
                "선택 영역 너비는 0보다 커야 합니다.");
        }

        if (selectionBounds.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(selectionBounds),
                selectionBounds.Height,
                "선택 영역 높이는 0보다 커야 합니다.");
        }

        var centerX = (long)selectionBounds.X + (selectionBounds.Width / 2L);
        var centerY = (long)selectionBounds.Y + (selectionBounds.Height / 2L);
        if (centerX is < int.MinValue or > int.MaxValue
            || centerY is < int.MinValue or > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(selectionBounds),
                "선택 영역 중앙 좌표가 Win32 좌표 범위를 벗어났습니다.");
        }

        return new NativePoint((int)centerX, (int)centerY);
    }

    private static int GetWheelDelta(int detents, int direction)
    {
        if (detents <= 0 || detents > int.MaxValue / WheelDelta)
        {
            throw new ArgumentOutOfRangeException(
                nameof(detents),
                detents,
                $"휠 detent 수는 1 이상 {int.MaxValue / WheelDelta} 이하여야 합니다.");
        }

        if (direction is not 1 and not -1)
        {
            throw new ArgumentOutOfRangeException(nameof(direction));
        }

        var magnitude = checked(detents * WheelDelta);
        return direction > 0 ? magnitude : -magnitude;
    }

    // 현재 입력 대상과 네이티브 호출 결과를 검증하고 확인된 실패를 구분합니다.
    private static void ActivateTargetWindow(nint targetWindow)
    {
        if (!SetForegroundWindow(targetWindow))
        {
            throw new ScrollCaptureOperationException("SC-FOCUS", "스크롤 캡처 대상 창을 전경으로 활성화하지 못했습니다.");
        }

        // 교차 입력 큐의 활성화 통지는 비동기이므로 WM_NULL 처리 완료를 동기화 장벽으로 사용합니다.
        Marshal.SetLastPInvokeError(0);
        var activationBarrier = SendMessageTimeout(
            targetWindow,
            WmNull,
            nint.Zero,
            nint.Zero,
            SmtoBlock | SmtoAbortIfHung | SmtoErrorOnExit,
            ForegroundActivationBarrierTimeoutMilliseconds,
            out _);
        if (activationBarrier == nint.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            throw new ScrollCaptureOperationException("SC-FOCUS", 
                $"스크롤 캡처 대상 창의 전경 활성화 처리를 기다리지 못했습니다. Win32 오류: {error}.");
        }

        if (GetForegroundWindow() != targetWindow)
        {
            throw new ScrollCaptureOperationException("SC-FOCUS", "스크롤 캡처 대상 창의 전경 활성화를 확인하지 못했습니다.");
        }
    }

    // 현재 입력 대상과 네이티브 호출 결과를 검증하고 확인된 실패를 구분합니다.
    private static uint GetTargetProcessId(nint targetWindow)
    {
        Marshal.SetLastPInvokeError(0);
        var threadId = GetWindowThreadProcessId(targetWindow, out var processId);
        if (threadId == 0 || processId == 0)
        {
            var error = Marshal.GetLastWin32Error();
            throw new ScrollCaptureOperationException("SC-TARGET", $"대상 창의 프로세스를 확인하지 못했습니다. Win32 오류: {error}.");
        }

        return processId;
    }

    private static bool IsShellTarget(nint targetWindow, uint targetProcessId)
    {
        if (targetWindow == GetDesktopWindow())
        {
            return true;
        }

        var shellWindow = GetShellWindow();
        if (shellWindow == nint.Zero)
        {
            return false;
        }

        if (targetWindow == shellWindow)
        {
            return true;
        }

        var shellProcessId = GetTargetProcessId(shellWindow);
        return targetProcessId == shellProcessId;
    }

    private static void ValidateInputSize(int inputSize)
    {
        var expectedInputSize = IntPtr.Size == 8 ? 40 : 28;
        var expectedUnionSize = IntPtr.Size == 8 ? 32 : 24;
        var expectedUnionOffset = IntPtr.Size == 8 ? 8 : 4;
        var unionSize = Marshal.SizeOf<InputUnion>();
        var unionOffset = Marshal.OffsetOf<Input>(nameof(Input.Union)).ToInt32();

        if (inputSize != expectedInputSize
            || unionSize != expectedUnionSize
            || unionOffset != expectedUnionOffset)
        {
            throw new PlatformNotSupportedException(
                $"Win32 INPUT 구조체 레이아웃이 올바르지 않습니다. "
                + $"INPUT: {inputSize}/{expectedInputSize}, "
                + $"공용체: {unionSize}/{expectedUnionSize}, "
                + $"공용체 오프셋: {unionOffset}/{expectedUnionOffset}.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativePoint
    {
        public NativePoint(int x, int y)
        {
            X = x;
            Y = y;
        }

        public readonly int X;
        public readonly int Y;
    }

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
        public ushort ParameterLow;
        public ushort ParameterHigh;
    }

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetAncestor(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hwnd);

    // 지정 창이 선택 창의 하위 HWND인지 확인합니다.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(nint parentWindow, nint window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern nint GetDesktopWindow();

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SendMessageTimeout(
        nint hwnd,
        uint message,
        nint wParam,
        nint lParam,
        uint flags,
        uint timeoutMilliseconds,
        out nint result);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, Input[] inputs, int inputSize);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
