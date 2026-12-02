using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeLegacyClip
{
    private readonly long _sourceIn, _sourceOut, _gap;
    private readonly uint _present, _reserved;
    // 과거 구간 계산에 필요한 값과 널 항목 여부만 전달합니다.
    public NativeLegacyClip(long sourceIn, long sourceOut, long gap) => (_sourceIn, _sourceOut, _gap, _present, _reserved) = (sourceIn, sourceOut, gap, 1, 0);
}
public sealed record NativeTimelineMigrationPlan(uint Mode, long[] Starts);

public static unsafe partial class NativeTimelineMigration
{
    // 과거 형식의 구간과 남길 필드를 계산하고 기존 손상 오류를 유지합니다.
    public static NativeTimelineMigrationPlan Plan(int schema, ReadOnlySpan<NativeLegacyClip> clips)
    {
        NativeBackend.EnsureCompatible(); var starts = new long[clips.Length];
        fixed (NativeLegacyClip* input = clips)
        fixed (long* output = starts)
        {
            var status = PlanNative(schema, new(input, clips.Length), output, out var mode);
            var message = status switch
            {
                116 => "빈 클립 항목은 사용할 수 없습니다.",
                117 => "이전 프로젝트의 클립 구간이 유효하지 않습니다.",
                118 => "이전 프로젝트의 길이가 시간 범위를 벗어납니다.",
                _ => null
            };
            if (message is not null) throw new InvalidDataException(message);
            NativeBackend.Check(status); return new(mode, starts);
        }
    }
    // 누적 시작 시각과 스키마별 복원 정책을 받습니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_timeline_migrate")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PlanNative(int schema, NativeTimelineRange clips, long* starts, out uint mode);
}
