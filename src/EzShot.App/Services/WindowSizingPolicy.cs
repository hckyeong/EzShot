using EzShot.Core.Windowing;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace EzShot.App.Services;

public static class WindowSizingPolicy
{
    public static SizeInt32 GetMainWindowSize(AppWindow appWindow)
    {
        return ToSizeInt32(AdaptiveWindowSizeCalculator.CalculateMainWindowSize(GetWorkArea(appWindow)));
    }

    public static SizeInt32 GetImageEditorWindowSize(AppWindow appWindow)
    {
        return ToSizeInt32(AdaptiveWindowSizeCalculator.CalculateImageEditorWindowSize(GetWorkArea(appWindow)));
    }

    public static SizeInt32 GetRecordingSaveWindowSize(AppWindow appWindow)
    {
        return ToSizeInt32(AdaptiveWindowSizeCalculator.CalculateRecordingSaveWindowSize(GetWorkArea(appWindow)));
    }

    public static SizeInt32 GetRecordingSaveWindowSize(AppWindow appWindow, PointInt32? preferredPosition)
    {
        return ToSizeInt32(AdaptiveWindowSizeCalculator.CalculateRecordingSaveWindowSize(
            preferredPosition.HasValue
                ? GetWorkArea(preferredPosition.Value)
                : GetWorkArea(appWindow)));
    }

    public static SizeInt32 GetRecordingSaveProgressWindowSize(AppWindow appWindow)
    {
        return ToSizeInt32(AdaptiveWindowSizeCalculator.CalculateRecordingSaveProgressWindowSize(GetWorkArea(appWindow)));
    }

    private static WindowWorkArea GetWorkArea(AppWindow appWindow)
    {
        var workArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        return new WindowWorkArea(workArea.Width, workArea.Height);
    }

    private static WindowWorkArea GetWorkArea(PointInt32 position)
    {
        var workArea = DisplayArea.GetFromPoint(position, DisplayAreaFallback.Primary).WorkArea;
        return new WindowWorkArea(workArea.Width, workArea.Height);
    }

    private static SizeInt32 ToSizeInt32(WindowPixelSize size)
    {
        return new SizeInt32(size.Width, size.Height);
    }
}
