using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public struct NativeVideoPreferences
{
    public double StrokeWidth, Opacity, FontSize, Strength, TimelineHeight, ExportFps, ExportMbps, RecordingMbps;
    public int ExportPreset, ExportFormat, ExportScale, ExportPalette, RecordingFormat, RecordingScale, RecordingPalette, RecordingFps;
    public uint Alignment, StrokeValid, FillValid, Reserved;
}

public static unsafe partial class NativeVideoSettingsPolicy
{
    // 문자열을 복사하지 않고 빌려 영상 기본값의 범위·색상·정렬을 한 번에 보정합니다.
    public static NativeVideoPreferences Normalize(NativeVideoPreferences value, string? stroke, string? fill, string? alignment)
    {
        NativeBackend.EnsureCompatible();
        fixed (char* strokePointer = stroke)
        fixed (char* fillPointer = fill)
        fixed (char* alignmentPointer = alignment)
        {
            NativeBackend.Check(NormalizeNative(value, new(strokePointer, stroke?.Length ?? 0),
                new(fillPointer, fill?.Length ?? 0), new(alignmentPointer, alignment?.Length ?? 0), out var result));
            return result;
        }
    }

    // 영상 편집·내보내기 기본값을 기존 계약대로 보정합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_settings_video")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int NormalizeNative(NativeVideoPreferences input, NativeTimelineRange stroke,
        NativeTimelineRange fill, NativeTimelineRange alignment, out NativeVideoPreferences output);
}
