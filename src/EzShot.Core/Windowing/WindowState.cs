namespace EzShot.Core.Windowing;

public sealed record WindowState(double Width, double Height, uint Dpi = 96, bool Maximized = false)
{
    // 저장된 크기·DPI의 유효성은 Rust 설정 정책으로 확인합니다.
    public bool IsValid => EzShot.NativeBridge.NativeSettingsPolicy.ValidWindow(Width, Height, Dpi);

    // 저장한 논리 크기를 Rust에서 현재 DPI·작업 영역에 맞게 변환합니다.
    public WindowPixelSize ToPixels(uint dpi, WindowWorkArea work)
    {
        var size = EzShot.NativeBridge.NativeSettingsPolicy.WindowPixels(Width, Height, dpi, new(work.Width, work.Height));
        return new(size.Width, size.Height);
    }
}

public sealed record WindowStateSettings
{
    public int SchemaVersion { get; init; } = 1;
    public Dictionary<string, WindowState> Windows { get; init; } = new();
}
