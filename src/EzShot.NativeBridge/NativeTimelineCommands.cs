using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

public static unsafe partial class NativeTimelineCommands
{
    // 단일 명령의 기존 시간 오류와 매개변수 이름을 유지합니다.
    private static void Check(int status)
    {
        switch (status)
        {
            case 80: throw new ArgumentException("영상을 삽입할 수 있는 시간 범위를 벗어납니다.");
            case 82: throw new ArgumentOutOfRangeException("time");
            case 83: throw new ArgumentException("효과 시간이 표현 범위를 벗어납니다.", new OverflowException());
            case 84: throw new ArgumentException("효과 끝 시간이 표현 범위를 벗어납니다.");
            case 85: throw new OverflowException("Value was either too large or too small for an Int64.");
            case 86: throw new OverflowException("Value was either too large or too small for a Decimal.");
            default: NativeTimelineSelection.Check(status); break;
        }
    }
    // 실제 삽입과 미리보기의 빈 구간 계산을 같은 네이티브 경로로 전달합니다.
    public static long InsertStart(ReadOnlySpan<NativeTimelineEditItem> clips, Guid track, long duration, long requested, double speed, bool preview)
    {
        NativeBackend.EnsureCompatible();
        fixed (NativeTimelineEditItem* items = clips)
        { Check(InsertNative(new(items, clips.Length), in track, duration, requested, speed, preview ? 1u : 0u, out var result)); return result; }
    }
    // 목표 길이의 무변경 여부와 필요한 새 배속을 함께 받습니다.
    public static (bool Changed, double Speed) DurationSpeed(NativeTimelineClip clip, double speed, double seconds)
    {
        NativeBackend.EnsureCompatible(); Check(DurationNative(clip, speed, seconds, out var result, out var changed)); return (changed != 0, result);
    }
    // 효과 격자 위치와 선택적인 전체 이동의 끝 시각을 받습니다.
    public static (long Start, long End) EffectPosition(long time, NativeTimelineSettings settings, bool preserve, long start = 0, long end = 0, bool moving = false)
    {
        NativeBackend.EnsureCompatible(); Check(EffectNative(time, settings, preserve ? 1u : 0u, start, end, moving ? 1u : 0u, out var resultStart, out var resultEnd));
        return (resultStart, resultEnd);
    }
    // 같은 트랙의 빈 구간 탐색을 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_insert_start")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int InsertNative(NativeTimelineRange clips, in Guid track, long duration, long requested, double speed, uint preview, out long result);
    // 단일 목표 길이의 배속 역산을 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_duration_speed")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DurationNative(NativeTimelineClip clip, double speed, double seconds, out double result, out uint changed);
    // 효과의 위치·끝 시각 계산을 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_effect_position")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int EffectNative(long time, NativeTimelineSettings settings, uint preserve, long start, long end, uint moving, out long resultStart, out long resultEnd);
}
