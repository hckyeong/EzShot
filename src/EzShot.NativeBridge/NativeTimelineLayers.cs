using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

public static unsafe partial class NativeTimelineLayers
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { internal NativeTimelineRange Order, OldVideo, OldEffects, Video, Effects; }
    // 기존 레이어 편집의 예외 종류와 매개변수 이름을 보존합니다.
    private static void Check(int status)
    {
        switch (status)
        {
            case 74: throw new InvalidOperationException("Queue empty.");
            case 75: throw new ArgumentException("레이어 트랙을 찾을 수 없습니다.", "trackId");
            case 76: throw new ArgumentOutOfRangeException("index");
            default: NativeBackend.Check(status); break;
        }
    }
    // 신규·삭제·종류별 순서를 네이티브 공통 레이어 결과로 받습니다.
    public static Guid[] Synchronize(ReadOnlySpan<Guid> order, ReadOnlySpan<Guid> oldVideo, ReadOnlySpan<Guid> oldEffects,
        ReadOnlySpan<Guid> video, ReadOnlySpan<Guid> effects)
    {
        NativeBackend.EnsureCompatible(); var result = new Guid[checked(order.Length + video.Length + effects.Length)];
        fixed (Guid* o = order)
        fixed (Guid* ov = oldVideo)
        fixed (Guid* oe = oldEffects)
        fixed (Guid* v = video)
        fixed (Guid* e = effects)
        fixed (Guid* output = result)
        {
            var input = new Input { Order = new(o, order.Length), OldVideo = new(ov, oldVideo.Length), OldEffects = new(oe, oldEffects.Length),
                Video = new(v, video.Length), Effects = new(e, effects.Length) };
            Check(SynchronizeNative(in input, output, (nuint)result.Length, out var count));
            Array.Resize(ref result, checked((int)count));
        }
        return result;
    }
    // 선택 행을 최종 인덱스로 이동한 공통 순서를 반환합니다.
    public static Guid[] Reorder(ReadOnlySpan<Guid> order, Guid id, int index)
    {
        NativeBackend.EnsureCompatible(); var result = new Guid[order.Length];
        fixed (Guid* input = order)
        fixed (Guid* output = result) Check(ReorderNative(new(input, order.Length), in id, index, output));
        return result;
    }
    // 혼합 레이어의 동기화 결과를 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_layers_sync")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int SynchronizeNative(in Input input, Guid* output, nuint capacity, out nuint count);
    // 한 행의 순서 변경을 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_layer_reorder")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ReorderNative(NativeTimelineRange input, in Guid id, int index, Guid* output);
}
