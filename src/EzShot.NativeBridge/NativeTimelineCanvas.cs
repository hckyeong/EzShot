using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeCanvasEffect
{
    public readonly NativeRect Bounds;
    public readonly double FontSize, StrokeWidth, Strength;
    // 전체 캔버스 변환에 필요한 효과 영역과 스타일 길이만 전달합니다.
    public NativeCanvasEffect(NativeRect bounds, double fontSize, double strokeWidth, double strength) =>
        (Bounds, FontSize, StrokeWidth, Strength) = (bounds, fontSize, strokeWidth, strength);
}
public sealed record NativeCanvasResizeResult(NativeRect[] Placements, NativeCanvasEffect[] Effects);

public static unsafe partial class NativeTimelineCanvas
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        internal NativeTimelineRange Placements, Effects, Referenced;
        internal NativeRect Bounds;
        internal int Width, Height;
    }
    // 한 번의 네이티브 계산에서 배치와 효과 스타일 변환을 함께 받습니다.
    public static NativeCanvasResizeResult Resize(ReadOnlySpan<NativePlacementItem> placements, ReadOnlySpan<NativeCanvasEffect> effects,
        ReadOnlySpan<Guid> referenced, NativeRect bounds, int width, int height)
    {
        NativeBackend.EnsureCompatible(); var result = new NativeRect[placements.Length]; var resultEffects = new NativeCanvasEffect[effects.Length];
        fixed (NativePlacementItem* p = placements)
        fixed (NativeCanvasEffect* e = effects)
        fixed (Guid* r = referenced)
        fixed (NativeRect* output = result)
        fixed (NativeCanvasEffect* outputEffects = resultEffects)
        {
            var input = new Input { Placements = new(p, placements.Length), Effects = new(e, effects.Length), Referenced = new(r, referenced.Length), Bounds = bounds, Width = width, Height = height };
            NativeBackend.Check(ResizeNative(in input, output, outputEffects));
        }
        return new(result, resultEffects);
    }
    // 기존 연산 순서로 계산된 좌표와 스타일 결과를 전달받습니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_canvas_resize")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ResizeNative(in Input input, NativeRect* placements, NativeCanvasEffect* effects);
}
