using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

public sealed record NativePreviewPlanEntry(Guid Track, Guid Source, long StartTicks, long EndTicks, bool Effect, string Descriptor);

// 구간·레이어·키와 원본 목록을 만드는 불변 Rust 계획의 연결 계층입니다.
public sealed unsafe partial class NativePreviewPlan : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "ezshot_native";
    [StructLayout(LayoutKind.Sequential)]
    private struct Text { internal char* Pointer; internal nuint Length; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Entry { internal Guid Track, Source; internal long Start, End; internal uint Effect, Reserved; internal Text Descriptor; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        internal NativeFrameCacheIdentity Identity;
        internal long Duration;
        internal Text Global;
        internal Entry* Entries; internal nuint Count;
        internal Guid* Layers; internal nuint LayerCount;
        internal long* EffectEnds; internal nuint EffectCount;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Metadata { internal long Total; internal nuint Count; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SegmentInfo { internal long Start, End; internal nuint TokenLength, SourceCount; }
    public long TotalFrames { get; }
    public IReadOnlyList<NativeFrameCacheSegment> Segments { get; }

    // 작은 입력 문자열은 생성 호출 동안만 고정하며 계획은 Rust가 독립적으로 소유합니다.
    public NativePreviewPlan(NativeFrameCacheIdentity identity, long durationTicks, string global,
        IReadOnlyList<NativePreviewPlanEntry> entries, Guid[] layers, long[] effectEnds) : base(true)
    {
        NativeBackend.EnsureCompatible();
        var inputs = new Entry[entries.Count];
        var pins = new GCHandle[entries.Count];
        try
        {
            for (var index = 0; index < entries.Count; index++)
            {
                var entry = entries[index];
                pins[index] = GCHandle.Alloc(entry.Descriptor, GCHandleType.Pinned);
                inputs[index] = new() { Track = entry.Track, Source = entry.Source, Start = entry.StartTicks, End = entry.EndTicks,
                    Effect = entry.Effect ? 1u : 0u, Descriptor = new() { Pointer = (char*)pins[index].AddrOfPinnedObject(), Length = (nuint)entry.Descriptor.Length } };
            }
            fixed (Entry* entryPointer = inputs)
            fixed (Guid* layerPointer = layers)
            fixed (long* effectPointer = effectEnds)
            fixed (char* globalPointer = global)
            {
                var input = new Input { Identity = identity, Duration = durationTicks,
                    Global = new() { Pointer = globalPointer, Length = (nuint)global.Length },
                    Entries = entryPointer, Count = (nuint)inputs.Length, Layers = layerPointer, LayerCount = (nuint)layers.Length,
                    EffectEnds = effectPointer, EffectCount = (nuint)effectEnds.Length };
                var status = CreateNative(in input, out var pointer, out var metadata);
                if (status == 6) throw new OverflowException("렌더 구간이 표현 가능한 시간 범위를 벗어납니다.");
                NativeBackend.Check(status);
                SetHandle(pointer);
                TotalFrames = metadata.Total;
                var segments = new NativeFrameCacheSegment[checked((int)metadata.Count)];
                for (var index = 0; index < segments.Length; index++) segments[index] = ReadSegment(index);
                Segments = Array.AsReadOnly(segments);
            }
        }
        catch { Dispose(); throw; }
        finally { foreach (var pin in pins) if (pin.IsAllocated) pin.Free(); }
    }

    // 호스트 API에 필요한 문자열과 원본 식별자는 생성 시 한 번만 복사합니다.
    private NativeFrameCacheSegment ReadSegment(int index)
    {
        NativeBackend.Check(SegmentNative(this, (nuint)index, 0, out var info, null, 0, null, 0));
        var sources = new Guid[checked((int)info.SourceCount)];
        var token = string.Create(checked((int)info.TokenLength), (owner: this, index, sources), static (text, state) =>
        {
            fixed (char* output = text)
            fixed (Guid* ids = state.sources)
                NativeBackend.Check(SegmentNative(state.owner, (nuint)state.index, 1, out _, output, (nuint)text.Length, ids, (nuint)state.sources.Length));
        });
        return new(info.Start, info.End, token, Array.AsReadOnly(sources));
    }

    // 전체 구간과 내용 비교는 불변 네이티브 계획끼리 수행합니다.
    public bool HasSamePixels(NativePreviewPlan other)
    {
        NativeBackend.Check(EqualNative(this, other, out var equal)); return equal != 0;
    }

    // 매 프레임 조회는 문자열 생성 없이 구간 번호만 반환합니다.
    public int SegmentIndex(long frame)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frame);
        if (frame >= TotalFrames) throw new ArgumentOutOfRangeException(nameof(frame));
        NativeBackend.Check(IndexNative(this, frame, out var index)); return checked((int)index);
    }

    // 계획의 마지막 참조가 끝나면 네이티브 구간·문자열을 반환합니다.
    protected override bool ReleaseHandle() => DestroyNative(handle) == 0;
    // 호출 동안 고정된 구간 서술자를 불변 계획으로 변환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_plan_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(in Input input, out nint pointer, out Metadata metadata);
    // 불변 계획 소유권을 최종 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_plan_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint handle);
    // 필요한 버퍼 길이 조회와 호출자 버퍼로의 사본 전달을 구분합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_plan_segment")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int SegmentNative(NativePreviewPlan handle, nuint index, uint copy, out SegmentInfo info,
        char* token, nuint tokenCapacity, Guid* sources, nuint sourceCapacity);
    // 양쪽 계획을 호출 동안 고정하여 전체 내용을 비교합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_plan_equal")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int EqualNative(NativePreviewPlan left, NativePreviewPlan right, out uint equal);
    // 현재 프레임의 구간을 이진 검색합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_preview_plan_index")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int IndexNative(NativePreviewPlan handle, long frame, out nuint index);
}
