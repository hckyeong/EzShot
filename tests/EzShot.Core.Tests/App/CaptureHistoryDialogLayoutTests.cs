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

    [Fact]
    public void CapturePage_Opens_HistoryDialog_After_Main_Window_Is_Restored_When_Capture_Is_Added()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));
        var addHistoryStart = code.IndexOf("private async Task AddHistoryAsync", StringComparison.Ordinal);
        var nextMethodStart = code.IndexOf("    private void SetButtonsEnabled", addHistoryStart, StringComparison.Ordinal);

        Assert.True(addHistoryStart >= 0);
        Assert.True(nextMethodStart > addHistoryStart);

        var addHistoryMethod = code[addHistoryStart..nextMethodStart];
        var addItemIndex = addHistoryMethod.IndexOf("AppServices.History.Add(item);", StringComparison.Ordinal);
        var markOpenIndex = addHistoryMethod.IndexOf("_openHistoryAfterCapture = true;", StringComparison.Ordinal);

        Assert.True(addItemIndex >= 0);
        Assert.True(markOpenIndex >= 0);
        Assert.True(addItemIndex < markOpenIndex);

        var runCaptureStart = code.IndexOf("private async Task RunCaptureAsync", StringComparison.Ordinal);
        var captureAndStoreStart = code.IndexOf("    private Task CaptureAndStoreAsync", runCaptureStart, StringComparison.Ordinal);

        Assert.True(runCaptureStart >= 0);
        Assert.True(captureAndStoreStart > runCaptureStart);

        var runCaptureMethod = code[runCaptureStart..captureAndStoreStart];
        var restoreIndex = runCaptureMethod.IndexOf("mainWindow?.AppWindow.Show(true);", StringComparison.Ordinal);
        var openHistoryIndex = runCaptureMethod.IndexOf("await OpenHistoryDialogAsync();", StringComparison.Ordinal);

        Assert.True(restoreIndex >= 0);
        Assert.True(openHistoryIndex >= 0);
        Assert.True(restoreIndex < openHistoryIndex);
    }

    [Fact]
    public void HistoryPage_Hides_Save_Accelerator_Hint_And_Selects_Latest_Item()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml.cs"));

        Assert.Contains("KeyDown=\"HistoryPage_KeyDown\"", xaml);
        Assert.DoesNotContain("KeyboardAccelerator", code);
        Assert.DoesNotContain("KeyboardAccelerators.Add", code);
        Assert.Contains("GetAsyncKeyState", code);
        Assert.Contains("VirtualKey.S", code);
        Assert.Contains("HistoryListView.SelectedIndex = 0;", code);
    }

    [Fact]
    public void HistoryPage_Preview_Supports_Mouse_Wheel_Zoom_And_Drag_Pan()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml.cs"));

        Assert.Contains("x:Name=\"PreviewSurface\"", xaml);
        Assert.Contains("PointerWheelChanged=\"PreviewSurface_PointerWheelChanged\"", xaml);
        Assert.Contains("PointerPressed=\"PreviewSurface_PointerPressed\"", xaml);
        Assert.Contains("PointerMoved=\"PreviewSurface_PointerMoved\"", xaml);
        Assert.Contains("PointerReleased=\"PreviewSurface_PointerReleased\"", xaml);
        Assert.Contains("PointerCaptureLost=\"PreviewSurface_PointerCaptureLost\"", xaml);
        Assert.Contains("x:Name=\"PreviewTransform\"", xaml);
        Assert.Contains("CompositeTransform", xaml);
        Assert.Contains("PreviewTransform.ScaleX", code);
        Assert.Contains("PreviewTransform.TranslateX", code);
        Assert.Contains("PreviewSurface.CapturePointer", code);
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
