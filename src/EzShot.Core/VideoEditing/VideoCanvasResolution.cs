namespace EzShot.Core.VideoEditing;

public readonly record struct VideoCanvasResolution(int Width, int Height)
{
    // Rust에서 입력 범위를 검증하고 가장 가까운 짝수 픽셀을 받습니다.
    public static int EvenPixels(double value) => EzShot.NativeBridge.NativePlacementGeometry.Resolution(0, value).Width;

    // 직접 수정한 변과 고정 비율을 네이티브 해상도 계산에 전달합니다.
    public static VideoCanvasResolution FromDimension(double value, bool isWidth, double aspectRatio)
    {
        var result = EzShot.NativeBridge.NativePlacementGeometry.Resolution(1, value, aspectRatio, isWidth ? 1 : 0);
        return new(result.Width, result.Height);
    }

    // 긴 변 프리셋과 기존 비율을 Rust에서 계산하여 반환합니다.
    public static VideoCanvasResolution FromPreset(double width, double height, int longEdge)
    {
        var result = EzShot.NativeBridge.NativePlacementGeometry.Resolution(2, width, height, longEdge);
        return new(result.Width, result.Height);
    }
}
