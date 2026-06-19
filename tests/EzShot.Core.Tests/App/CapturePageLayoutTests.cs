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
        Assert.NotNull(FindElementByName(controlColumn, "UnitRegionCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "FixedRectangleCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "FullScreenCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "CaptureMonitorComboBox"));
        Assert.NotNull(FindElementByName(controlColumn, "MonitorCaptureButton"));
        Assert.NotNull(FindElementByName(controlColumn, "OpenCaptureHistoryButton"));
        Assert.NotNull(FindElementByName(controlColumn, "CaptureStatusText"));
        Assert.DoesNotContain(
            layoutGrid.Descendants(Presentation + "Frame"),
            element => (string?)element.Attribute(Xaml + "Name") == "HistoryFrame");

        var monitorCaptureRow = FindElementByName(controlColumn, "MonitorCaptureRow");
        var columnWidths = monitorCaptureRow
            .Element(Presentation + "Grid.ColumnDefinitions")!
            .Elements(Presentation + "ColumnDefinition")
            .Select(element => (string?)element.Attribute("Width"))
            .ToArray();

        Assert.Equal(new[] { "Auto", "Auto" }, columnWidths);

        var monitorCaptureButton = FindElementByName(controlColumn, "MonitorCaptureButton");
        Assert.Equal("선택 모니터 캡처", (string?)monitorCaptureButton.Attribute("Content"));
        Assert.Equal("0", (string?)monitorCaptureButton.Attribute("Grid.Column"));
        Assert.Equal("180", (string?)monitorCaptureButton.Attribute("Width"));
        Assert.Equal("32", (string?)monitorCaptureButton.Attribute("Height"));

        var unitRegionCaptureButton = FindElementByName(controlColumn, "UnitRegionCaptureButton");
        Assert.Equal("단위영역 캡처", (string?)unitRegionCaptureButton.Attribute("Content"));
        Assert.Equal("180", (string?)unitRegionCaptureButton.Attribute("Width"));
        Assert.Equal("32", (string?)unitRegionCaptureButton.Attribute("Height"));

        var monitorComboBox = FindElementByName(controlColumn, "CaptureMonitorComboBox");
        Assert.Equal("Name", (string?)monitorComboBox.Attribute("DisplayMemberPath"));
        Assert.Equal("1", (string?)monitorComboBox.Attribute("Grid.Column"));
        Assert.Equal("180", (string?)monitorComboBox.Attribute("Width"));
        Assert.Equal("32", (string?)monitorComboBox.Attribute("Height"));
        Assert.Null(monitorComboBox.Attribute("Header"));
        Assert.Empty(monitorCaptureRow
            .Elements(Presentation + "TextBlock")
            .Where(element => (string?)element.Attribute("Text") == "모니터 선택"));

        var openHistoryButton = FindElementByName(controlColumn, "OpenCaptureHistoryButton");
        Assert.Equal("180", (string?)openHistoryButton.Attribute("Width"));
        Assert.Equal("32", (string?)openHistoryButton.Attribute("Height"));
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

    [Fact]
    public void DisplayMonitorService_Throws_Diagnostic_Exception_When_Win32_Monitor_Enumeration_Fails()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "DisplayMonitorService.cs"));

        Assert.DoesNotContain("catch (Exception)", code);
        Assert.DoesNotContain(": Array.Empty<DisplayMonitor>()", code);
        Assert.Contains("Marshal.GetLastWin32Error()", code);
        Assert.Contains("EnumDisplayMonitors", code);
        Assert.Contains("GetMonitorInfo", code);
        Assert.Contains("InvalidOperationException", code);
        Assert.Contains("Win32 오류", code);
    }

    [Fact]
    public void CapturePage_Disables_Monitor_Capture_When_Monitor_Load_Fails()
    {
        var code = File.ReadAllText(FindCapturePageCodePath());

        Assert.Contains("catch (InvalidOperationException ex)", code);
        Assert.Contains("MonitorCaptureButton.IsEnabled = false;", code);
        Assert.Contains("CaptureMonitorComboBox.IsEnabled = false;", code);
        Assert.Contains("모니터 목록을 불러올 수 없습니다.", code);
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
        return FindAppFilePath("Views", "CapturePage.xaml");
    }

    private static string FindCapturePageCodePath()
    {
        return FindAppFilePath("Views", "CapturePage.xaml.cs");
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
