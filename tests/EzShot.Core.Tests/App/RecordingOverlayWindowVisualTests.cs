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
    public void RecordingPage_Hides_Capture_History_Window_While_Recording()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("HideCaptureHistoryForRecording();", code);
        Assert.Contains("RestoreCaptureHistoryAfterRecording();", code);
        Assert.Contains("CaptureHistoryDialog.HideForCaptureOrRecording", code);
        Assert.Contains("CaptureHistoryDialog.RestoreAfterCaptureOrRecording();", code);
    }

    [Fact]
    public void RecordingSaveDialog_Is_Independent_Window_With_Fixed_Letterboxed_Preview_Viewport()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));

        Assert.Contains("<Window", xaml);
        Assert.DoesNotContain("<ContentDialog", xaml);
        Assert.Contains("new SizeInt32(1120, 620)", code);
        Assert.Contains("AppWindow.Resize", code);
        Assert.Contains("ExtendsContentIntoTitleBar = true;", code);
        Assert.Contains("SetTitleBar(HiddenTitleBar);", code);
        Assert.Contains("SetBorderAndTitleBar(true, false)", code);
        Assert.Contains("x:Name=\"HiddenTitleBar\"", xaml);
        Assert.Contains("x:Name=\"SaveWindowRoot\"", xaml);
        Assert.Contains("SizeChanged=\"SaveWindowRoot_SizeChanged\"", xaml);
        Assert.Contains("MediaPlayerElement", xaml);
        Assert.Contains("PreviewStatusText", xaml);
        Assert.Contains("x:Name=\"PreviewViewport\"", xaml);
        Assert.Contains("Width=\"640\"", xaml);
        Assert.Contains("Height=\"360\"", xaml);
        Assert.Contains("Background=\"Black\"", xaml);
        Assert.Contains("Stretch=\"Uniform\"", xaml);
        Assert.DoesNotContain("MinWidth=\"640\"", xaml);
        Assert.DoesNotContain("MinHeight=\"360\"", xaml);
        Assert.DoesNotContain("OpenLastFolderButton", xaml);
        Assert.DoesNotContain("최근 저장 폴더 열기", xaml);
        Assert.DoesNotContain("저장폴더 열기", xaml);
        Assert.Contains("SaveRecordingButton", xaml);
        Assert.Contains("CancelRecordingSaveButton", xaml);
        Assert.Contains("저장 위치 선택", xaml);
    }

    [Fact]
    public void RecordingSaveDialog_Closes_With_Escape_And_Uses_Blank_Surface_Window_Drag()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));

        Assert.Contains("SaveWindowRoot_KeyDown", code);
        Assert.Contains("VirtualKey.Escape", code);
        Assert.Contains("CancelSaveAndClose();", code);
        Assert.Contains("_windowDragMoveController = new WindowDragMoveController(this, SaveWindowRoot);", code);
        Assert.Contains("SaveWindowRoot_SizeChanged", code);
        Assert.Contains("_windowDragMoveController.UpdateDragRegions();", code);
        Assert.Contains("_windowDragMoveController.Dispose();", code);
    }

    [Fact]
    public void IndependentSaveWindows_Use_Shared_Blank_Surface_Drag_Controller()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "WindowDragMoveController.cs"));

        Assert.Contains("InputNonClientPointerSource.GetForWindowId(window.AppWindow.Id)", code);
        Assert.Contains("SetRegionRects(NonClientRegionKind.Caption", code);
        Assert.Contains("ClearRegionRects(NonClientRegionKind.Caption)", code);
        Assert.Contains("AddCaptionRegion", code);
        Assert.Contains("WindowRoot_SizeChanged", code);
        Assert.DoesNotContain("AppWindow.Move", code);
        Assert.DoesNotContain("GetCursorPos", code);
        Assert.DoesNotContain("IsInteractiveSource", code);
    }

    [Fact]
    public void RecordingSaveDialog_Uses_Manual_Save_Quality_Controls()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));

        Assert.DoesNotContain("PresetComboBox", xaml);
        Assert.DoesNotContain("용량 프리셋", xaml);
        Assert.Contains("ResolutionScaleComboBox", xaml);
        Assert.Contains("해상도 배율", xaml);
        Assert.Contains("x1.0", xaml);
        Assert.Contains("x0.75", xaml);
        Assert.Contains("x0.5", xaml);
        Assert.Contains("OutputFrameRateComboBox", xaml);
        Assert.Contains("저장 FPS", xaml);
        Assert.Contains("BitrateSlider", xaml);
        Assert.Contains("RecommendedBitrateText", xaml);
        Assert.Contains("추천 비트레이트", xaml);
        Assert.Contains("FontSize=\"13\"", xaml);
        Assert.Contains("Foreground=\"{ThemeResource TextFillColorSecondaryBrush}\"", xaml);
        Assert.Contains("RecordingSaveQualityFactory.CreateMp4Quality", code);
        Assert.Contains("RecordingSaveQualityFactory.CreateGifQuality", code);
        Assert.Contains("SelectedResolutionScale", code);
        Assert.Contains("SelectedOutputFrameRate", code);
        Assert.DoesNotContain("SelectedPreset", code);
    }

    [Fact]
    public void RecordingSaveDialog_Does_Not_Assign_Bitrate_Slider_Minimum_Before_Value()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));
        var normalizedCode = code.Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.DoesNotContain("Minimum=\"1\"", xaml);
        Assert.Contains("ConfigureBitrateSlider", code);
        Assert.True(
            normalizedCode.IndexOf("BitrateSlider.Value = 1d;", StringComparison.Ordinal)
            < normalizedCode.IndexOf("BitrateSlider.Minimum = 1d;", StringComparison.Ordinal));
    }

    [Fact]
    public void RecordingPage_Uses_Independent_Save_Window_Result_Instead_Of_ContentDialog()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("await dialog.ShowSaveWindowAsync();", code);
        Assert.DoesNotContain("dialog.ShowAsync()", code);
        Assert.DoesNotContain("ContentDialogResult", code);
        Assert.DoesNotContain("XamlRoot = XamlRoot", code);
    }

    [Fact]
    public void RecordingPage_Contains_Save_Folder_Button_In_Recording_View()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml"));

        Assert.Contains("OpenSaveFolderButton", xaml);
        Assert.Contains("OpenSaveFolderButton_Click", xaml);
        Assert.Contains("저장폴더 열기", xaml);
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
        Assert.Contains("OpenSaveFolderButton_Click", code);
        Assert.Contains("CanOpenRecordingSaveFolder", code);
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
