namespace EzShot.Core.VideoEditing;

public readonly record struct VideoCanvasResolution(int Width, int Height)
{
    // 출력용 해상도를 가장 가까운 짝수 픽셀로 맞추고 입력 범위를 검증합니다.
    public static int EvenPixels(double value)
    {
        if (!double.IsFinite(value) || value < 2 || value > 8192)
            throw new ArgumentException("해상도는 2~8192픽셀 범위의 숫자로 입력하세요.");
        return (int)(Math.Round(value / 2, MidpointRounding.AwayFromZero) * 2);
    }

    // 직접 수정한 변을 기준으로 잠긴 비율의 반대 변을 계산합니다.
    public static VideoCanvasResolution FromDimension(double value, bool isWidth, double aspectRatio)
    {
        if (!double.IsFinite(aspectRatio) || aspectRatio <= 0)
            throw new ArgumentException("캔버스 비율이 유효하지 않습니다.");
        var pixels = EvenPixels(value);
        return isWidth ? new(pixels, EvenPixels(pixels / aspectRatio)) : new(EvenPixels(pixels * aspectRatio), pixels);
    }

    // 가로·세로 방향과 현재 비율을 유지하며 긴 변을 지정 프리셋에 맞춥니다.
    public static VideoCanvasResolution FromPreset(double width, double height, int longEdge)
    {
        if (longEdge is not (1920 or 2880 or 3840)) throw new ArgumentException("지원하지 않는 해상도 프리셋입니다.");
        _ = EvenPixels(width); _ = EvenPixels(height);
        return FromDimension(longEdge, width >= height, width / height);
    }
}
