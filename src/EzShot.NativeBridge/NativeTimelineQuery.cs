using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeTimelineQueryItem
{
    private readonly Guid _track;
    private readonly NativeTimelineClip _time;
    private readonly uint _visible, _isNull;
    // 영상 또는 효과의 표시 조건과 원래 널 상태를 값으로 전달합니다.
    public NativeTimelineQueryItem(Guid track, NativeTimelineClip time, bool visible = true, bool isNull = false) =>
        (_track, _time, _visible, _isNull) = (track, time, visible ? 1u : 0u, isNull ? 1u : 0u);
}
[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeTimelineQueryTrack
{
    private readonly Guid _id;
    private readonly uint _visible, _isNull;
    // 효과 트랙의 첫 일치 항목과 표시 여부를 네이티브 조회에서 판단하게 합니다.
    public NativeTimelineQueryTrack(Guid id, bool visible, bool isNull = false) =>
        (_id, _visible, _isNull) = (id, visible ? 1u : 0u, isNull ? 1u : 0u);
}

public static unsafe partial class NativeTimelineQuery
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        internal NativeTimelineQueryItem* Items; internal nuint Count;
        internal Guid* Layers; internal nuint LayerCount;
        internal NativeTimelineQueryTrack* Tracks; internal nuint TrackCount;
        internal double Speed; internal long Position;
        internal int Numerator, Denominator; internal uint Effects, Reserved;
    }
    private sealed class Batch : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal readonly int Count;
        // 배열 크기 변환에 실패해도 생성된 결과 핸들을 반환합니다.
        internal Batch(in Input input) : base(true)
        {
            var status = CreateNative(in input, out var pointer, out var count);
            if (status == 9) throw new NullReferenceException();
            if (status == 30) throw new ArgumentOutOfRangeException("numerator", "프레임률은 양수여야 합니다.");
            NativeTimelineTime.Check(status);
            SetHandle(pointer);
            try { Count = checked((int)count); } catch { Dispose(); throw; }
        }
        // 호출 동안만 유지한 조회 결과를 해제합니다.
        protected override bool ReleaseHandle() => DestroyNative(handle) == 0;
    }
    // 활성 영상·효과 판정을 한 번 계산하고 원본 인덱스만 반환합니다.
    public static nuint[] Active(ReadOnlySpan<NativeTimelineQueryItem> items, ReadOnlySpan<Guid> layers,
        ReadOnlySpan<NativeTimelineQueryTrack> tracks, double speed, long position, int numerator, int denominator, bool effects)
    {
        NativeBackend.EnsureCompatible();
        fixed (NativeTimelineQueryItem* data = items)
        fixed (Guid* order = layers)
        fixed (NativeTimelineQueryTrack* trackData = tracks)
        {
            var input = new Input { Items = data, Count = (nuint)items.Length, Layers = order, LayerCount = (nuint)layers.Length,
                Tracks = trackData, TrackCount = (nuint)tracks.Length, Speed = speed, Position = position,
                Numerator = numerator, Denominator = denominator, Effects = effects ? 1u : 0u };
            using var batch = new Batch(in input);
            var result = new nuint[batch.Count];
            fixed (nuint* output = result) NativeBackend.Check(CopyNative(batch, output, (nuint)result.Length));
            return result;
        }
    }
    // 활성 항목 조회 결과를 생성합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_query")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(in Input input, out nint pointer, out nuint count);
    // 인덱스를 정확한 길이의 관리 배열에 받습니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_query_copy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CopyNative(Batch batch, nuint* output, nuint count);
    // 네이티브 임시 결과의 소유권을 반환합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_query_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint pointer);
}
