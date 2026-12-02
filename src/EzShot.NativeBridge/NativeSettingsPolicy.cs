using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public struct NativeAppSettings
{
    public int RecordingFps, Quality, Ram, Divisor, PreviewFps;
}
[StructLayout(LayoutKind.Sequential)]
public readonly struct NativeWindowSize
{
    public readonly int Width, Height;
    // Windows 픽셀 크기를 값 형식으로 전달합니다.
    public NativeWindowSize(int width, int height) => (Width, Height) = (width, height);
}

public static partial class NativeSettingsPolicy
{
    // 미리보기 공개 API의 기존 오류와 인수 이름을 유지합니다.
    private static void Check(int status)
    {
        switch (status)
        {
            case 111: throw new ArgumentOutOfRangeException("divisor");
            case 112: throw new ArgumentException("미리보기의 원본 크기가 유효하지 않습니다.");
            case 113: throw new ArgumentException("선택한 미리보기 화질의 프레임이 메모리 한도를 넘습니다. 더 낮은 화질을 선택하세요.");
            case 114: throw new ArgumentOutOfRangeException("limit");
            case 115: throw new ArgumentException("원본 프레임률이 유효하지 않습니다.", "project");
            default: NativeBackend.Check(status); break;
        }
    }
    // 앱의 숫자 설정 보정을 한 번에 요청합니다.
    public static NativeAppSettings Normalize(NativeAppSettings value)
    { NativeBackend.EnsureCompatible(); Check(AppNative(value, out var result)); return result; }
    // 개별 미리보기 옵션도 공통 기본값 규칙으로 복원합니다.
    public static int NormalizeValue(uint kind, int value)
    { NativeBackend.EnsureCompatible(); Check(ValueNative(kind, value, out var result)); return result; }
    // 출력 버퍼 크기·메모리 한도를 같은 정책에서 계산합니다.
    public static NativeWindowSize PreviewSize(double width, double height, int divisor)
    { NativeBackend.EnsureCompatible(); Check(PreviewSizeNative(width, height, divisor, out var result)); return result; }
    // 원본 프레임률을 실제로 제한해야 하는지 판단합니다.
    public static bool LimitPreview(int numerator, int denominator, int limit)
    { NativeBackend.EnsureCompatible(); Check(LimitNative(numerator, denominator, limit, out var result)); return result != 0; }
    // 창 상태의 지원 범위만 검사합니다.
    public static bool ValidWindow(double width, double height, uint dpi)
    { NativeBackend.EnsureCompatible(); Check(ValidWindowNative(width, height, dpi, out var result)); return result != 0; }
    // 저장된 논리 크기를 현재 모니터 픽셀로 변환합니다.
    public static NativeWindowSize WindowPixels(double width, double height, uint dpi, NativeWindowSize work)
    { NativeBackend.EnsureCompatible(); Check(PixelsNative(width, height, dpi, work, out var result)); return result; }
    // 창 종류와 작업 영역에 맞는 최초 크기를 받습니다.
    public static NativeWindowSize WindowSize(NativeWindowSize work, uint kind)
    { NativeBackend.EnsureCompatible(); Check(WindowNative(work, kind, out var result)); return result; }

    // 숫자 설정 묶음을 보정합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_settings_app")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AppNative(NativeAppSettings input, out NativeAppSettings output);
    // 숫자 설정 하나를 보정합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_settings_value")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ValueNative(uint kind, int value, out int output);
    // 미리보기 크기를 계산합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_settings_preview_size")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PreviewSizeNative(double width, double height, int divisor, out NativeWindowSize output);
    // FPS 제한 여부를 계산합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_settings_preview_limit")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int LimitNative(int numerator, int denominator, int limit, out uint output);
    // 창 상태 유효성을 계산합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_settings_window_valid")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ValidWindowNative(double width, double height, uint dpi, out uint output);
    // 논리 창 크기를 픽셀로 변환합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_settings_window_pixels")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PixelsNative(double width, double height, uint dpi, NativeWindowSize work, out NativeWindowSize output);
    // 첫 창의 기준 크기를 계산합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_settings_window_size")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int WindowNative(NativeWindowSize work, uint kind, out NativeWindowSize output);
}
