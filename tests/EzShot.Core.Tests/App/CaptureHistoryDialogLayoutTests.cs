using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class CaptureHistoryDialogLayoutTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void CaptureHistoryDialog_Is_ContentDialog_That_Hosts_HistoryPage_Frame()
    {
        var xaml = XDocument.Load(FindAppFilePath("Views", "CaptureHistoryDialog.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "CaptureHistoryDialog.xaml.cs"));

        Assert.Equal(Presentation + "ContentDialog", xaml.Root!.Name);
        Assert.Equal("EzShot.App.Views.CaptureHistoryDialog", (string?)xaml.Root.Attribute(Xaml + "Class"));
        Assert.Equal("캡처 기록", (string?)xaml.Root.Attribute("Title"));
        Assert.Equal("닫기", (string?)xaml.Root.Attribute("CloseButtonText"));

        var historyFrame = FindElementByName(xaml.Root, "HistoryFrame");
        Assert.Equal(Presentation + "Frame", historyFrame.Name);
        Assert.Contains("HistoryFrame.Navigate(typeof(HistoryPage));", NormalizeWhitespace(code));
    }

    [Fact]
    public void CapturePage_Opens_HistoryDialog_Through_Public_Method_Without_Stub_Message()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));
        var normalizedCode = NormalizeWhitespace(code);

        Assert.Contains("public async Task OpenHistoryDialogAsync()", code);
        Assert.Contains("await OpenHistoryDialogAsync();", code);
        Assert.Contains("new CaptureHistoryDialog", code);
        Assert.Contains("ResolveDialogXamlRoot", code);
        Assert.Contains("AppServices.MainWindow?.Content?.XamlRoot", code);
        Assert.Contains("await dialog.ShowAsync();", code);
        Assert.DoesNotContain("다음 작업", code);
        Assert.True(
            normalizedCode.IndexOf("OpenCaptureHistoryButton_Click", StringComparison.Ordinal)
            < normalizedCode.IndexOf("await OpenHistoryDialogAsync();", StringComparison.Ordinal));
    }

    private static XElement FindElementByName(XElement root, string name)
    {
        return root
            .Descendants()
            .Single(element => (string?)element.Attribute(Xaml + "Name") == name);
    }

    private static string NormalizeWhitespace(string text)
    {
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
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
