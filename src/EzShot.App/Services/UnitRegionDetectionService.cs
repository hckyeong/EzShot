using System.Runtime.InteropServices;
using EzShot.Core.Capture;
using Windows.Graphics;

namespace EzShot.App.Services;

public sealed class UnitRegionDetectionService
{
    private const int DwmWindowAttributeExtendedFrameBounds = 9;
    private const int MinimumHwndCandidateWidth = 96;
    private const int MinimumHwndCandidateHeight = 48;
    private const uint GaParent = 1;
    private const uint GaRoot = 2;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    private readonly uint _currentProcessId;
    private readonly bool _searchBehindOwner;

    // WinUI에서는 현재 프로세스의 선택 창을 영역 후보에서 제외합니다.
    public UnitRegionDetectionService() : this(checked((uint)Environment.ProcessId), false) { }

    // Tauri의 별도 호스트에서는 선택 오버레이를 소유한 프로세스를 제외합니다.
    internal UnitRegionDetectionService(uint ownerProcessId) : this(ownerProcessId, true) { }

    // 기존 WinUI 탐색은 유지하고 별도 호스트의 오버레이 제외만 켭니다.
    private UnitRegionDetectionService(uint ownerProcessId, bool searchBehindOwner) =>
        (_currentProcessId, _searchBehindOwner) = (ownerProcessId, searchBehindOwner);

    // 현재 커서 아래의 후보만 반환하는 기존 호출 계약을 유지합니다.
    public UnitRegionCandidate? DetectAtCursor()
    {
        return DetectTargetAtCursor()?.Candidate;
    }

    // 지정한 화면 좌표에서 후보와 실제 대상 창 정보를 함께 탐지합니다.
    public UnitRegionSelectionResult? DetectTargetAtPoint(PointInt32 point)
    {
        return TryDetectWindow(point, GetVirtualScreenBounds());
    }

    // 현재 커서 좌표를 한 번 읽어 상세 선택 결과를 탐지합니다.
    internal UnitRegionSelectionResult? DetectTargetAtCursor()
    {
        return GetCursorPos(out var point)
            ? DetectTargetAtPoint(point)
            : null;
    }

    // 대상 창의 현재 후보 경계를 기존 DWM 및 Win32 대체 경로로 조회합니다.
    public static bool TryGetCurrentCandidateBounds(nint hwnd, out ScreenRect bounds)
    {
        return TryGetCandidateBounds(hwnd, GetVirtualScreenBounds(), out bounds);
    }

    // 작은 컨트롤의 부모 패널부터 확인하여 전체 창으로 불필요하게 전환하지 않습니다.
    private UnitRegionSelectionResult? TryDetectWindow(PointInt32 point, ScreenRect virtualScreenBounds)
    {
        var hwnd = WindowFromPoint(point);
        if (hwnd == nint.Zero)
        {
            return null;
        }

        var rootHwnd = GetAncestor(hwnd, GaRoot);
        if (rootHwnd == nint.Zero)
        {
            rootHwnd = hwnd;
        }

        if (_searchBehindOwner && TryGetWindowProcessId(rootHwnd, out var foregroundOwner) && foregroundOwner == _currentProcessId)
        {
            rootHwnd = FindWindowBehindOwner(rootHwnd, point, virtualScreenBounds);
            if (rootHwnd == nint.Zero) return null;
            hwnd = FindChildAtPoint(rootHwnd, point);
        }

        return SelectFromWindowHierarchy(hwnd, rootHwnd,
            window => GetParentWithinRoot(window, rootHwnd),
            (window, source) => TryCreateSelectionResult(window, rootHwnd, source, point, virtualScreenBounds));
    }

    // 선택 오버레이를 건드리지 않고 Windows Z순서에서 그 아래의 실제 창을 찾습니다.
    private nint FindWindowBehindOwner(nint overlay, PointInt32 point, ScreenRect screen)
    {
        const uint nextWindow = 2;
        var visited = new HashSet<nint> { overlay };
        for (var window = GetWindow(overlay, nextWindow); window != nint.Zero && visited.Count < 2048 && visited.Add(window); window = GetWindow(window, nextWindow))
        {
            if (!TryGetWindowProcessId(window, out var processId) || processId == _currentProcessId ||
                IsIconic(window) || IsUnselectableOverlay(window) ||
                !TryGetCandidateBounds(window, screen, out var bounds) || !Contains(bounds, point)) continue;
            return window;
        }
        return nint.Zero;
    }

    // 실제 루트 아래의 보이는 자식으로 내려가 원래 단위영역 계층 판단을 재사용합니다.
    private static nint FindChildAtPoint(nint root, PointInt32 point)
    {
        const uint skipInvisibleDisabledTransparent = 7;
        var visited = new HashSet<nint> { root };
        var current = root;
        while (visited.Count < 64)
        {
            var client = point;
            if (!ScreenToClient(current, ref client)) return current;
            var child = ChildWindowFromPointEx(current, client, skipInvisibleDisabledTransparent);
            if (child == nint.Zero || !visited.Add(child)) return current;
            current = child;
        }
        return current;
    }

    // 보이지 않는 DWM 창과 입력을 통과시키는 장식 오버레이는 후보에서 제외합니다.
    private static bool IsUnselectableOverlay(nint window)
    {
        const int extendedStyleIndex = -20;
        const int transparent = 0x20;
        const int cloakedAttribute = 14;
        return (GetWindowLong(window, extendedStyleIndex) & transparent) != 0 ||
            (GetWindowCloaked(window, cloakedAttribute, out var cloaked, sizeof(uint)) == 0 && cloaked != 0);
    }

    // 최소화된 창은 화면에서 가리킨 대상이 될 수 없습니다.
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    // 창의 입력 통과 속성을 읽습니다.
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    // 가상 데스크톱이나 숨겨진 셸 창의 DWM 상태를 읽습니다.
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int GetWindowCloaked(nint window, int attribute, out uint value, int size);

    // Z순서에서 지정한 창 바로 뒤에 있는 형제 창을 읽습니다.
    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    // 창별 클라이언트 좌표를 실제 루트 계층의 탐색에 사용합니다.
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(nint window, ref PointInt32 point);

    // 현재 창의 자식 가운데 지정한 지점에 있는 표시 가능한 항목을 읽습니다.
    [DllImport("user32.dll")]
    private static extern nint ChildWindowFromPointEx(nint window, PointInt32 point, uint flags);

    // 직접 창부터 가장 가까운 유효한 큰 부모를 선택하며 끊어진 계층은 기존 루트 대체로 처리합니다.
    internal static UnitRegionSelectionResult? SelectFromWindowHierarchy(nint window, nint root,
        Func<nint, nint> getParent, Func<nint, UnitRegionSource, UnitRegionSelectionResult?> createCandidate)
    {
        if (window == nint.Zero || root == nint.Zero) return null;
        var visited = new HashSet<nint>();
        UnitRegionSelectionResult? directTarget = null;
        for (var current = window; current != nint.Zero && visited.Add(current); current = getParent(current))
        {
            var candidate = createCandidate(current, current == window ? UnitRegionSource.Window : UnitRegionSource.Fallback);
            if (current == window) directTarget = candidate;
            if (candidate is not null && IsLargeEnoughHwndCandidate(candidate.Candidate.Bounds)) return candidate;
            if (current == root) return candidate ?? directTarget;
        }
        return createCandidate(root, UnitRegionSource.Fallback) ?? directTarget;
    }

    // 부모 관계가 바뀌어도 최초 루트 바깥이나 소유 창으로 탐색하지 않습니다.
    private static nint GetParentWithinRoot(nint window, nint root)
    {
        var parent = GetAncestor(window, GaParent);
        return parent != nint.Zero && GetAncestor(parent, GaRoot) == root ? parent : nint.Zero;
    }

    // 최종 후보 경계를 제공한 창과 루트 창의 식별 정보를 분리해 결과를 만듭니다.
    private UnitRegionSelectionResult? TryCreateSelectionResult(
        nint hwnd,
        nint rootHwnd,
        UnitRegionSource source,
        PointInt32 inputPoint,
        ScreenRect virtualScreenBounds)
    {
        if (!TryGetWindowProcessId(hwnd, out var windowProcessId)
            || !TryGetWindowProcessId(rootHwnd, out var rootProcessId)
            || windowProcessId == _currentProcessId
            || rootProcessId == _currentProcessId
            || !TryGetCandidateBounds(hwnd, virtualScreenBounds, out var bounds))
        {
            return null;
        }

        if (!UnitRegionCandidate.TryCreate(
            bounds,
            source,
            GetWindowTitle(hwnd),
            virtualScreenBounds,
            out var candidate)
            || candidate is null
            || !Contains(candidate.Bounds, inputPoint))
        {
            return null;
        }

        return new UnitRegionSelectionResult(
            candidate,
            hwnd,
            rootHwnd,
            windowProcessId,
            rootProcessId,
            inputPoint);
    }

    // 후보 창의 표시 경계를 가상 화면으로 잘라 선택에 사용할 수 있는지 확인합니다.
    private static bool TryGetCandidateBounds(
        nint hwnd,
        ScreenRect virtualScreenBounds,
        out ScreenRect bounds)
    {
        if (hwnd == nint.Zero
            || !IsWindowVisible(hwnd)
            || !IsWindowEnabled(hwnd)
            || !TryGetVisibleWindowBounds(hwnd, out var visibleBounds))
        {
            bounds = default;
            return false;
        }

        var clippedBounds = visibleBounds.ClipTo(virtualScreenBounds);
        if (clippedBounds.Width < 2 || clippedBounds.Height < 2)
        {
            bounds = default;
            return false;
        }

        bounds = clippedBounds;
        return true;
    }

    // 직접 HWND 후보가 작은 컨트롤인지 판정합니다.
    private static bool IsLargeEnoughHwndCandidate(ScreenRect bounds)
    {
        return bounds.Width >= MinimumHwndCandidateWidth
            && bounds.Height >= MinimumHwndCandidateHeight;
    }

    // 좌표가 후보 사각형의 오른쪽과 아래쪽 경계를 제외한 내부에 있는지 확인합니다.
    private static bool Contains(ScreenRect bounds, PointInt32 point)
    {
        var right = (long)bounds.X + bounds.Width;
        var bottom = (long)bounds.Y + bounds.Height;
        return point.X >= bounds.X
            && point.Y >= bounds.Y
            && point.X < right
            && point.Y < bottom;
    }

    // HWND의 프로세스 ID를 Win32 반환값까지 확인해 읽습니다.
    private static bool TryGetWindowProcessId(nint hwnd, out uint processId)
    {
        processId = 0;
        return hwnd != nint.Zero
            && GetWindowThreadProcessId(hwnd, out processId) != 0
            && processId != 0;
    }

    // DWM 표시 경계를 우선하고 실패하면 GetWindowRect 경계를 사용합니다.
    private static bool TryGetVisibleWindowBounds(nint hwnd, out ScreenRect bounds)
    {
        if (DwmGetWindowAttribute(
                hwnd,
                DwmWindowAttributeExtendedFrameBounds,
                out var extendedFrameBounds,
                Marshal.SizeOf<NativeRect>()) == 0
            && extendedFrameBounds.Width > 0
            && extendedFrameBounds.Height > 0)
        {
            bounds = extendedFrameBounds.ToScreenRect();
            return true;
        }

        if (GetWindowRect(hwnd, out var windowRect)
            && windowRect.Width > 0
            && windowRect.Height > 0)
        {
            bounds = windowRect.ToScreenRect();
            return true;
        }

        bounds = default;
        return false;
    }

    // 창 제목이 있으면 유니코드 문자열로 읽습니다.
    private static string? GetWindowTitle(nint hwnd)
    {
        var length = GetWindowTextLength(hwnd);
        if (length <= 0)
        {
            return null;
        }

        var buffer = new char[length + 1];
        var copied = GetWindowText(hwnd, buffer, buffer.Length);
        return copied <= 0 ? null : new string(buffer, 0, copied);
    }

    // 현재 가상 화면의 실제 화면 좌표 경계를 반환합니다.
    private static ScreenRect GetVirtualScreenBounds()
    {
        return new ScreenRect(
            GetSystemMetrics(SmXVirtualScreen),
            GetSystemMetrics(SmYVirtualScreen),
            GetSystemMetrics(SmCxVirtualScreen),
            GetSystemMetrics(SmCyVirtualScreen));
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out PointInt32 point);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(PointInt32 point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW", SetLastError = true)]
    private static extern int GetWindowTextLength(nint hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", SetLastError = true)]
    private static extern int GetWindowText(nint hwnd, [Out] char[] text, int maxCount);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmGetWindowAttribute(
        nint hwnd,
        int attribute,
        out NativeRect rect,
        int attributeSize);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeRect
    {
        public readonly int Left;
        public readonly int Top;
        public readonly int Right;
        public readonly int Bottom;

        public int Width => Right - Left;

        public int Height => Bottom - Top;

        // 네이티브 RECT를 공용 화면 사각형으로 변환합니다.
        public ScreenRect ToScreenRect()
        {
            return new ScreenRect(Left, Top, Width, Height);
        }
    }
}
