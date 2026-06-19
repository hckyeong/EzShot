using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class CaptureOverlayWindowVisualTests
{
    [Fact]
    public void CaptureOverlayWindow_Does_Not_Draw_Dim_Background()
    {
        var xaml = XDocument.Load(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        var overlayPage = xaml
            .Descendants(presentation + "Page")
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "OverlayPage");

        Assert.Equal("Transparent", (string?)overlayPage.Attribute("Background"));
    }

    [Fact]
    public void CaptureOverlayWindow_Draws_White_Mask_Outside_Selected_Region()
    {
        var xaml = XDocument.Load(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        var expectedMasks = new[]
        {
            "TopMaskRectangle",
            "LeftMaskRectangle",
            "RightMaskRectangle",
            "BottomMaskRectangle"
        };

        foreach (var maskName in expectedMasks)
        {
            var mask = xaml
                .Descendants(presentation + "Rectangle")
                .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == maskName);

            Assert.Equal("#38FFFFFF", (string?)mask.Attribute("Fill"));
        }
    }

    [Fact]
    public void CaptureOverlayWindow_Renders_Desktop_Snapshot_Behind_Overlay()
    {
        var xaml = XDocument.Load(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        var grid = xaml
            .Descendants(presentation + "Grid")
            .Single();
        var firstChild = grid
            .Elements()
            .First();

        Assert.Equal(presentation + "Image", firstChild.Name);
        Assert.Equal("DesktopSnapshotImage", (string?)firstChild.Attribute(xamlNamespace + "Name"));
        Assert.Equal("Fill", (string?)firstChild.Attribute("Stretch"));
        Assert.Equal("False", (string?)firstChild.Attribute("IsHitTestVisible"));
    }

    [Fact]
    public void CaptureOverlayWindow_Loads_Desktop_Snapshot_After_Service_Hides_Main_Window()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));

        Assert.Contains("CaptureFullScreenPng", code);
        Assert.Contains("LoadDesktopSnapshotAsync", code);
        Assert.Contains("DesktopSnapshotImage.Source", code);
        Assert.Contains("BitmapImage", code);
        Assert.Contains("InMemoryRandomAccessStream", code);
        Assert.Contains("DataWriter", code);
    }

    [Fact]
    public void CaptureOverlayWindow_Keeps_Selected_Region_Uncovered()
    {
        var xaml = XDocument.Load(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        var selection = xaml
            .Descendants(presentation + "Rectangle")
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "SelectionRectangle");

        Assert.Equal("Transparent", (string?)selection.Attribute("Fill"));
    }

    [Fact]
    public void CaptureOverlayWindow_Shows_Crosshair_Guides()
    {
        var xaml = XDocument.Load(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        var vertical = xaml
            .Descendants(presentation + "Line")
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "VerticalCrosshairLine");
        var horizontal = xaml
            .Descendants(presentation + "Line")
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "HorizontalCrosshairLine");

        Assert.Equal("#75E7F8", (string?)vertical.Attribute("Stroke"));
        Assert.Equal("#75E7F8", (string?)horizontal.Attribute("Stroke"));
    }

    [Fact]
    public void CaptureOverlayWindow_Avoids_Layered_Transparency_For_Snapshot_Surface()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));

        Assert.Contains("WsExToolWindow", code);
        Assert.DoesNotContain("WsExLayered", code);
        Assert.DoesNotContain("WsExTransparent", code);
        Assert.DoesNotContain("SetLayeredWindowAttributes", code);
        Assert.DoesNotContain("LwaAlpha", code);
        Assert.DoesNotContain("LayeredWindowOpaqueAlpha", code);
        Assert.DoesNotContain("ApplyLayeredTransparency", code);
    }

    [Fact]
    public void CaptureOverlayWindow_Removes_NonClient_Frame_To_Avoid_Snapshot_Offset()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));

        Assert.Contains("GwlStyle = -16", code);
        Assert.Contains("WsCaption", code);
        Assert.Contains("WsThickFrame", code);
        Assert.Contains("WsBorder", code);
        Assert.Contains("FramelessStyleMask", code);
        Assert.Contains("SetWindowStyle", code);
        Assert.Contains("currentWindowStyle & ~FramelessStyleMask", code);
        Assert.Contains("SwpFrameChanged", code);
    }

    [Fact]
    public void CaptureOverlayWindow_Suppresses_Dwm_Border_And_Corners()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));

        Assert.Contains("DwmWindowAttributeBorderColor = 34", code);
        Assert.Contains("DwmWindowAttributeWindowCornerPreference = 33", code);
        Assert.Contains("DwmColorNone = unchecked((int)0xFFFFFFFE)", code);
        Assert.Contains("DwmWindowCornerPreferenceDoNotRound = 1", code);
        Assert.Contains("ApplyDwmVisualCleanup();", code);
        Assert.Contains("DwmSetWindowAttribute", code);
    }

    [Fact]
    public void CapturePage_Uses_Shared_Area_Selection_Service()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));

        Assert.Contains("AreaSelectionService.SelectAsync", code);
        Assert.DoesNotContain("new CaptureOverlayWindow", code);
        Assert.DoesNotContain("private static async Task HideMainWindowForAreaSelectionAsync", code);
        Assert.DoesNotContain("DwmFlush", code);
        Assert.DoesNotContain("IsWindowVisible", code);
    }

    [Fact]
    public void AreaSelectionService_Hides_Main_Window_Before_Creating_Overlay()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "AreaSelectionService.cs"));
        var normalizedCode = code.Replace("\r\n", "\n");

        Assert.Contains("await HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);", code);
        Assert.Contains("mainWindow.AppWindow.Hide();", code);
        Assert.Contains("WaitForWindowToBecomeHiddenAsync", code);
        Assert.Contains("await WaitForDesktopCompositionToSettleAsync();", code);
        Assert.Contains("new CaptureOverlayWindow(initialRect);", code);

        var hideIndex = normalizedCode.IndexOf("mainWindow.AppWindow.Hide();", StringComparison.Ordinal);
        var hiddenWaitIndex = normalizedCode.IndexOf("await WaitForWindowToBecomeHiddenAsync(mainWindow);", StringComparison.Ordinal);
        var settleWaitIndex = normalizedCode.IndexOf("await WaitForDesktopCompositionToSettleAsync();", StringComparison.Ordinal);
        var selectHideIndex = normalizedCode.IndexOf("await HideMainWindowForAreaSelectionAsync(AppServices.MainWindow);", StringComparison.Ordinal);
        var overlayIndex = normalizedCode.IndexOf("new CaptureOverlayWindow(initialRect);", StringComparison.Ordinal);

        Assert.True(hideIndex >= 0);
        Assert.True(hiddenWaitIndex >= 0);
        Assert.True(settleWaitIndex >= 0);
        Assert.True(selectHideIndex >= 0);
        Assert.True(overlayIndex >= 0);
        Assert.True(hideIndex < hiddenWaitIndex);
        Assert.True(hiddenWaitIndex < settleWaitIndex);
        Assert.True(selectHideIndex < overlayIndex);
    }

    [Fact]
    public void AreaSelectionService_Checks_DwmFlush_Result_Before_Overlay_Creation()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "AreaSelectionService.cs"));
        var normalizedCode = code.Replace("\r\n", "\n");

        Assert.Contains("private const int CompositionSettleDelayMilliseconds = 150;", code);
        Assert.Contains("private static async Task WaitForDesktopCompositionToSettleAsync()", code);
        Assert.Contains("await Task.Delay(CompositionSettleDelayMilliseconds);", code);
        Assert.Contains("var result = DwmFlush();", code);
        Assert.Contains("if (result != 0)", code);
        Assert.Contains("Desktop composition flush failed before area selection overlay creation.", code);
        Assert.Contains(
            "FlushDesktopComposition();\n        await Task.Delay(CompositionSettleDelayMilliseconds);\n        FlushDesktopComposition();",
            normalizedCode);
    }

    [Fact]
    public void AreaSelectionService_Does_Not_Depend_On_Fixed_Snapshot_Delay()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "AreaSelectionService.cs"));

        Assert.DoesNotContain("await Task.Delay(120);", code);
        Assert.Contains("WaitForWindowToBecomeHiddenAsync", code);
        Assert.Contains("FlushDesktopComposition();", code);
    }

    [Fact]
    public void AreaSelectionService_Fails_If_Main_Window_Remains_Visible()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "AreaSelectionService.cs"));

        Assert.Contains("throw new TimeoutException", code);
        Assert.Contains("IsWindowVisible(hwnd)", code);
        Assert.Contains("Main window did not finish hiding before area selection overlay creation.", code);
    }

    private static string FindCaptureOverlayXamlPath(string fileName)
    {
        return FindAppFilePath("Overlays", fileName);
    }

    private static string FindAppFilePath(string directoryName, string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(
                directory.FullName,
                "src",
                "EzShot.App",
                directoryName,
                fileName);

            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"{fileName} was not found.");
    }
}
