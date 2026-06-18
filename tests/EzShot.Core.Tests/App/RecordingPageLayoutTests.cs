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

    private static XElement FindElementByName(XElement root, string name)
    {
        return root
            .Descendants()
            .Single(element => (string?)element.Attribute(Xaml + "Name") == name);
    }

    private static string FindRecordingPageXamlPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(
                directory.FullName,
                "src",
                "EzShot.App",
                "Views",
                "RecordingPage.xaml");

            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("RecordingPage.xaml was not found.");
    }
}
