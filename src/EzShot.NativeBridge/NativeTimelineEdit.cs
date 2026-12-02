using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeTimelineSettings
{
    private readonly double _speed;
    private readonly int _numerator, _denominator;
    // 시간 편집에 필요한 설정만 값으로 전달합니다.
    public NativeTimelineSettings(double speed, int numerator, int denominator) =>
        (_speed, _numerator, _denominator) = (speed, numerator, denominator);
}
[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeTimelineEditItem
{
    private readonly Guid _id, _track;
    private readonly NativeTimelineClip _time;
    // 원본 순서와 편집 대상 식별자를 함께 전달합니다.
    public NativeTimelineEditItem(Guid id, Guid track, NativeTimelineClip time) => (_id, _track, _time) = (id, track, time);
}
public enum NativeTimelineSpeedKind : uint { SelectionSpeed, SelectionDuration, SingleSpeed }

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeTimelineSplit
{
    public readonly NativeTimelineClip Left, Right;
    public readonly uint IsSplit;
    private readonly uint _reserved;
}

public static unsafe partial class NativeTimelineEdit
{
    // 기존 편집 오류의 종류와 원인 예외를 보존합니다.
    internal static void Check(int status)
    {
        switch (status)
        {
            case 31: throw new ArgumentException("배치 시간이 표현 가능한 범위를 벗어납니다.", new OverflowException());
            case 32: throw new ArgumentException("배치 시간이 표현 가능한 범위를 벗어납니다.", new DivideByZeroException());
            case 33: throw new ArgumentException("편집 시간이 표현 범위를 벗어납니다.");
            case 34: throw new ArgumentException("배속 변경 후 배치 시간이 범위를 벗어납니다.");
            case 35: throw new ArgumentException("트림 구간은 원본 범위 내에서 출력 한 프레임 이상이어야 합니다.");
            case 36: throw new ArgumentException("트림 시작이 시간 범위를 벗어납니다.");
            case 37: throw new ArgumentException("분할 후 배치 시간이 범위를 벗어납니다.");
            case 38: throw new ArgumentException("분할 시간이 표현 범위를 벗어납니다.", new OverflowException());
            default: NativeTimelineTime.Check(status); break;
        }
    }
    // 선택 배속·목표 길이·후속 이동을 네이티브에서 원자적으로 계산합니다.
    public static NativeTimelineClip[] Speeds(ReadOnlySpan<NativeTimelineEditItem> items, ReadOnlySpan<Guid> selected,
        NativeTimelineSettings settings, double value, NativeTimelineSpeedKind kind)
    {
        NativeBackend.EnsureCompatible();
        var result = new NativeTimelineClip[items.Length];
        fixed (NativeTimelineEditItem* input = items)
        fixed (Guid* ids = selected)
        fixed (NativeTimelineClip* output = result)
            Check(SpeedsNative(input, (nuint)items.Length, ids, (nuint)selected.Length, settings, value, kind, output));
        return result;
    }
    // 기존 접점 보존과 프레임 격자 변환 결과를 반환합니다.
    public static long Position(ReadOnlySpan<NativeTimelineClip> clips, NativeTimelineSettings settings, long time, bool quantize)
    {
        NativeBackend.EnsureCompatible();
        fixed (NativeTimelineClip* input = clips)
        { Check(PositionNative(input, (nuint)clips.Length, settings, time, quantize ? 1u : 0u, out var value)); return value; }
    }
    // 원본 구간이 최소 한 프레임인지 네이티브 계산으로 확인합니다.
    public static bool HasFrame(long ticks, NativeTimelineSettings settings, double speed)
    {
        NativeBackend.EnsureCompatible(); Check(HasFrameNative(ticks, settings, speed, out var value)); return value != 0;
    }
    // 단일·복수 컷의 좌우 시간과 뒤쪽 보정을 한 번에 반환합니다.
    public static NativeTimelineSplit[] Split(ReadOnlySpan<NativeTimelineEditItem> items, ReadOnlySpan<Guid> selected,
        NativeTimelineSettings settings, long target, bool single)
    {
        NativeBackend.EnsureCompatible();
        var result = new NativeTimelineSplit[items.Length];
        fixed (NativeTimelineEditItem* input = items)
        fixed (Guid* ids = selected)
        fixed (NativeTimelineSplit* output = result)
            Check(SplitNative(input, (nuint)items.Length, ids, (nuint)selected.Length, settings, target, single ? 1u : 0u, output));
        return result;
    }
    // 원본 구간의 트림을 검증하고 변경된 시간만 받습니다.
    public static NativeTimelineClip Trim(NativeTimelineClip clip, NativeTimelineSettings settings, long sourceIn, long sourceOut, long duration)
    {
        NativeBackend.EnsureCompatible(); Check(TrimNative(clip, settings, sourceIn, sourceOut, duration, out var value)); return value;
    }
    // 분할의 결과 배열을 전달받습니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_split")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int SplitNative(NativeTimelineEditItem* items, nuint count, Guid* selected, nuint selectedCount,
        NativeTimelineSettings settings, long target, uint single, NativeTimelineSplit* result);
    // 한 클립의 트림 결과를 전달받습니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_trim")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int TrimNative(NativeTimelineClip clip, NativeTimelineSettings settings, long sourceIn, long sourceOut, long duration, out NativeTimelineClip result);
    // 변경된 시간 배열만 반환받고 원본 파일과 픽셀은 전달하지 않습니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_speeds")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int SpeedsNative(NativeTimelineEditItem* items, nuint count, Guid* selected, nuint selectedCount,
        NativeTimelineSettings settings, double value, NativeTimelineSpeedKind kind, NativeTimelineClip* result);
    // 타임라인 위치 변환을 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_position")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PositionNative(NativeTimelineClip* clips, nuint count, NativeTimelineSettings settings, long time, uint quantize, out long result);
    // 최소 프레임 조건을 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_has_frame")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int HasFrameNative(long ticks, NativeTimelineSettings settings, double speed, out uint result);
}
