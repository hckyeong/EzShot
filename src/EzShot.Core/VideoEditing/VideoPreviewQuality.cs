namespace EzShot.Core.VideoEditing;

// 표시 배율과 독립적으로 미리보기 프레임 크기와 할당 가능 범위를 계산합니다.
public static class VideoPreviewQuality
{
    public const int DefaultDivisor = 2;
    public const long MaximumFrameBytes = 256L * 1024 * 1024;

    // 이전 설정이나 지원하지 않는 분모는 기본 화질로 정규화합니다.
    public static int Normalize(int divisor) => divisor is 1 or 2 or 4 or 8 ? divisor : DefaultDivisor;

    // 원본 좌표 크기를 가로·세로 분모로 나누고 짝수 BGRA 버퍼 크기를 검증합니다.
    public static (int Width, int Height) GetDimensions(double width, double height, int divisor)
    {
        if (divisor is not (1 or 2 or 4 or 8)) throw new ArgumentOutOfRangeException(nameof(divisor));
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            throw new ArgumentException("미리보기의 원본 크기가 유효하지 않습니다.");
        var w = Math.Max(2, Math.Floor(width / divisor / 2) * 2);
        var h = Math.Max(2, Math.Floor(height / divisor / 2) * 2);
        if (w > int.MaxValue || h > int.MaxValue || w * h > MaximumFrameBytes / 4)
            throw new ArgumentException("선택한 미리보기 화질의 프레임이 메모리 한도를 넘습니다. 더 낮은 화질을 선택하세요.");
        return ((int)w, (int)h);
    }
}
