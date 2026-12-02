using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

public enum NativeTimelineTimeKind : uint { Start, End, BaseDuration, Duration, SourceTime }

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeTimelineClip
{
    public readonly long Start, SourceIn, SourceOut;
    public readonly double Speed;
    // 클립 시간과 배속을 네이티브 계산에 값으로 전달합니다.
    public NativeTimelineClip(long start, long sourceIn, long sourceOut, double speed) =>
        (Start, SourceIn, SourceOut, Speed) = (start, sourceIn, sourceOut, speed);
}

public static unsafe partial class NativeTimelineTime
{
    private const string Library = "ezshot_native";
    [StructLayout(LayoutKind.Sequential)]
    private struct Bits
    {
        internal uint Low, Middle, High, Flags;
        // 소수 숫자·자릿수·부호를 연산 없이 C ABI 형식으로 옮깁니다.
        internal static Bits From(decimal value)
        {
            Span<int> bits = stackalloc int[4]; decimal.GetBits(value, bits);
            return new() { Low = unchecked((uint)bits[0]), Middle = unchecked((uint)bits[1]),
                High = unchecked((uint)bits[2]), Flags = unchecked((uint)bits[3]) };
        }
        // 네이티브 소수 값을 기존 직렬화 가능한 형식으로 복원합니다.
        internal readonly decimal ToDecimal() => new(unchecked((int)Low), unchecked((int)Middle), unchecked((int)High),
            (Flags & 0x80000000) != 0, (byte)((Flags >> 16) & 255));
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Value { internal long Ticks; internal double Speed; internal Bits Origin; }

    // 시간 API별 기존 오류 종류와 내부 원인을 보존합니다.
    internal static void Check(int status)
    {
        switch (status)
        {
            case 6: throw new OverflowException();
            case 7: throw new DivideByZeroException();
            case 20: throw new ArgumentException("배속은 유한한 양수여야 합니다.");
            case 21: throw new ArgumentException("배속 적용 길이가 표현 가능한 시간 범위를 벗어납니다.", new OverflowException());
            case 22: throw new ArgumentException("배속 적용 길이가 표현 가능한 시간 범위를 벗어납니다.", new DivideByZeroException());
            case 23: throw new ArgumentException("클립 배속이 유효하지 않습니다.");
            case 24: throw new ArgumentException("원본 시각이 표현 가능한 범위를 벗어납니다.", new OverflowException());
            case 25: throw new ArgumentException("원본 시작이 끝보다 뒤에 있습니다.");
            default: NativeBackend.Check(status); break;
        }
    }
    // 한 클립의 시작·끝·길이·원본 시각 계산을 전달합니다.
    public static long Calculate(NativeTimelineTimeKind kind, NativeTimelineClip clip, double speed = 1, long position = 0) =>
        Invoke((uint)kind, clip, speed, position).Ticks;
    // 연속 원본 위상을 기존 소수 표현으로 반환합니다.
    public static decimal SourceOrigin(NativeTimelineClip clip) => Invoke(5, clip, 1, 0).Origin.ToDecimal();
    // 개별·전체 배속의 유효한 곱을 반환합니다.
    public static double EffectiveSpeed(NativeTimelineClip clip, double speed) => Invoke(6, clip, speed, 0).Speed;
    // 공통 호출과 오류 처리를 한 곳에 둡니다.
    private static Value Invoke(uint kind, NativeTimelineClip clip, double speed, long position)
    {
        NativeBackend.EnsureCompatible(); Check(TimeNative(kind, clip, speed, position, out var value)); return value;
    }
    // 편집 명령의 소수 틱을 배속 적용 정수 시간으로 변환합니다.
    public static long OutputTime(decimal ticks, double speed)
    {
        NativeBackend.EnsureCompatible(); Check(OutputNative(Bits.From(ticks), speed, out var value)); return value;
    }
    // 전체 길이 집계를 한 번의 호출로 처리합니다.
    public static long Duration(ReadOnlySpan<NativeTimelineClip> clips, ReadOnlySpan<long> effectEnds, double speed, bool raw = false)
    {
        NativeBackend.EnsureCompatible();
        fixed (NativeTimelineClip* input = clips)
        fixed (long* ends = effectEnds)
        { Check(DurationNative(input, (nuint)clips.Length, ends, (nuint)effectEnds.Length, speed, raw ? 1u : 0u, out var value)); return value; }
    }
    // 개별 시간 계산의 값을 받습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_timeline_time")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int TimeNative(uint kind, NativeTimelineClip clip, double speed, long position, out Value value);
    // 소수 틱의 배속 적용 결과를 받습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_timeline_output")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int OutputNative(Bits ticks, double speed, out long value);
    // 클립·효과 배열의 전체 길이를 받습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_timeline_duration")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DurationNative(NativeTimelineClip* clips, nuint count, long* ends, nuint endCount, double speed, uint raw, out long value);
}
