using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativePlacementItem
{
    public readonly Guid Id;
    public readonly NativeRect Bounds;
    // 객체 식별자와 좌표만 호출 동안 전달합니다.
    public NativePlacementItem(Guid id, NativeRect bounds) => (Id, Bounds) = (id, bounds);
}

[StructLayout(LayoutKind.Sequential)]
public struct NativeGroupResult { public nuint Index; public NativeRect Bounds; }

public static unsafe partial class NativePlacementGroup
{
    private const string Library = "ezshot_native";
    // 영상·효과의 원시 이동과 Shift 축 고정을 네이티브에서 계산합니다.
    public static NativeRect Move(NativeRect original, double dx, double dy, bool shift)
    {
        NativeBackend.EnsureCompatible(); NativeBackend.Check(MoveNative(original, dx, dy, shift ? 1u : 0u, out var result)); return result;
    }
    // 선택 묶음의 합집합 좌표를 계산합니다.
    public static NativeRect Bounds(ReadOnlySpan<NativePlacementItem> items)
    {
        NativeBackend.EnsureCompatible();
        fixed (NativePlacementItem* input = items)
        { NativeBackend.Check(BoundsNative(input, (nuint)items.Length, out var result)); return result; }
    }
    // 자식 최소 크기와 손잡이 고정점에 맞는 묶음 좌표를 조회합니다.
    public static NativeRect Constrain(ReadOnlySpan<NativePlacementItem> items, NativeRect original, NativeRect target,
        int handle, bool preserve, bool shift, bool centered)
    {
        NativeBackend.EnsureCompatible();
        fixed (NativePlacementItem* input = items)
        {
            NativeBackend.Check(ConstrainNative(input, (nuint)items.Length, original, target, handle,
                preserve ? 1u : 0u, shift ? 1u : 0u, centered ? 1u : 0u, out var result));
            return result;
        }
    }
    // 중복을 제거한 변형 결과와 원본 인덱스를 한 번에 받습니다.
    public static NativeGroupResult[] Apply(ReadOnlySpan<NativePlacementItem> items, NativeRect original, NativeRect target, bool resize)
    {
        NativeBackend.EnsureCompatible();
        var results = new NativeGroupResult[items.Length];
        nuint count;
        fixed (NativePlacementItem* input = items)
        fixed (NativeGroupResult* output = results)
            NativeBackend.Check(ApplyNative(input, (nuint)items.Length, original, target, resize ? 1u : 0u,
                output, (nuint)results.Length, out count));
        if (count != (nuint)results.Length) Array.Resize(ref results, checked((int)count));
        return results;
    }
    // 손잡이 좌표를 네이티브 공통 계산에서 조회합니다.
    public static (double X, double Y) HandlePosition(NativeRect placement, int handle)
    {
        NativeBackend.EnsureCompatible(); NativeBackend.Check(HandleNative(placement, handle, out var x, out var y)); return (x, y);
    }
    // 고정점과 지정 크기를 사용한 좌표를 네이티브에서 받습니다.
    public static NativeRect WithSize(NativeRect original, int handle, double width, double height, bool centered)
    {
        NativeBackend.EnsureCompatible(); NativeBackend.Check(SizeNative(original, handle, width, height, centered ? 1u : 0u, out var result)); return result;
    }
    // 선택 묶음 경계를 조회합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_group_bounds")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int BoundsNative(NativePlacementItem* input, nuint count, out NativeRect output);
    // 묶음의 최소 크기 제한을 적용합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_group_constrain")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ConstrainNative(NativePlacementItem* input, nuint count, NativeRect original, NativeRect target,
        int handle, uint preserve, uint shift, uint centered, out NativeRect output);
    // 전체 묶음의 개별 결과를 출력 버퍼에 받습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_group_apply")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ApplyNative(NativePlacementItem* input, nuint count, NativeRect original, NativeRect target,
        uint resize, NativeGroupResult* output, nuint capacity, out nuint written);
    // 손잡이 표시 좌표를 조회합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_handle_position")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int HandleNative(NativeRect placement, int handle, out double x, out double y);
    // 반대 변 또는 중심을 보존한 크기를 적용합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_resize_with_size")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int SizeNative(NativeRect original, int handle, double width, double height, uint centered, out NativeRect output);
    // 크기를 유지한 몸통 이동을 적용합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_placement_move")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int MoveNative(NativeRect original, double dx, double dy, uint shift, out NativeRect output);
}
