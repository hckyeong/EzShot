using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class CaptureOverlayWindowVisualTests
{
    [Fact]
    public void CaptureOverlayWindow_Does_Not_Draw_Dim_Background()
    {
        var xaml = XDocument.Load(FindCaptureOverlayXamlPath());
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        var overlayPage = xaml
            .Descendants(presentation + "Page")
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "OverlayPage");

        Assert.Equal("Transparent", (string?)overlayPage.Attribute("Background"));
    }

    private static string FindCaptureOverlayXamlPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(
                directory.FullName,
                "src",
                "EzShot.App",
                "Overlays",
                "CaptureOverlayWindow.xaml");

            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("CaptureOverlayWindow.xaml was not found.");
    }
}
