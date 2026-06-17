using EzShot.Core.Capture;
using EzShot.Core.History;
using Microsoft.UI.Xaml;

namespace EzShot.App.Services;

public static class AppServices
{
    public static SessionHistoryStore History { get; } = new();

    public static ClipboardService Clipboard { get; } = new();

    public static ScreenshotCaptureService ScreenshotCapture { get; } = new();

    public static Window? MainWindow { get; set; }

    public static ScreenRect? LastCaptureRect { get; set; }
}
