using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class RecordingOverlayWindowVisualTests
{
    [Fact]
    public void RecordingOverlayWindow_Draws_Clear_Red_Border_Segment()
    {
        var xaml = XDocument.Load(FindAppFilePath("Overlays", "RecordingOverlayWindow.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        var segment = xaml
            .Descendants(presentation + "Rectangle")
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == "RecordingBorderSegment");

        Assert.Equal("#FFFF0000", (string?)segment.Attribute("Fill"));
        Assert.Equal("False", (string?)segment.Attribute("IsHitTestVisible"));
    }

    [Fact]
    public void RecordingOverlayWindow_Repeats_Red_Border_Pulse_While_Recording()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "RecordingOverlayWindow.xaml.cs"));

        Assert.Contains("_pulseTimer = DispatcherQueue.CreateTimer();", code);
        Assert.Contains("_pulseTimer.Interval = TimeSpan.FromMilliseconds(550);", code);
        Assert.Contains("_pulseTimer.Tick += PulseTimer_Tick;", code);
        Assert.Contains("PulseBrightColor", code);
        Assert.Contains("PulseDimColor", code);
        Assert.Contains("ApplyPulseColor(CurrentPulseColor);", code);
        Assert.DoesNotContain("RecordingBorderSegment.Opacity", code);
    }

    [Fact]
    public void RecordingOverlayWindow_Uses_Single_Shaped_Rectangle_Window()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "RecordingOverlayWindow.xaml.cs"));

        Assert.Contains("ApplyWindowRegion", code);
        Assert.Contains("CreateRectRgn", code);
        Assert.Contains("CombineRgn", code);
        Assert.Contains("SetWindowRgn", code);
        Assert.Contains("RgnDiff", code);
        Assert.DoesNotContain("_segmentWindows", code);
        Assert.DoesNotContain("RecordingBorderSegmentInfo", code);
        Assert.DoesNotContain("RecordingBorderSegmentPosition", code);
    }

    [Fact]
    public void RecordingOverlayWindow_Places_Single_Ring_Outside_Selected_Region()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "RecordingOverlayWindow.xaml.cs"));

        Assert.Contains("CreateOuterBounds", code);
        Assert.Contains("rect.X - BorderThickness", code);
        Assert.Contains("rect.Y - BorderThickness", code);
        Assert.Contains("rect.Width + (BorderThickness * 2)", code);
        Assert.Contains("rect.Height + (BorderThickness * 2)", code);
    }

    [Fact]
    public void RecordingOverlayWindow_Cuts_Out_Interior_Instead_Of_Drawing_Transparent_Center()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "RecordingOverlayWindow.xaml.cs"));

        Assert.Contains("CreateInnerRegionBounds", code);
        Assert.Contains("outerBounds.Width - (BorderThickness * 2)", code);
        Assert.Contains("outerBounds.Height - (BorderThickness * 2)", code);
        Assert.Contains("CombineRgn(outerRegion, outerRegion, innerRegion, RgnDiff)", code);
    }

    [Fact]
    public void RecordingOverlayWindow_Removes_NonClient_Frame_So_Red_Client_Area_Renders()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "RecordingOverlayWindow.xaml.cs"));

        Assert.Contains("GwlStyle = -16", code);
        Assert.Contains("WsCaption", code);
        Assert.Contains("WsThickFrame", code);
        Assert.Contains("WsBorder", code);
        Assert.Contains("SetWindowStyle", code);
        Assert.Contains("SwpFrameChanged", code);
    }

    [Fact]
    public void RecordingOverlayWindow_Suppresses_Dwm_Border_And_Corners()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "RecordingOverlayWindow.xaml.cs"));

        Assert.Contains("DwmWindowAttributeBorderColor = 34", code);
        Assert.Contains("DwmWindowAttributeWindowCornerPreference = 33", code);
        Assert.Contains("DwmColorNone = unchecked((int)0xFFFFFFFE)", code);
        Assert.Contains("DwmWindowCornerPreferenceDoNotRound = 1", code);
        Assert.Contains("ApplyDwmVisualCleanup();", code);
        Assert.Contains("DwmSetWindowAttribute", code);
    }

    [Fact]
    public void RecordingOverlayWindow_Does_Not_Use_DisplayAffinity_Or_Fullscreen_Transparent_Window()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "RecordingOverlayWindow.xaml.cs"));

        Assert.DoesNotContain("SetWindowDisplayAffinity", code);
        Assert.DoesNotContain("WdaExcludeFromCapture", code);
        Assert.DoesNotContain("WsExTransparent", code);
        Assert.DoesNotContain("WsExLayered", code);
        Assert.DoesNotContain("GetVirtualScreenBounds", code);
        Assert.DoesNotContain("SmCxVirtualScreen", code);
        Assert.DoesNotContain("SmCyVirtualScreen", code);
    }

    [Fact]
    public void RecordingOverlayWindow_Starts_And_Stops_Red_Border_Pulse()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "RecordingOverlayWindow.xaml.cs"));

        Assert.Contains("_pulseTimer.Start();", code);
        Assert.Contains("_pulseTimer.Stop();", code);
    }

    [Fact]
    public void RecordingPage_Does_Not_Restore_Main_Window_While_Recording_Is_Active()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("MinimizeMainWindowForRecording(mainWindow);", code);
        Assert.Contains("RestoreMainWindowIfNotRecording(mainWindow);", code);
        Assert.Contains("if (_recordingSession is not null)", code);
        Assert.Contains("return;", code);
    }

    [Fact]
    public void RecordingPage_Restores_Minimized_Main_Window_When_Recording_Stops()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("presenter.Minimize();", code);
        Assert.Contains("presenter.Restore();", code);
        Assert.Contains("RestoreMainWindowAfterRecording();", code);
    }

    [Fact]
    public void RecordingPage_Hides_Main_Window_Before_Showing_Area_Selection_Overlay()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var normalizedCode = code.Replace("\r\n", "\n");

        Assert.Contains("AreaSelectionService.SelectAsync", code);
        Assert.DoesNotContain("new CaptureOverlayWindow", code);
        Assert.DoesNotContain("HideMainWindowForAreaSelectionAsync", code);
        Assert.DoesNotContain("WaitForWindowToBecomeHiddenAsync", code);
        Assert.DoesNotContain("DwmFlush", code);
        Assert.DoesNotContain(
            "MinimizeMainWindowForRecording(mainWindow);\n            await Task.Delay(120);\n\n            var rect = await SelectRecordingRectAsync();",
            normalizedCode);
    }

    [Fact]
    public void RecordingPage_Enables_Escape_Stop_Only_For_Active_Recording()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("EnableRecordingEscapeStop();", code);
        Assert.Contains("DisableRecordingEscapeStop();", code);
        Assert.Contains("TryStopRecordingFromEscape", code);
    }

    [Fact]
    public void RecordingSaveDialog_Contains_Preview_Player_And_Save_Folder_Button()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml"));

        Assert.Contains("MediaPlayerElement", xaml);
        Assert.Contains("PreviewStatusText", xaml);
        Assert.Contains("미리보기 생성 중...", xaml);
        Assert.Contains("최근 저장 폴더 열기", xaml);
        Assert.Contains("저장 위치 선택", xaml);
    }

    [Fact]
    public void RecordingPage_Passes_Async_Preview_Creation_To_Save_Dialog()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("CreateRecordingPreviewAsync", code);
        Assert.Contains("AppServices.CreateRecordingPreviewService()", code);
        Assert.Contains("dialog.PreviewPath", code);
        Assert.Contains("DeletePreviewIfExists", code);
    }

    [Fact]
    public void RecordingPage_Updates_Last_Save_Folder_After_Successful_Save()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("UpdateLastRecordingSaveDirectory(preparedSave.OutputPath);", code);
        Assert.Contains("AppServices.LastRecordingSaveDirectory", code);
    }

    private static string FindAppFilePath(string directoryName, string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(
                directory.FullName,
                "src",
                "EzShot.App",
                directoryName,
                fileName);

            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"{fileName} was not found.");
    }
}
