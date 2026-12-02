namespace EzShot.Core.VideoEditing;

// 표시 배율과 독립적으로 미리보기 프레임 크기와 할당 가능 범위를 계산합니다.
public static class VideoPreviewQuality
{
    public const int DefaultDivisor = 2;
    public const long MaximumFrameBytes = 256L * 1024 * 1024;

    // 앱 설정과 같은 Rust 정책으로 미지원 분모를 기본 화질로 복원합니다.
    public static int Normalize(int divisor) => EzShot.NativeBridge.NativeSettingsPolicy.NormalizeValue(0, divisor);

    // 원본 좌표를 전달하고 Rust가 검증한 짝수 BGRA 버퍼 크기를 받습니다.
    public static (int Width, int Height) GetDimensions(double width, double height, int divisor)
    {
        var size = EzShot.NativeBridge.NativeSettingsPolicy.PreviewSize(width, height, divisor);
        return (size.Width, size.Height);
    }
}
