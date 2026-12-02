using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeFrameCacheIdentity
{
    public readonly Guid Project;
    private readonly int _width, _height, _numerator, _denominator, _divisor;
    private readonly uint _reserved;
    // 기존 키의 프로젝트와 화질 값을 손실 없이 전달합니다.
    public NativeFrameCacheIdentity(Guid project, int width, int height, int numerator, int denominator, int divisor)
        => (Project, _width, _height, _numerator, _denominator, _divisor, _reserved) = (project, width, height, numerator, denominator, divisor, 0);
}

public readonly record struct NativeFrameCacheKey(NativeFrameCacheIdentity Identity, long Frame, string Token);
public sealed record NativeFrameCacheSegment(long Start, long End, string Token, IReadOnlyList<Guid> Sources);
public sealed record NativeFrameCachePlan(NativeFrameCacheIdentity Identity, long Total, IReadOnlyList<NativeFrameCacheSegment> Segments);

[StructLayout(LayoutKind.Sequential)]
public struct NativeFrameCacheStats
{
    public long Revision, Hits, Misses, Leases, Count, Pages;
    public uint Capacity, Closed;
}

[StructLayout(LayoutKind.Sequential)]
public struct NativeFrameCacheResult
{
    public NativeFrameCacheStats Stats;
    public ulong Entry, Buffer;
    public long Value;
    public uint Flags, Reserved;
}

[StructLayout(LayoutKind.Sequential)]
public struct NativeFrameCacheEvent
{
    public ulong Buffer;
    public long Frame;
    public uint Kind, Reserved;
}

// 키·유효성·보관 순서·임대·풀 정책을 소유하는 Rust 카탈로그의 연결 계층입니다.
public sealed unsafe partial class NativeFrameCache : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "ezshot_native";
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInput { internal NativeFrameCacheIdentity Identity; internal long Frame; internal char* Token; internal nuint Length; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SegmentInput { internal long Start, End; internal char* Token; internal nuint Length, SourceStart, SourceCount; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PlanInput
    {
        internal NativeFrameCacheIdentity Identity;
        internal long Total;
        internal SegmentInput* Segments;
        internal nuint Count;
        internal Guid* Sources;
        internal nuint SourceCount;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Command { internal uint Kind, Flags; internal long A, B, C, D; }

    // 픽셀을 복사하지 않는 빈 캐시 카탈로그를 생성합니다.
    public NativeFrameCache() : base(true)
    {
        NativeBackend.EnsureCompatible(); NativeBackend.Check(CreateNative(out var pointer)); SetHandle(pointer);
    }
    // 모든 호출이 끝난 카탈로그의 메타데이터를 반환합니다.
    protected override bool ReleaseHandle() => DestroyNative(handle) == 0;

    // 문자열과 식별자 배열은 계획을 복사하는 동기 호출 동안만 고정합니다.
    public NativeFrameCacheResult ApplyPlan(NativeFrameCachePlan plan)
    {
        var segments = new SegmentInput[plan.Segments.Count];
        var pins = new GCHandle[segments.Length];
        var sources = new Guid[checked(plan.Segments.Sum(segment => segment.Sources.Count))];
        try
        {
            var offset = 0;
            for (var index = 0; index < segments.Length; index++)
            {
                var segment = plan.Segments[index];
                pins[index] = GCHandle.Alloc(segment.Token, GCHandleType.Pinned);
                segments[index] = new() { Start = segment.Start, End = segment.End,
                    Token = (char*)pins[index].AddrOfPinnedObject(), Length = (nuint)segment.Token.Length,
                    SourceStart = (nuint)offset, SourceCount = (nuint)segment.Sources.Count };
                foreach (var source in segment.Sources) sources[offset++] = source;
            }
            fixed (SegmentInput* segmentPointer = segments)
            fixed (Guid* sourcePointer = sources)
            {
                var input = new PlanInput { Identity = plan.Identity, Total = plan.Total, Segments = segmentPointer,
                    Count = (nuint)segments.Length, Sources = sourcePointer, SourceCount = (nuint)sources.Length };
                NativeBackend.Check(PlanNative(this, in input, out var result)); return result;
            }
        }
        finally { foreach (var pin in pins) if (pin.IsAllocated) pin.Free(); }
    }

    // 작은 제어 값과 선택적인 키를 Rust 상태 전이로 전달합니다.
    public NativeFrameCacheResult Execute(uint kind, long a = 0, long b = 0, long c = 0, long d = 0,
        uint flags = 0, NativeFrameCacheKey? key = null)
    {
        var command = new Command { Kind = kind, Flags = flags, A = a, B = b, C = c, D = d };
        var value = key.GetValueOrDefault();
        fixed (char* token = value.Token)
        {
            var input = new KeyInput { Identity = value.Identity, Frame = value.Frame, Token = token, Length = (nuint)(value.Token?.Length ?? 0) };
            NativeBackend.Check(CommandNative(this, in command, key.HasValue ? &input : null, out var result));
            return result;
        }
    }

    // 반환 이벤트를 호출자 버퍼에 묶어서 복사하고 픽셀 메모리는 건드리지 않습니다.
    public int Drain(Span<NativeFrameCacheEvent> events)
    {
        fixed (NativeFrameCacheEvent* pointer = events)
        {
            NativeBackend.Check(DrainNative(this, pointer, (nuint)events.Length, out var written));
            return checked((int)written);
        }
    }

    // 새 카탈로그의 불투명 소유 핸들을 받습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_cache_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(out nint output);
    // 최종 카탈로그 소유권을 해제합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_cache_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint handle);
    // 불변 계획을 독립 네이티브 구간 목록으로 전달합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_cache_plan")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PlanNative(NativeFrameCache handle, in PlanInput input, out NativeFrameCacheResult output);
    // 호출 중 핸들을 고정한 채 캐시 상태를 조회하거나 변경합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_cache_command")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CommandNative(NativeFrameCache handle, in Command command, KeyInput* key, out NativeFrameCacheResult output);
    // 네이티브 잠금을 반환한 뒤 처리할 해제·표시 이벤트를 가져옵니다.
    [LibraryImport(Library, EntryPoint = "ezshot_cache_drain")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DrainNative(NativeFrameCache handle, NativeFrameCacheEvent* events, nuint capacity, out nuint written);
}
