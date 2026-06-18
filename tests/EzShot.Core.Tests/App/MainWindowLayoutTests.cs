using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class MainWindowLayoutTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void MainWindow_Starts_Compact_With_Collapsed_Navigation_Pane()
    {
        var xaml = XDocument.Load(FindAppFilePath("MainWindow.xaml"));
        var code = File.ReadAllText(FindAppFilePath("MainWindow.xaml.cs"));

        var navigationView = xaml
            .Descendants(Presentation + "NavigationView")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "RootNavigation");

        Assert.Equal("False", (string?)navigationView.Attribute("IsPaneOpen"));
        Assert.Contains("new SizeInt32(540, 435)", code);
        Assert.Contains("AppWindow.Resize", code);
    }

    [Fact]
    public void MainWindow_Uses_Icon_Only_Navigation()
    {
        var xaml = XDocument.Load(FindAppFilePath("MainWindow.xaml"));
        var navigationView = xaml
            .Descendants(Presentation + "NavigationView")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "RootNavigation");

        Assert.Equal("False", (string?)navigationView.Attribute("IsPaneToggleButtonVisible"));
        Assert.Equal("56", (string?)navigationView.Attribute("CompactPaneLength"));
        Assert.Equal("56", (string?)navigationView.Attribute("OpenPaneLength"));
        Assert.Null((string?)navigationView.Attribute("PaneTitle"));

        foreach (var item in xaml.Descendants(Presentation + "NavigationViewItem"))
        {
            Assert.Null((string?)item.Attribute("Content"));
            Assert.NotNull((string?)item.Attribute("Icon"));
        }
    }

    private static string FindAppFilePath(params string[] relativePathParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var parts = new[]
            {
                directory.FullName,
                "src",
                "EzShot.App"
            }.Concat(relativePathParts).ToArray();
            var path = Path.Combine(parts);

            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"{Path.Combine(relativePathParts)} was not found.");
    }
}
