using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public struct NativeSnapGuide { public double Position, Start, End; }
[StructLayout(LayoutKind.Sequential)]
public struct NativeSnapResult
{
    public NativeRect Bounds;
    public NativeSnapGuide Vertical, Horizontal;
    public uint Flags;
    private uint _reserved;
}

public sealed unsafe partial class NativePlacementSnap : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "ezshot_native";
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        internal Guid Selected;
        internal NativePlacementItem* Placements; internal nuint Count;
        internal Guid* Active; internal nuint ActiveCount;
        internal Guid* Excluded; internal nuint ExcludedCount;
        internal NativeRect Canvas;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Request
    {
        internal uint Mode, Reserved;
        internal Guid OriginalId, PlacementId;
        internal NativeRect Original, Placement;
        internal double Zoom;
        internal int Handle;
        internal uint Flags;
    }

    // 호출 동안 고정한 장면 정보를 독립 스냅 세션으로 복사합니다.
    public NativePlacementSnap(Guid selected, ReadOnlySpan<NativePlacementItem> placements, ReadOnlySpan<Guid> active,
        ReadOnlySpan<Guid> excluded, NativeRect canvas) : base(true)
    {
        NativeBackend.EnsureCompatible();
        fixed (NativePlacementItem* items = placements)
        fixed (Guid* activeIds = active)
        fixed (Guid* excludedIds = excluded)
        {
            var input = new Input { Selected = selected, Placements = items, Count = (nuint)placements.Length,
                Active = activeIds, ActiveCount = (nuint)active.Length, Excluded = excludedIds, ExcludedCount = (nuint)excluded.Length, Canvas = canvas };
            NativeBackend.Check(CreateNative(in input, out var pointer)); SetHandle(pointer);
        }
    }
    // 이동 중의 축별 정렬과 임시 해제를 네이티브 상태에 반영합니다.
    public NativeSnapResult Move(Guid id, NativeRect placement, double zoom, bool horizontal, bool vertical, bool bypass)
    {
        var request = new Request { PlacementId = id, Placement = placement, Zoom = zoom,
            Flags = (horizontal ? 1u : 0u) | (vertical ? 2u : 0u) | (bypass ? 4u : 0u) };
        NativeBackend.Check(UpdateNative(this, in request, out var result)); return result;
    }
    // 원본 고정점·비율과 현재 사각형을 사용해 움직이는 변을 정렬합니다.
    public NativeSnapResult Resize(Guid originalId, NativeRect original, Guid id, NativeRect placement, int handle,
        double zoom, bool preserve, bool shift, bool centered, bool bypass)
    {
        var request = new Request { Mode = 1, OriginalId = originalId, Original = original, PlacementId = id,
            Placement = placement, Handle = handle, Zoom = zoom, Flags = (bypass ? 4u : 0u) | (preserve ? 8u : 0u)
                | (shift ? 16u : 0u) | (centered ? 32u : 0u) };
        NativeBackend.Check(UpdateNative(this, in request, out var result)); return result;
    }
    // 진행 중 호출의 참조가 모두 반환된 뒤 목표 배열과 정렬 상태를 해제합니다.
    protected override bool ReleaseHandle() => DestroyNative(handle) == 0;
    // 드래그별 스냅 상태를 생성합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_placement_snap_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(in Input input, out nint handle);
    // 드래그별 상태의 소유권을 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_placement_snap_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint handle);
    // 호출 동안 핸들을 고정하여 상태와 표시 결과를 함께 갱신합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_placement_snap_update")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int UpdateNative(NativePlacementSnap handle, in Request request, out NativeSnapResult result);
}
