using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeCrop
{
    public readonly double Left, Top, Right, Bottom;
    // 정규화된 자르기 경계를 동일한 순서로 전달합니다.
    public NativeCrop(double left, double top, double right, double bottom) => (Left, Top, Right, Bottom) = (left, top, right, bottom);
}

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeSpatialPlacement
{
    private readonly Guid _id;
    private readonly NativeRect _bounds;
    private readonly NativeCrop _crop;
    private readonly uint _cropped, _reserved;
    // 캔버스 계산에 필요한 식별자·좌표·자르기 상태만 전달합니다.
    public NativeSpatialPlacement(Guid id, NativeRect bounds, NativeCrop crop, bool cropped)
        => (_id, _bounds, _crop, _cropped, _reserved) = (id, bounds, crop, cropped ? 1u : 0u, 0);
}

public static unsafe partial class NativePlacementGeometry
{
    private const string Library = "ezshot_native";

    // 기존 입력 검증의 한국어 오류를 유지하며 네이티브 오류를 변환합니다.
    internal static void Check(int status)
    {
        var message = status switch
        {
            10 => "영상 자르기 영역이 유효하지 않습니다.",
            11 => "영상 자르기 배율이 표현 가능한 범위를 벗어납니다.",
            12 => "화면 배치가 유효하지 않습니다.",
            13 => "캔버스 크기가 표현 가능한 범위를 벗어납니다.",
            14 => "해상도는 2~8192픽셀 범위의 숫자로 입력하세요.",
            15 => "캔버스 비율이 유효하지 않습니다.",
            16 => "지원하지 않는 해상도 프리셋입니다.",
            17 => "원본 크기가 유효하지 않습니다.",
            _ => null
        };
        if (message is not null) throw new ArgumentException(message);
        NativeBackend.Check(status);
    }

    // 자르기 영역의 유효성 판단을 Rust에 전달합니다.
    public static void ValidateCrop(NativeCrop crop) { NativeBackend.EnsureCompatible(); Check(ValidateNative(crop)); }

    // 자르기 전 원본 전체 좌표를 조회합니다.
    public static NativeRect FullBounds(NativeRect visible, NativeCrop crop)
    {
        NativeBackend.EnsureCompatible(); Check(FullNative(visible, crop, out var result)); return result;
    }

    // 원본 안으로 제한된 사각형과 자르기 비율을 함께 받습니다.
    public static (NativeRect Bounds, NativeCrop Crop) CropBounds(NativeRect original, NativeCrop crop, NativeRect rectangle)
    {
        NativeBackend.EnsureCompatible(); Check(CropNative(original, crop, rectangle, out var result, out var resultCrop));
        return (result, resultCrop);
    }

    // 전체 배치와 실제 참조 목록을 한 번 고정하여 캔버스 계산을 요청합니다.
    public static NativeRect CanvasBounds(ReadOnlySpan<NativeSpatialPlacement> placements, ReadOnlySpan<Guid> referenced, NativeRect fallback)
    {
        NativeBackend.EnsureCompatible();
        fixed (NativeSpatialPlacement* input = placements)
        fixed (Guid* ids = referenced)
        {
            Check(CanvasNative(input, (nuint)placements.Length, ids, (nuint)referenced.Length, fallback, out var result));
            return result;
        }
    }

    // 원본 비율과 배치 옵션에 따른 실제 영상 좌표를 조회합니다.
    public static NativeRect ContentBounds(NativeRect placement, NativeCrop crop, bool stretch, int width, int height)
    {
        NativeBackend.EnsureCompatible(); Check(ContentNative(placement, crop, stretch ? 1u : 0u, width, height, out var result));
        return result;
    }

    // 해상도 입력·비율 고정·프리셋 결과를 값 형식으로 반환합니다.
    public static (int Width, int Height) Resolution(uint mode, double first, double second = 0, int option = 0)
    {
        NativeBackend.EnsureCompatible(); Check(ResolutionNative(mode, first, second, option, out var width, out var height));
        return (width, height);
    }

    // 정규화된 원본 영역을 검증합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_crop_validate")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ValidateNative(NativeCrop crop);
    // 자르기 배율을 역산합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_crop_full")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int FullNative(NativeRect visible, NativeCrop crop, out NativeRect output);
    // 요청 경계를 원본에 맞게 제한합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_crop_bounds")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CropNative(NativeRect original, NativeCrop crop, NativeRect rectangle, out NativeRect output, out NativeCrop outputCrop);
    // 참조 배치 합집합을 출력 캔버스로 변환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_canvas_bounds")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CanvasNative(NativeSpatialPlacement* placements, nuint count, Guid* references, nuint referenceCount,
        NativeRect fallback, out NativeRect output);
    // 영상 표시 영역을 중앙 정렬합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_content_bounds")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ContentNative(NativeRect placement, NativeCrop crop, uint stretch, int width, int height, out NativeRect output);
    // 수동 해상도 규칙을 적용합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_canvas_resolution")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ResolutionNative(uint mode, double first, double second, int option, out int width, out int height);
}
