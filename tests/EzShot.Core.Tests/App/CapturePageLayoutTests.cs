using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class CapturePageLayoutTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void CapturePage_Uses_Control_Column_Without_Embedded_History_Frame()
    {
        var xaml = XDocument.Load(FindCapturePageXamlPath());
        var layoutGrid = FindLayoutGrid(xaml);

        var columns = layoutGrid
            .Element(Presentation + "Grid.ColumnDefinitions")
            ?.Elements(Presentation + "ColumnDefinition")
            .ToArray();

        Assert.NotNull(columns);
        Assert.Single(columns);

        var controlColumn = FindElementByName(layoutGrid, "CaptureControlsPanel");

        Assert.Equal("0", (string?)controlColumn.Attribute("Grid.Column") ?? "0");

        Assert.NotNull(FindElementByName(controlColumn, "AreaCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "FixedRectangleCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "FullScreenCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "CaptureMonitorComboBox"));
        Assert.NotNull(FindElementByName(controlColumn, "MonitorCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "OpenCaptureHistoryButton"));
        Assert.NotNull(FindElementByName(controlColumn, "CaptureStatusText"));
        Assert.DoesNotContain(
            layoutGrid.Descendants(Presentation + "Frame"),
            element => (string?)element.Attribute(Xaml + "Name") == "HistoryFrame");

        var monitorComboBox = FindElementByName(controlColumn, "CaptureMonitorComboBox");
        Assert.Equal("Name", (string?)monitorComboBox.Attribute("DisplayMemberPath"));
        Assert.Equal("모니터 선택", (string?)monitorComboBox.Attribute("Header"));

        var monitorCaptureButton = FindElementByName(controlColumn, "MonitorCaptureButton");
        var openHistoryButton = FindElementByName(controlColumn, "OpenCaptureHistoryButton");

        Assert.Equal("선택 모니터 캡처", (string?)monitorCaptureButton.Attribute("Content"));
        Assert.Equal("기록 보기", (string?)openHistoryButton.Attribute("Content"));
    }

    [Fact]
    public void CapturePage_Uses_Minimum_Width_With_Horizontal_Scroll_For_Narrow_Screens()
    {
        var xaml = XDocument.Load(FindCapturePageXamlPath());
        var scrollViewer = xaml
            .Descendants(Presentation + "ScrollViewer")
            .Single();
        var layoutGrid = FindLayoutGrid(xaml);

        Assert.Equal("Auto", (string?)scrollViewer.Attribute("HorizontalScrollBarVisibility"));
        Assert.Equal("Auto", (string?)scrollViewer.Attribute("VerticalScrollBarVisibility"));
        Assert.True(ReadDoubleAttribute(layoutGrid, "MinWidth") >= 280);
        Assert.True(ReadDoubleAttribute(layoutGrid, "MaxWidth") <= 720);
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
