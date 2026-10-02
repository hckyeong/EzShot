using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class RecordingPageLayoutTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    // FPS 입력은 설정 화면의 값으로 고정하고 녹화 버튼 배치를 유지합니다.
    public void RecordingPage_Removes_Source_Fps_And_Aligns_Monitor_Recording_Controls()
    {
        var xaml = XDocument.Load(FindRecordingPageXamlPath());
        var xamlText = File.ReadAllText(FindRecordingPageXamlPath());

        Assert.Null(FindOptionalElementByName(xaml.Root!, "RecordingFrameRateComboBox"));
        Assert.NotNull(FindElementByName(xaml.Root!, "RecordingMonitorComboBox"));
        Assert.NotNull(FindElementByName(xaml.Root!, "MonitorRecordingButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "AreaRecordingButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "UnitRegionRecordingButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "OpenSaveFolderButton"));
        Assert.DoesNotContain("저장 흐름", xamlText);
        Assert.DoesNotContain("녹화를 중지하면", xamlText);

        var monitorRecordingRow = FindElementByName(xaml.Root!, "MonitorRecordingRow");
        var columnWidths = monitorRecordingRow
            .Element(Presentation + "Grid.ColumnDefinitions")!
            .Elements(Presentation + "ColumnDefinition")
            .Select(element => (string?)element.Attribute("Width"))
            .ToArray();

        Assert.Equal(new[] { "Auto", "Auto" }, columnWidths);

        var monitorRecordingButton = FindElementByName(xaml.Root!, "MonitorRecordingButton");
        Assert.Equal("선택 모니터 녹화", (string?)monitorRecordingButton.Attribute("Content"));
        Assert.Equal("0", (string?)monitorRecordingButton.Attribute("Grid.Column"));
        Assert.Equal("180", (string?)monitorRecordingButton.Attribute("Width"));
        Assert.Equal("32", (string?)monitorRecordingButton.Attribute("Height"));

        var unitRegionRecordingButton = FindElementByName(xaml.Root!, "UnitRegionRecordingButton");
        Assert.Equal("단위영역 녹화", (string?)unitRegionRecordingButton.Attribute("Content"));
        Assert.Equal("180", (string?)unitRegionRecordingButton.Attribute("Width"));
        Assert.Equal("32", (string?)unitRegionRecordingButton.Attribute("Height"));

        var monitorComboBox = FindElementByName(xaml.Root!, "RecordingMonitorComboBox");
        Assert.Equal("Name", (string?)monitorComboBox.Attribute("DisplayMemberPath"));
        Assert.Equal("1", (string?)monitorComboBox.Attribute("Grid.Column"));
        Assert.Equal("180", (string?)monitorComboBox.Attribute("Width"));
        Assert.Equal("32", (string?)monitorComboBox.Attribute("Height"));
        Assert.Null(monitorComboBox.Attribute("Header"));
        Assert.Empty(monitorRecordingRow
            .Elements(Presentation + "TextBlock")
            .Where(element => (string?)element.Attribute("Text") == "모니터 선택"));

        var code = File.ReadAllText(FindRecordingPageCodePath());
        Assert.DoesNotContain("RecordingFrameRateComboBox", code);
        Assert.DoesNotContain("SelectConfiguredRecordingFrameRate", code);
        Assert.Contains("var settings = AppServices.CurrentSettings;", code);
        Assert.Contains("settings.RecordingFrameRate", code);

        Assert.Empty(xaml.Descendants().Where(element => (string?)element.Attribute(Xaml + "Name") == "StopRecordingButton"));
    }

    [Fact]
    public void RecordingPage_Disables_Monitor_Recording_When_Monitor_Load_Fails()
    {
        var code = File.ReadAllText(FindRecordingPageCodePath());

        Assert.Contains("catch (InvalidOperationException ex)", code);
        Assert.Contains("MonitorRecordingButton.IsEnabled = false;", code);
        Assert.Contains("RecordingMonitorComboBox.IsEnabled = false;", code);
        Assert.Contains("모니터 목록을 불러올 수 없습니다.", code);
    }

    private static XElement FindElementByName(XElement root, string name)
    {
        return root
            .Descendants()
            .Single(element => (string?)element.Attribute(Xaml + "Name") == name);
    }

    private static XElement? FindOptionalElementByName(XElement root, string name)
    {
        return root
            .Descendants()
            .SingleOrDefault(element => (string?)element.Attribute(Xaml + "Name") == name);
    }

    private static string FindRecordingPageXamlPath()
    {
        return FindAppFilePath("Views", "RecordingPage.xaml");
    }

    private static string FindRecordingPageCodePath()
    {
        return FindAppFilePath("Views", "RecordingPage.xaml.cs");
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
