using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class CapturePageLayoutTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void CapturePage_Places_CaptureControls_And_HistoryFrame_In_Two_Columns()
    {
        var xaml = XDocument.Load(FindCapturePageXamlPath());
        var layoutGrid = FindLayoutGrid(xaml);

        var columns = layoutGrid
            .Element(Presentation + "Grid.ColumnDefinitions")
            ?.Elements(Presentation + "ColumnDefinition")
            .ToArray();

        Assert.NotNull(columns);
        Assert.Equal(2, columns.Length);

        var controlColumn = FindElementByName(layoutGrid, "CaptureControlsPanel");
        var historyFrame = FindElementByName(layoutGrid, "HistoryFrame");

        Assert.Equal("0", (string?)controlColumn.Attribute("Grid.Column") ?? "0");
        Assert.Equal("1", (string?)historyFrame.Attribute("Grid.Column"));

        Assert.NotNull(FindElementByName(controlColumn, "AreaCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "FixedRectangleCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "FullScreenCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "CaptureStatusText"));
    }

    [Fact]
    public void CapturePage_Uses_Minimum_Width_With_Horizontal_Scroll_For_Narrow_Screens()
    {
        var xaml = XDocument.Load(FindCapturePageXamlPath());
        var scrollViewer = xaml
            .Descendants(Presentation + "ScrollViewer")
            .Single();
        var layoutGrid = FindLayoutGrid(xaml);
        var historyFrame = FindElementByName(layoutGrid, "HistoryFrame");

        Assert.Equal("Auto", (string?)scrollViewer.Attribute("HorizontalScrollBarVisibility"));
        Assert.Equal("Auto", (string?)scrollViewer.Attribute("VerticalScrollBarVisibility"));
        Assert.True(ReadDoubleAttribute(layoutGrid, "MinWidth") >= 900);
        Assert.True(ReadDoubleAttribute(historyFrame, "MinWidth") >= 520);
    }

    private static XElement FindLayoutGrid(XDocument xaml)
    {
        return xaml
            .Descendants(Presentation + "Grid")
            .Single(element => (string?)element.Attribute(Xaml + "Name") == "CaptureLayoutGrid");
    }

    private static XElement FindElementByName(XElement root, string name)
    {
        return root
            .Descendants()
            .Single(element => (string?)element.Attribute(Xaml + "Name") == name);
    }

    private static double ReadDoubleAttribute(XElement element, string attributeName)
    {
        var value = (string?)element.Attribute(attributeName);
        Assert.False(string.IsNullOrWhiteSpace(value));

        return double.Parse(value);
    }

    private static string FindCapturePageXamlPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(
                directory.FullName,
                "src",
                "EzShot.App",
                "Views",
                "CapturePage.xaml");

            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("CapturePage.xaml was not found.");
    }
}
