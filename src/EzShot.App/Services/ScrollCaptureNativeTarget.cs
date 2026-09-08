using System.Runtime.InteropServices;
using EzShot.Core.Capture;

namespace EzShot.App.Services;

/// <summary>표준 세로 스크롤바가 실제로 있는 선택 HWND의 클라이언트 영역만 읽습니다.</summary>
internal static class ScrollCaptureNativeTarget
{
    // 선택 당시 HWND·PID·루트 관계·표시 경계를 실제 Win32 상태와 정확히 비교합니다.
    internal static bool HasSameWindowIdentityAndBounds(UnitRegionSelectionResult selection)
    {
        return IsWindow(selection.WindowHandle) && IsWindow(selection.RootWindowHandle)
            && GetAncestor(selection.WindowHandle, 2) == selection.RootWindowHandle
            && GetWindowThreadProcessId(selection.WindowHandle, out var processId) != 0
            && processId != 0 && processId == selection.WindowProcessId
            && GetWindowThreadProcessId(selection.RootWindowHandle, out var rootProcessId) != 0
            && rootProcessId != 0 && rootProcessId == selection.RootProcessId
            && UnitRegionDetectionService.TryGetCurrentCandidateBounds(selection.WindowHandle, out var currentBounds)
            && currentBounds == selection.Candidate.Bounds;
    }

    // 표준 스크롤 범위와 HWND 신원 및 화면 좌표 클라이언트 경계를 함께 검증합니다.
    internal static bool TryRead(UnitRegionSelectionResult selection, out ScreenRect bounds)
    {
        bounds = default;
        var window = selection.WindowHandle;
        if (!HasSameWindowIdentityAndBounds(selection) || !IsWindowVisible(window))
            return false;
        if ((GetWindowLong(window, -16) & 0x00200000) == 0)
            return false;
        var scroll = new NativeScrollInfo { Size = (uint)Marshal.SizeOf<NativeScrollInfo>(), Mask = 3 };
        if (!GetScrollInfo(window, 1, ref scroll) || scroll.Page == 0
            || (long)scroll.Maximum - scroll.Minimum + 1 <= scroll.Page)
            return false;
        if (!GetClientRect(window, out var client))
            return false;
        var origin = new NativePoint { X = client.Left, Y = client.Top };
        var end = new NativePoint { X = client.Right, Y = client.Bottom };
        if (!ClientToScreen(window, ref origin) || !ClientToScreen(window, ref end))
            return false;
        var width = (long)end.X - origin.X;
        var height = (long)end.Y - origin.Y;
        if (width <= 0 || width > int.MaxValue || height <= 0 || height > int.MaxValue)
            return false;
        bounds = new ScreenRect(origin.X, origin.Y, (int)width, (int)height);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeScrollInfo
    {
        public uint Size;
        public uint Mask;
        public int Minimum;
        public int Maximum;
        public uint Page;
        public int Position;
        public int TrackPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    // 선택 HWND의 현재 생존 여부를 확인합니다.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);

    // 숨긴 컨트롤을 본문으로 선택하지 않도록 표시 상태를 확인합니다.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    // 실제 루트 창을 조회해 선택한 창 계층이 유지되는지 확인합니다.
    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    // HWND 재사용을 구분하도록 창을 소유한 프로세스를 조회합니다.
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    // 포인터가 아닌 32비트 창 스타일에서 표준 세로 스크롤바 유무를 읽습니다.
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    // 사용자 정의 스크롤 컨트롤 메시지를 보내지 않고 표준 세로 스크롤 정보를 읽습니다.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetScrollInfo(nint window, int bar, ref NativeScrollInfo info);

    // 테두리와 표준 스크롤바를 제외한 클라이언트 경계를 읽습니다.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out NativeRect rectangle);

    // 현재 DPI 인식 문맥의 클라이언트 좌표를 물리 화면 좌표로 변환합니다.
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref NativePoint point);
}
