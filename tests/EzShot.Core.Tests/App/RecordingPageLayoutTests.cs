using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class RecordingPageLayoutTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void RecordingPage_Contains_Source_Fps_Monitor_Recording_And_Save_Folder_Controls()
    {
        var xaml = XDocument.Load(FindRecordingPageXamlPath());

        Assert.NotNull(FindElementByName(xaml.Root!, "RecordingFrameRateComboBox"));
        Assert.NotNull(FindElementByName(xaml.Root!, "RecordingMonitorComboBox"));
        Assert.NotNull(FindElementByName(xaml.Root!, "MonitorRecordingButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "AreaRecordingButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "OpenSaveFolderButton"));

        var frameRateComboBox = FindElementByName(xaml.Root!, "RecordingFrameRateComboBox");
        Assert.Equal("원본 녹화 FPS", (string?)frameRateComboBox.Attribute("Header"));
        var frameRates = frameRateComboBox
            .Elements(Presentation + "ComboBoxItem")
            .Select(element => (string?)element.Attribute("Content"))
            .ToArray();

        Assert.Contains("15", frameRates);
        Assert.Contains("24", frameRates);
        Assert.Contains("30", frameRates);
        Assert.Contains("60", frameRates);
        Assert.Equal("2", (string?)frameRateComboBox.Attribute("SelectedIndex"));

        var monitorComboBox = FindElementByName(xaml.Root!, "RecordingMonitorComboBox");
        Assert.Equal("모니터 선택", (string?)monitorComboBox.Attribute("Header"));
        Assert.Equal("Name", (string?)monitorComboBox.Attribute("DisplayMemberPath"));

        var monitorRecordingButton = FindElementByName(xaml.Root!, "MonitorRecordingButton");
        Assert.Equal("선택 모니터 녹화", (string?)monitorRecordingButton.Attribute("Content"));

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
