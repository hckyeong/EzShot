using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class UnitRegionSelectionWindowVisualTests
{
    [Fact]
    public void UnitRegionSelectionWindow_Renders_Only_Current_Candidate_Outline()
    {
        var xaml = XDocument.Load(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        var rectangle = xaml
            .Descendants(presentation + "Rectangle")
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "UnitRegionRectangle");

        Assert.Equal("Transparent", (string?)rectangle.Attribute("Fill"));
        Assert.Equal("#2D8CFF", (string?)rectangle.Attribute("Stroke"));
        Assert.Equal("2", (string?)rectangle.Attribute("StrokeThickness"));
        Assert.Equal("Collapsed", (string?)rectangle.Attribute("Visibility"));
    }

    [Fact]
    public void UnitRegionSelectionWindow_Uses_PassThrough_Topmost_Frameless_Overlay()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));

        Assert.Contains("WsExLayered", code);
        Assert.Contains("WsExTransparent", code);
        Assert.Contains("WsExToolWindow", code);
        Assert.Contains("WsExNoActivate", code);
        Assert.Contains("FramelessStyleMask", code);
        Assert.Contains("SetWindowStyle", code);
        Assert.Contains("SetExtendedWindowStyle", code);
        Assert.Contains("SetWindowPos", code);
        Assert.Contains("HwndTopmost", code);
        Assert.Contains("SetWindowsHookEx", code);
        Assert.Contains("WhMouseLl", code);
        Assert.Contains("WhKeyboardLl", code);
        Assert.Contains("VirtualKey.Escape", code);
    }

    [Fact]
    public void UnitRegionSelectionWindow_Coalesces_Mouse_Move_Detection_Outside_Hook_Callback()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var mouseHookMethod = ExtractMethod(code, "private nint MouseHookCallback");

        Assert.Contains("QueueCandidateDetection();", mouseHookMethod);
        Assert.DoesNotContain("UpdateCurrentCandidate();", mouseHookMethod);
        Assert.Contains("_isDetectionQueued", code);
        Assert.Contains("DispatcherQueue.TryEnqueue", code);
    }

    [Fact]
    public void UnitRegionSelectionWindow_Detects_Current_Candidate_When_Selection_Starts()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var selectMethod = ExtractMethod(code, "public Task<UnitRegionCandidate?> SelectAsync()");

        Assert.Contains("UpdateCurrentCandidate();", selectMethod);
    }

    [Fact]
    public void UnitRegionSelectionWindow_Ignores_Left_Click_When_No_Candidate_Is_Selected()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "UnitRegionSelectionWindow.xaml.cs"));
        var completeMethod = ExtractMethod(code, "private bool TryCompleteSelection()");
        var mouseHookMethod = ExtractMethod(code, "private nint MouseHookCallback");

        Assert.Contains("if (_currentCandidate is null)", completeMethod);
        Assert.Contains("return false;", completeMethod);
        Assert.Contains("if (TryCompleteSelection())", mouseHookMethod);
    }

    [Fact]
    public void UnitRegionDetectionService_Uses_Win32_Hwnd_Detection_Without_Uia()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "UnitRegionDetectionService.cs"));

        Assert.DoesNotContain("System.Windows.Automation", code);
        Assert.DoesNotContain("AutomationElement", code);
        Assert.DoesNotContain("ElementFromPoint", code);
        Assert.Contains("WindowFromPoint", code);
        Assert.Contains("GetAncestor", code);
        Assert.Contains("DwmGetWindowAttribute", code);
        Assert.Contains("DwmWindowAttributeExtendedFrameBounds", code);
        Assert.Contains("GetWindowRect", code);
        Assert.Contains("IsWindowEnabled", code);
        Assert.Contains("UnitRegionSource.Window", code);
        Assert.Contains("UnitRegionSource.Fallback", code);
        Assert.DoesNotContain("Console.WriteLine", code);
        Assert.DoesNotContain("Debug.WriteLine", code);
    }

    [Fact]
    public void UnitRegionSelectionService_Hides_Main_Before_Showing_Overlay_Without_Managing_History()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "UnitRegionSelectionService.cs"));
        var normalizedCode = code.Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Contains("AreaSelectionService.HideMainWindowForAreaSelectionAsync(AppServices.MainWindow)", code);
        Assert.Contains("new UnitRegionSelectionWindow", code);
        Assert.Contains("UnitRegionDetectionService", code);
        Assert.DoesNotContain("CaptureHistoryDialog.HideForCaptureOrRecording", code);
        Assert.DoesNotContain("CaptureHistoryDialog.RestoreAfterCaptureOrRecording", code);

        var hideIndex = normalizedCode.IndexOf("AreaSelectionService.HideMainWindowForAreaSelectionAsync(AppServices.MainWindow)", StringComparison.Ordinal);
        var overlayIndex = normalizedCode.IndexOf("new UnitRegionSelectionWindow", StringComparison.Ordinal);

        Assert.True(hideIndex >= 0);
        Assert.True(overlayIndex > hideIndex);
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

    private static string ExtractMethod(string code, string signature)
    {
        var startIndex = code.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(startIndex >= 0);

        var openingBraceIndex = code.IndexOf('{', startIndex);
        Assert.True(openingBraceIndex >= 0);

        var depth = 0;
        for (var index = openingBraceIndex; index < code.Length; index++)
        {
            if (code[index] == '{')
            {
                depth++;
            }
            else if (code[index] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return code[startIndex..(index + 1)];
                }
            }
        }

        throw new InvalidOperationException($"{signature} 메서드 끝을 찾을 수 없습니다.");
    }
}
