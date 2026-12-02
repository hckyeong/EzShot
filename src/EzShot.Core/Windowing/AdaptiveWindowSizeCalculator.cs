namespace EzShot.Core.Windowing;

public static class AdaptiveWindowSizeCalculator
{
    // 메인 창의 기존 기준 크기를 Rust에서 계산합니다.
    public static WindowPixelSize CalculateMainWindowSize(WindowWorkArea workArea) => Calculate(workArea, 0);
    // 이미지 편집기의 화면 배치와 최소 크기를 그대로 유지합니다.
    public static WindowPixelSize CalculateImageEditorWindowSize(WindowWorkArea workArea) => Calculate(workArea, 1);
    // 녹화 저장창의 작업 영역 제한을 계산합니다.
    public static WindowPixelSize CalculateRecordingSaveWindowSize(WindowWorkArea workArea) => Calculate(workArea, 2);
    // 저장 진행창의 기존 크기 정책을 계산합니다.
    public static WindowPixelSize CalculateRecordingSaveProgressWindowSize(WindowWorkArea workArea) => Calculate(workArea, 3);
    // 네이티브 크기 결과만 기존 공개 값 형식으로 연결합니다.
    private static WindowPixelSize Calculate(WindowWorkArea workArea, uint kind)
    {
        var size = EzShot.NativeBridge.NativeSettingsPolicy.WindowSize(new(workArea.Width, workArea.Height), kind);
        return new(size.Width, size.Height);
    }
}
