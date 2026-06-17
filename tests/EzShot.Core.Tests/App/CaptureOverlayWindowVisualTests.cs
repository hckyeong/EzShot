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
    public void CaptureOverlayWindow_Uses_Layered_Window_Without_Click_Through()
    {
        var code = File.ReadAllText(FindCaptureOverlayXamlPath("CaptureOverlayWindow.xaml.cs"));

        Assert.Contains("WsExLayered", code);
        Assert.DoesNotContain("WsExTransparent", code);
    }

    private static string FindCaptureOverlayXamlPath(string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(
                directory.FullName,
                "src",
                "EzShot.App",
                "Overlays",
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
