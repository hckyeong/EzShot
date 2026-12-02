using System.Xml.Linq;
using EzShot.Core.Recording;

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
        Assert.Contains("PulseFrameInterval = TimeSpan.FromMilliseconds(16)", code);
        Assert.Contains("PulseDurationMilliseconds", code);
        Assert.Contains("_pulseTimer.Interval = PulseFrameInterval;", code);
        Assert.Contains("_pulseTimer.Tick += PulseTimer_Tick;", code);
        Assert.Contains("PulseBrightColor", code);
        Assert.Contains("PulseDimColor", code);
        Assert.Contains("CreateEasedPulseColor", code);
        Assert.Contains("EaseInOutPulseProgress", code);
        Assert.Contains("InterpolatePulseColor", code);
        Assert.Contains("Math.Clamp", code);
        Assert.Contains("ApplyPulseColor(CreateEasedPulseColor(DateTimeOffset.UtcNow));", code);
        Assert.DoesNotContain("_isPulseBright = !_isPulseBright", code);
        Assert.DoesNotContain("CurrentPulseColor", code);
        Assert.DoesNotContain("TimeSpan.FromMilliseconds(550)", code);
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
    // 전체 모니터와 음수 좌표의 모니터에서도 안내 창이 녹화 경계 밖으로 확장되지 않습니다.
    public void RecordingOverlayWindow_Places_Single_Ring_Inside_Selected_Region()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "RecordingOverlayWindow.xaml.cs"));

        var bounds = ExtractMethod(code, "private static RectInt32 CreateOuterBounds");
        Assert.Contains("rect.X,", bounds);
        Assert.Contains("rect.Y,", bounds);
        Assert.Contains("rect.Width,", bounds);
        Assert.Contains("rect.Height);", bounds);
        Assert.DoesNotContain("BorderThickness", bounds);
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
    // 캡처 제외 설정 실패를 숨기지 않고 안내 창이 처음 표시되기 전에 설정합니다.
    public void RecordingOverlayWindow_Excludes_Border_From_Capture_Before_Showing()
    {
        var code = File.ReadAllText(FindAppFilePath("Overlays", "RecordingOverlayWindow.xaml.cs"));
        var configure = ExtractMethod(code, "private void ConfigureWindow");
        var exclude = ExtractMethod(code, "private void ExcludeFromCapture");
        var constructor = ExtractMethod(code, "public RecordingOverlayWindow");

        Assert.Contains("WdaExcludeFromCapture = 0x00000011", code);
        Assert.Contains("if (!SetWindowDisplayAffinity(_hwnd, WdaExcludeFromCapture))", exclude);
        Assert.Contains("throw new Win32Exception", exclude);
        AssertAppearsBefore(configure, "ExcludeFromCapture();", "ApplyWindowStyleChanges();");
        AssertAppearsBefore(constructor, "ConfigureWindow();", "SetRegion(rect);");
        Assert.Contains("Close();", constructor);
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
    public void RecordingPage_Keeps_Main_Window_Hidden_While_Recording_Is_Active()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("HideMainWindowForRecording(mainWindow);", code);
        Assert.DoesNotContain("MinimizeMainWindowForRecording(mainWindow);", code);
        Assert.Contains("_mainWindowStateBeforeRecording", code);
        Assert.Contains("MainWindowVisibilityState.Capture(mainWindow, restoreWhenHidden: restoreMainWindowAfterRecording)", code);
    }

    [Fact]
    public void RecordingPage_Restores_Main_Window_After_Recording_Stops_By_Trigger_Policy()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var visibilityStateCode = File.ReadAllText(FindAppFilePath("Services", "MainWindowVisibilityState.cs"));
        var stopMethod = ExtractMethod(code, "private async Task StopRecordingAsync");

        Assert.Contains("HideMainWindowForRecording(mainWindow);", code);
        Assert.Contains("mainWindow.AppWindow.Hide();", code);
        Assert.DoesNotContain("presenter.Minimize();", code);
        Assert.DoesNotContain("presenter.Restore();", code);
        Assert.Contains("_mainWindowStateBeforeRecording = MainWindowVisibilityState.Capture(mainWindow, restoreWhenHidden: restoreMainWindowAfterRecording);", code);
        Assert.Contains("RestoreMainWindowAfterRecording();", stopMethod);
        Assert.Contains("private void RestoreMainWindowAfterRecording()", code);
        Assert.Contains("_mainWindowStateBeforeRecording?.RestoreIfNeeded();", code);
        Assert.Contains("_mainWindowStateBeforeRecording = null;", code);

        Assert.Contains("IsWindowVisible", visibilityStateCode);
        Assert.Contains("AppWindow.Position", visibilityStateCode);
        Assert.Contains("restoreWhenHidden", visibilityStateCode);
        Assert.Contains("_shouldRestore", visibilityStateCode);
        Assert.Contains("restoreWhenHidden || IsWindowVisible(hwnd)", visibilityStateCode);
        Assert.Contains("AppWindow.Move(_position);", visibilityStateCode);
        Assert.Contains("AppWindow.Show(true);", visibilityStateCode);
        Assert.Contains("_window.Activate();", visibilityStateCode);
        Assert.Contains("if (!_shouldRestore)", visibilityStateCode);
    }

    [Fact]
    // 녹화 종료 후 목록 편집창을 열기 전에 메인 창 상태를 복원합니다.
    public void RecordingPage_Restores_Main_Window_Before_Video_Editor()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var stopMethod = ExtractMethod(code, "private async Task StopRecordingAsync");

        var stopIndex = stopMethod.IndexOf("var segment = await session.StopAsync(CancellationToken.None);", StringComparison.Ordinal);
        var restoreIndex = stopMethod.IndexOf("RestoreMainWindowAfterRecording();", stopIndex, StringComparison.Ordinal);
        var prepareIndex = stopMethod.IndexOf("await VideoEditorWindow.ShowAsync(", StringComparison.Ordinal);

        Assert.True(stopIndex >= 0);
        Assert.True(restoreIndex > stopIndex);
        Assert.True(prepareIndex > restoreIndex);
    }

    [Fact]
    public void RecordingPage_Button_Commands_Force_Main_Window_Restore_While_Hotkey_Commands_Do_Not()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("await StartAreaRecordingAsync(restoreMainWindowAfterRecording: true);", code);
        Assert.Contains("await StartUnitRegionRecordingAsync(restoreMainWindowAfterRecording: true);", code);
        Assert.Contains("await StartFullScreenRecordingAsync(restoreMainWindowAfterRecording: true);", code);
        Assert.Contains("await StartMonitorRecordingAsync(restoreMainWindowAfterRecording: true);", code);

        Assert.Contains("public async Task StartAreaRecordingAsync()", code);
        Assert.Contains("await StartAreaRecordingAsync(restoreMainWindowAfterRecording: false);", code);
        Assert.Contains("private async Task StartAreaRecordingAsync(bool restoreMainWindowAfterRecording)", code);
        Assert.Contains("public async Task StartUnitRegionRecordingAsync()", code);
        Assert.Contains("await StartUnitRegionRecordingAsync(restoreMainWindowAfterRecording: false);", code);
        Assert.Contains("private async Task StartUnitRegionRecordingAsync(bool restoreMainWindowAfterRecording)", code);
        Assert.Contains("public async Task StartMonitorRecordingAsync()", code);
        Assert.Contains("await StartMonitorRecordingAsync(restoreMainWindowAfterRecording: false);", code);
        Assert.Contains("private async Task StartMonitorRecordingAsync(bool restoreMainWindowAfterRecording)", code);
    }

    [Fact]
    public void RecordingPage_Hides_Main_Window_Before_Showing_Area_Selection_Overlay()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var startAreaMethod = ExtractMethod(code, "private async Task StartAreaRecordingAsync(bool restoreMainWindowAfterRecording)");

        Assert.Contains("AreaSelectionService.SelectAsync", code);
        Assert.Contains("await AreaSelectionService.HideMainWindowForAreaSelectionAsync(mainWindow);", startAreaMethod);
        Assert.Contains("var selection = await AreaSelectionService.SelectAsync();", startAreaMethod);
        AssertAppearsBefore(
            startAreaMethod,
            "await AreaSelectionService.HideMainWindowForAreaSelectionAsync(mainWindow);",
            "var selection = await AreaSelectionService.SelectAsync();");
        Assert.DoesNotContain("HideMainWindowForRecording(mainWindow);", startAreaMethod);
        Assert.DoesNotContain("new CaptureOverlayWindow", code);
        Assert.DoesNotContain("WaitForWindowToBecomeHiddenAsync", code);
        Assert.DoesNotContain("DwmFlush", code);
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
        var xamlPath = FindAppFilePath("Views", "RecordingSaveDialog.xaml");
        var xaml = File.ReadAllText(xamlPath);
        var xamlDocument = XDocument.Load(xamlPath);
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));
        var previewEncodingNotice = FindXamlElementByName(xamlDocument, "PreviewEncodingNoticeText");

        Assert.Contains("<Window", xaml);
        Assert.Contains("Title=\"\"", xaml);
        Assert.DoesNotContain("<ContentDialog", xaml);
        Assert.Contains("WindowSizingPolicy.GetRecordingSaveWindowSize(AppWindow, _lastClosedPosition)", code);
        Assert.Contains("AppWindow.Resize(initialWindowSize);", code);
        Assert.Contains("ApplyIntegratedTitleBar();", code);
        Assert.Contains("ExtendsContentIntoTitleBar = true;", code);
        Assert.Contains("SetTitleBar(WindowTitleBar);", code);
        Assert.Contains("AppWindow.TitleBar", code);
        Assert.Contains("TitleBarSurfaceColor", code);
        Assert.Contains("ButtonBackgroundColor", code);
        Assert.Contains("InactiveBackgroundColor", code);
        Assert.DoesNotContain("TitleBarForegroundColor", code);
        Assert.DoesNotContain("SetTitleBar(HiddenTitleBar);", code);
        Assert.DoesNotContain("SetBorderAndTitleBar", code);
        Assert.Contains("presenter.IsAlwaysOnTop = true;", code);
        Assert.DoesNotContain("x:Name=\"HiddenTitleBar\"", xaml);
        Assert.Contains("x:Name=\"WindowTitleBar\"", xaml);
        Assert.Contains("Background=\"#202020\"", xaml);
        Assert.Contains("x:Name=\"SaveWindowRoot\"", xaml);
        Assert.Contains("IsTabStop=\"True\"", xaml);
        Assert.Contains("PointerPressed=\"SaveWindowRoot_PointerPressed\"", xaml);
        Assert.Contains("PointerMoved=\"SaveWindowRoot_PointerMoved\"", xaml);
        Assert.Contains("PointerReleased=\"SaveWindowRoot_PointerReleased\"", xaml);
        Assert.Contains("PointerCanceled=\"SaveWindowRoot_PointerCanceled\"", xaml);
        Assert.Contains("PointerCaptureLost=\"SaveWindowRoot_PointerCaptureLost\"", xaml);
        Assert.DoesNotContain("SizeChanged=\"SaveWindowRoot_SizeChanged\"", xaml);
        Assert.Contains("MediaPlayerElement", xaml);
        Assert.Contains("PreviewStatusText", xaml);
        Assert.Contains("x:Name=\"PreviewViewport\"", xaml);
        Assert.Contains("Width=\"640\"", xaml);
        Assert.Contains("Height=\"360\"", xaml);
        Assert.Contains("Background=\"Black\"", xaml);
        Assert.Contains("Stretch=\"Uniform\"", xaml);
        Assert.Contains("PreviewEncodingNoticeText", xaml);
        Assert.Contains("미리보기는 확인용이며 실제 저장 인코딩 결과와 무관합니다.", xaml);
        Assert.Equal("12", (string?)previewEncodingNotice.Attribute("FontSize"));
        Assert.Equal("{ThemeResource TextFillColorSecondaryBrush}", (string?)previewEncodingNotice.Attribute("Foreground"));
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
    public void RecordingSaveDialog_Does_Not_Close_With_Escape_And_Uses_Client_Area_Window_Drag()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));

        Assert.DoesNotContain("SaveWindowRoot_KeyDown", code);
        Assert.DoesNotContain("VirtualKey.Escape", code);
        Assert.Contains("CancelSaveAndClose();", code);
        Assert.Contains("CancelRecordingSaveButton_Click", code);
        Assert.DoesNotContain("WindowDragMoveController", code);
        Assert.DoesNotContain("InputNonClientPointerSource", code);
        Assert.DoesNotContain("NonClientRegionKind.Caption", code);
        Assert.Contains("SaveWindowRoot_PointerPressed", code);
        Assert.Contains("SaveWindowRoot_PointerMoved", code);
        Assert.Contains("SaveWindowRoot_PointerReleased", code);
        Assert.Contains("SaveWindowRoot_PointerCanceled", code);
        Assert.Contains("SaveWindowRoot_PointerCaptureLost", code);
        Assert.Contains("StartWindowDrag", code);
        Assert.Contains("MoveWindowWithPointer", code);
        Assert.Contains("AppWindow.Move", code);
        Assert.Contains("CancelWindowDrag();", code);
        Assert.Contains("GetCursorPos", code);
    }

    [Fact]
    public void RecordingSaveDialog_Reopens_At_Last_Closed_Position()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));
        var closedMethod = ExtractMethod(code, "private void RecordingSaveDialog_Closed");

        Assert.Contains("private static PointInt32? _lastClosedPosition;", code);
        Assert.Contains("RestoreLastClosedPosition(initialWindowSize);", code);
        Assert.Contains("SaveLastClosedPosition();", closedMethod);
        Assert.Contains("_lastClosedPosition = AppWindow.Position;", code);
        Assert.Contains("WindowPlacementPolicy.ResolveVisibleBounds", code);
        Assert.Contains("AppServices.DisplayMonitors.GetMonitors()", code);
        Assert.Contains("MoveToResolvedLastClosedPosition", code);
        Assert.Contains("MoveToResolvedLastClosedPosition(_lastClosedPosition.Value, initialWindowSize);", code);
        Assert.True(
            code.IndexOf("AppWindow.Resize(initialWindowSize);", StringComparison.Ordinal)
            < code.IndexOf("RestoreLastClosedPosition(initialWindowSize);", StringComparison.Ordinal));
    }

    [Fact]
    public void RecordingSaveProgressWindow_Is_Titlebarless_Window_With_Percentage_Progress()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveProgressWindow.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveProgressWindow.xaml.cs"));

        Assert.Contains("<Window", xaml);
        Assert.Contains("x:Name=\"HiddenTitleBar\"", xaml);
        Assert.Contains("저장 중...", xaml);
        Assert.Contains("SavingPercentText", xaml);
        Assert.Contains("SavingProgressBar", xaml);
        Assert.Contains("Minimum=\"0\"", xaml);
        Assert.Contains("Maximum=\"100\"", xaml);
        Assert.Contains("ExtendsContentIntoTitleBar = true;", code);
        Assert.Contains("SetTitleBar(HiddenTitleBar);", code);
        Assert.Contains("SetBorderAndTitleBar(true, false)", code);
        Assert.Contains("WindowSizingPolicy.GetRecordingSaveProgressWindowSize(AppWindow)", code);
        Assert.Contains("UpdateProgress(FfmpegProgress progress)", code);
        Assert.Contains("Math.Clamp(progress.Percentage", code);
        Assert.DoesNotContain("VirtualKey.Escape", code);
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
        Assert.Contains("GifPaletteColorCountPanel", xaml);
        Assert.Contains("GifPaletteColorCountComboBox", xaml);
        Assert.Contains("팔레트 색 수", xaml);
        Assert.Contains("256색", xaml);
        Assert.Contains("128색", xaml);
        Assert.Contains("64색", xaml);
        Assert.Contains("FontSize=\"13\"", xaml);
        Assert.Contains("Foreground=\"{ThemeResource TextFillColorSecondaryBrush}\"", xaml);
        Assert.Contains("RecordingSaveQualityFactory.CreateMp4Quality", code);
        Assert.Contains("RecordingSaveQualityFactory.CreateGifQuality", code);
        Assert.Contains("SelectedResolutionScale", code);
        Assert.Contains("SelectedOutputFrameRate", code);
        Assert.Contains("SelectedGifPaletteColorCount", code);
        Assert.DoesNotContain("SelectedPreset", code);
    }

    [Fact]
    public void RecordingSaveDialog_Contains_Integrated_Trim_Timeline()
    {
        var xamlPath = FindAppFilePath("Views", "RecordingSaveDialog.xaml");
        var xaml = File.ReadAllText(xamlPath);
        var xamlDocument = XDocument.Load(xamlPath);
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));
        var updateEstimateMethod = ExtractMethod(code, "private void UpdateEstimate");
        var formatDurationMethod = ExtractMethod(code, "private static string FormatDuration");
        var previewViewport = FindXamlElementByName(xamlDocument, "PreviewViewport");
        var previewPlayer = FindXamlElementByName(previewViewport, "PreviewPlayer");
        var previewControlOverlay = FindXamlElementByName(previewViewport, "PreviewControlOverlay");
        var previewTimelineCanvas = FindXamlElementByName(previewControlOverlay, "PreviewTimelineCanvas");
        var previewFullRangeRectangle = FindXamlElementByName(previewControlOverlay, "PreviewFullRangeRectangle");
        var trimSelectedRangeRectangle = FindXamlElementByName(previewControlOverlay, "TrimSelectedRangeRectangle");
        var previewPositionRectangle = FindXamlElementByName(previewControlOverlay, "PreviewPositionRectangle");
        var trimStartThumb = FindXamlElementByName(previewControlOverlay, "TrimStartThumb");
        var trimEndThumb = FindXamlElementByName(previewControlOverlay, "TrimEndThumb");
        var previewPlayPauseButton = FindXamlElementByName(previewControlOverlay, "PreviewPlayPauseButton");
        var previewPlayPauseIcon = FindXamlElementByName(previewPlayPauseButton, "PreviewPlayPauseIcon");

        Assert.Contains("AreTransportControlsEnabled=\"False\"", xaml);
        Assert.Contains("PreviewControlOverlay", xaml);
        Assert.Contains("PreviewTimelineCanvas", xaml);
        Assert.Contains("Background=\"Transparent\"", xaml);
        Assert.Contains("PreviewFullRangeRectangle", xaml);
        Assert.Contains("PreviewPositionRectangle", xaml);
        Assert.Contains("TrimSelectedRangeRectangle", xaml);
        Assert.Contains("TrimStartThumb", xaml);
        Assert.Contains("TrimEndThumb", xaml);
        Assert.Contains("PreviewCurrentTimeText", xaml);
        Assert.Contains("PreviewTotalTimeText", xaml);
        Assert.Contains("PreviewPlayPauseButton", xaml);
        Assert.Contains("PreviewPlayPauseIcon", xaml);
        Assert.Equal("False", (string?)previewPlayer.Attribute("AreTransportControlsEnabled"));
        Assert.Equal("Bottom", (string?)previewControlOverlay.Attribute("VerticalAlignment"));
        Assert.Equal("Collapsed", (string?)previewControlOverlay.Attribute("Visibility"));
        Assert.Equal("20", (string?)previewTimelineCanvas.Attribute("Height"));
        Assert.Equal("Transparent", (string?)previewTimelineCanvas.Attribute("Background"));
        Assert.Equal("3", (string?)previewFullRangeRectangle.Attribute("Height"));
        Assert.Equal("4", (string?)trimSelectedRangeRectangle.Attribute("Height"));
        Assert.Equal("12", (string?)previewPositionRectangle.Attribute("Height"));
        Assert.Equal("12", (string?)trimStartThumb.Attribute("Width"));
        Assert.Equal("12", (string?)trimEndThumb.Attribute("Width"));
        Assert.Equal("0", (string?)previewPlayPauseButton.Attribute("BorderThickness"));
        Assert.Equal("Play", (string?)previewPlayPauseIcon.Attribute("Symbol"));
        Assert.Equal("White", (string?)previewPlayPauseIcon.Attribute("Foreground"));
        Assert.Equal("PreviewTimelineCanvas_SizeChanged", (string?)previewTimelineCanvas.Attribute("SizeChanged"));
        Assert.Equal("PreviewTimelineCanvas_Tapped", (string?)previewTimelineCanvas.Attribute("Tapped"));
        Assert.Equal("TrimStartThumb_DragDelta", (string?)trimStartThumb.Attribute("DragDelta"));
        Assert.Equal("TrimEndThumb_DragDelta", (string?)trimEndThumb.Attribute("DragDelta"));
        Assert.DoesNotContain("TrimTimelineHost", xaml);
        Assert.DoesNotContain("TrimTimelineCanvas", xaml);
        Assert.DoesNotContain("TrimRangeText", xaml);
        Assert.Contains("_trimRange", code);
        Assert.Contains("_previewPlaybackTimer", code);
        Assert.Contains("SelectedTrimRange", code);
        Assert.Contains("InitializeTrimControls", code);
        Assert.Contains("PreviewTimelineCanvas_SizeChanged", code);
        Assert.Contains("TrimStartThumb_DragDelta", code);
        Assert.Contains("TrimEndThumb_DragDelta", code);
        Assert.Contains("MoveTrimThumb", code);
        Assert.Contains("UpdateTrimVisuals", code);
        Assert.Contains("TimeToPixels", code);
        Assert.Contains("PixelsToTime", code);
        Assert.Contains("PreviewTimelineCanvas_Tapped", code);
        Assert.Contains("PreviewPlayPauseButton_Click", code);
        Assert.Contains("PreviewPlayer.MediaPlayer.Play();", code);
        Assert.Contains("PreviewPlayer.MediaPlayer.Pause();", code);
        Assert.Contains("PreviewPlayer.MediaPlayer.Position", code);
        Assert.Contains("UpdatePreviewPlaybackVisuals", code);
        Assert.Contains("PreviewPositionRectangle", code);
        Assert.Contains("PreviewCurrentTimeText.Text", code);
        Assert.Contains("PreviewTotalTimeText.Text", code);
        Assert.Contains("PreviewPlayPauseIcon.Symbol = Symbol.Play;", code);
        Assert.Contains("PreviewPlayPauseIcon.Symbol = Symbol.Pause;", code);
        Assert.Contains("_isPreviewLoopPlaybackRequested", code);
        Assert.Contains("PreviewMediaPlayer_MediaEnded", code);
        Assert.Contains("EnsurePreviewStaysInTrimRange", code);
        Assert.Contains("RestartPreviewTrimLoop", code);
        Assert.Contains("KeepPreviewPositionInsideTrimRange", code);
        Assert.Contains("PreviewControlOverlay.Visibility = Visibility.Collapsed;", code);
        Assert.Contains("PreviewControlOverlay.Visibility = Visibility.Visible;", code);
        Assert.DoesNotContain("TrimTimelineCanvas", code);
        Assert.DoesNotContain("TrimRangeText", code);
        Assert.Contains("duration.TotalMinutes < 1", formatDurationMethod);
        Assert.Contains("duration.TotalSeconds:F1", formatDurationMethod);
        Assert.Contains("TrimThumbWidth = 12d", code);
        Assert.Contains("GetThumbCenter", code);
        Assert.Contains("GetThumbLeftFromCenter", code);
        Assert.Contains("SetTrimThumbCenter(TrimEndThumb, endCenter);", code);
        Assert.DoesNotContain("Canvas.SetLeft(TrimEndThumb, endLeft);", code);
        Assert.Contains("_trimRange.Duration", updateEstimateMethod);
        Assert.DoesNotContain("EstimateMp4Bytes(selection.Mp4Quality, _duration)", updateEstimateMethod);
        Assert.DoesNotContain("EstimateGifBytesRange(selection.GifQuality, _duration)", updateEstimateMethod);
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
    public void RecordingSavePicker_Uses_Open_Save_Window_As_Owner_Instead_Of_Hidden_Main_Window()
    {
        var pageCode = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var dialogCode = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));
        var pickSavePathMethod = ExtractMethod(pageCode, "private async Task<string?> PickSavePathAsync");
        var saveButtonMethod = ExtractMethod(dialogCode, "private void SaveRecordingButton_Click");

        Assert.Contains("source.SuggestedFileName", pageCode);
        Assert.Contains("source.VideoPath", pageCode);
        Assert.Contains("Window ownerWindow", pickSavePathMethod);
        Assert.Contains("new FileSavePicker(ownerWindow.AppWindow.Id)", pickSavePathMethod);
        Assert.DoesNotContain("AppServices.MainWindow is not { } window", pickSavePathMethod);
        Assert.DoesNotContain("WindowNative.GetWindowHandle(window)", pickSavePathMethod);
        Assert.DoesNotContain("InitializeWithWindow.Initialize", pickSavePathMethod);
        Assert.DoesNotContain("Close();", saveButtonMethod);
        Assert.Contains("SaveRecordingButton.IsEnabled = false;", saveButtonMethod);
        Assert.Contains("CancelRecordingSaveButton.IsEnabled = false;", saveButtonMethod);

        Assert.Contains("ownerWindow is RecordingSaveDialog recordingSaveDialog", pickSavePathMethod);
        Assert.Contains("PickSavePathWithTopmostSuspendedAsync", pickSavePathMethod);
        Assert.Contains("using (recordingSaveDialog.SuspendTopmostForModalDialog())", pageCode);
        Assert.Contains("SuspendTopmostForModalDialog", dialogCode);
        Assert.Contains("RestoreTopmostAfterModalDialog", dialogCode);
        Assert.Contains("SetAlwaysOnTop(false);", dialogCode);
        Assert.Contains("SetAlwaysOnTop(true);", dialogCode);
        Assert.Contains("presenter.IsAlwaysOnTop = isAlwaysOnTop;", dialogCode);
    }

    [Fact]
    // 저장 위치 선택을 취소하면 입력을 복원하고 배속 검증 결과로 저장 가능 여부를 다시 결정한다.
    public void RecordingSavePicker_Cancel_Keeps_Save_Window_Open_For_Another_Attempt()
    {
        var pageCode = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var dialogCode = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));
        var prepareMethod = ExtractMethod(pageCode, "private async Task<PreparedRecordingSave?> PrepareVideoEditSaveAsync");
        var restoreMethod = ExtractMethod(dialogCode, "public void RestoreAfterCanceledSavePathPicker");

        Assert.Contains("while (true)", prepareMethod);
        Assert.Contains("if (outputPath is null)", prepareMethod);
        Assert.Contains("dialog.RestoreAfterCanceledSavePathPicker();", prepareMethod);
        Assert.Contains("continue;", prepareMethod);
        var outputPathCancelIndex = prepareMethod.IndexOf("if (outputPath is null)", StringComparison.Ordinal);
        var closeAfterPickerIndex = prepareMethod.IndexOf("dialog.CloseAfterSavePathPicker();", StringComparison.Ordinal);
        var outputPathCancelBlock = prepareMethod[outputPathCancelIndex..closeAfterPickerIndex];
        Assert.DoesNotContain("DeletePreviewIfExists(dialog.PreviewPath)", outputPathCancelBlock);
        Assert.True(outputPathCancelIndex < closeAfterPickerIndex);

        Assert.Contains("_isSavePathPickerOpen = false;", restoreMethod);
        Assert.Contains("PlaybackSpeedTextBox.IsEnabled = true;", restoreMethod);
        Assert.Contains("UpdatePlaybackSpeedInputStatus();", restoreMethod);
        AssertAppearsBefore(restoreMethod, "_isSavePathPickerOpen = false;", "UpdatePlaybackSpeedInputStatus();");
        Assert.DoesNotContain("SaveRecordingButton.IsEnabled = true;", restoreMethod);
        Assert.Contains("CancelRecordingSaveButton.IsEnabled = true;", restoreMethod);
        Assert.Contains("_saveResultCompletion = null;", restoreMethod);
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
    // 외부 영상 열기를 원본 라이브러리 등록과 타임라인 편집창에 연결합니다.
    public void RecordingPage_Contains_Open_Existing_Mp4_Edit_Button()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("OpenExistingVideoEditButton", xaml);
        Assert.Contains("OpenExistingVideoEditButton_Click", xaml);
        Assert.Contains("영상 파일 편집", xaml);
        Assert.Contains("EditExistingMp4Async", code);
        Assert.Contains("FileOpenPicker", code);
        Assert.Contains(".mp4", code);
        Assert.Contains("CreateMediaMetadataProbe()", code);
        Assert.Contains("VideoEditorWindow.ReadExternalAssetAsync", code);
        Assert.Contains("AppServices.VideoLibrary.AddExternalAsync", code);
        Assert.Contains("VideoEditorWindow.ShowAsync", code);
    }

    [Fact]
    // 네이티브 저장 전환 후에도 기존 원본·출력·진행 창 연결을 확인합니다.
    public void RecordingPage_Does_Not_Delete_External_Mp4_After_Edit_Save()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var saveMethod = ExtractMethod(code, "private async Task SaveVideoEditSourceAsync");

        Assert.Contains("source.DeleteVideoAfterWorkflow", saveMethod);
        Assert.Contains("if (source.DeleteVideoAfterWorkflow)", saveMethod);
        Assert.Contains("AppServices.RecordingStore.DeleteIfExists(source.VideoPath);", saveMethod);
        Assert.DoesNotContain("TryDeleteTempVideo(source.VideoPath);", saveMethod);
        Assert.DoesNotContain("File.Delete(source.VideoPath)", saveMethod);
    }

    [Fact]
    // 네이티브 저장 전환 후에도 기존 원본·출력·진행 창 연결을 확인합니다.
    public void RecordingPage_Uses_Media_Input_Export_For_External_Mp4_With_Audio()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var buildMethod = ExtractMethod(code, "private static NativeRecordingExportRequest BuildNativeExportRequest");

        Assert.Contains("VideoEditSource source", buildMethod);
        Assert.Contains("source.IncludeAudio", buildMethod);
        Assert.Contains("source.DeleteVideoAfterWorkflow", buildMethod);
        Assert.Contains("audio = source.VideoPath", buildMethod);
        Assert.Contains("NativeRecordingExporter", code);
        Assert.Contains("selection.GifQuality", buildMethod);
    }

    [Fact]
    // 네이티브 저장 전환 후에도 기존 원본·출력·진행 창 연결을 확인합니다.
    public void RecordingPage_Uses_Encoded_Temp_Video_Instead_Of_RawVideo()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("CreateEncodedVideoPath()", code);
        Assert.Contains("StartEncodedVideoRecording", code);
        Assert.Contains("selection.Mp4Quality", code);
        Assert.Contains("selection.GifQuality", code);
        Assert.Contains("TryDeleteTempVideo", code);
        Assert.DoesNotContain("CreateRawVideoPath()", code);
        Assert.DoesNotContain("StartRawVideoRecording", code);
        Assert.DoesNotContain("TryDeleteRawVideo", code);
    }

    [Fact]
    public void AppServices_Creates_Realtime_Options_From_Profile_Policy()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "AppServices.cs"));
        var optionsMethod = ExtractMethod(
            code,
            "public static async Task<RealtimeRecordingEncodingOptions> CreateRealtimeEncodingOptionsAsync");

        Assert.Contains("CurrentSettings.RecordingQualityProfile", optionsMethod);
        Assert.Contains("RealtimeRecordingProfilePolicy.CreateOptions", optionsMethod);
        Assert.Contains("capabilities.SupportedEncoders", optionsMethod);
        Assert.Contains("useMediaFoundationHardwareEncoding: capabilities.SupportsHardwareEncoding", optionsMethod);
        Assert.Contains("사용 가능한 H.264 인코더", optionsMethod);
        Assert.Contains("throw new InvalidOperationException", optionsMethod);
        Assert.DoesNotContain("RealtimeRecordingBitratePolicy.RecommendVideoBitrateBitsPerSecond", optionsMethod);
    }

    [Fact]
    public void SettingsPage_Contains_Recording_Encoding_Profile_Selector()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml.cs"));

        Assert.Contains("RecordingQualityProfileComboBox", xaml);
        Assert.Contains("녹화 인코딩 프로필", xaml);
        Assert.Contains("표준", xaml);
        Assert.Contains("게임", xaml);
        Assert.Contains("저용량", xaml);
        Assert.Contains("고화질", xaml);
        Assert.Contains("Tag=\"Standard\"", xaml);
        Assert.Contains("Tag=\"Game\"", xaml);
        Assert.Contains("Tag=\"StorageSaver\"", xaml);
        Assert.Contains("Tag=\"HighQuality\"", xaml);
        Assert.Contains("RecordingQualityProfileComboBox_SelectionChanged", xaml);
        Assert.Contains("SelectRecordingQualityProfile", code);
        Assert.Contains("RecordingQualityProfileComboBox_SelectionChanged", code);
        Assert.Contains("TryParseRecordingQualityProfile", code);
        Assert.Contains("return false;", code);
        Assert.Contains("RecordingQualityProfile.Game", code);
    }

    [Fact]
    // 요청 시작에 읽은 오디오 설정을 각 실제 녹화 시도에만 전달합니다.
    public void RecordingPage_Starts_System_Audio_Only_When_Setting_Is_On()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("var settings = AppServices.CurrentSettings;", code);
        Assert.Contains("settings.IncludeSystemAudio", code);
        Assert.Contains("if (includeAudio) audio = await StartSystemAudioRecordingAsync(token);", code);
        Assert.Contains("StartSystemAudioRecordingAsync", code);
        Assert.Contains("AppServices.CreateSystemAudioRecorder()", code);
        Assert.Contains("_systemAudioSession", code);
        Assert.Contains("systemAudioSession.StartedAtUtc - session.StartedAtUtc", code);
    }

    [Fact]
    // 정상 녹음의 유효 경로와 시간차를 보관한 뒤에만 임시 오디오를 정리합니다.
    public void RecordingPage_Preserves_System_Audio_In_Library_Before_Cleanup()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var prepareMethod = ExtractMethod(code, "private async Task<PreparedRecordingSave?> PrepareVideoEditSaveAsync");
        var buildMethod = ExtractMethod(code, "private static NativeRecordingExportRequest BuildNativeExportRequest");
        var stopMethod = ExtractMethod(code, "private async Task StopRecordingAsync");

        Assert.Contains("var recordedAudioPath = systemAudioSession?.GetRecordedAudioPath();", stopMethod);
        Assert.Contains("AudioKind = recordedAudioPath is null ? VideoAudioKind.None : VideoAudioKind.Sidecar", stopMethod);
        Assert.Contains("AudioPath = recordedAudioPath", stopMethod);
        Assert.Contains("AudioOffset = recordedAudioPath is null ? TimeSpan.Zero : systemAudioStartOffset", stopMethod);
        var importIndex = stopMethod.IndexOf("await AppServices.VideoLibrary.ImportRecordingAsync", StringComparison.Ordinal);
        Assert.True(importIndex >= 0);
        Assert.True(stopMethod.IndexOf("DeleteSystemAudioIfExists(systemAudioPath);", importIndex, StringComparison.Ordinal) > importIndex);
        Assert.True(stopMethod.IndexOf("await StopSystemAudioRecordingAsync", StringComparison.Ordinal)
            < stopMethod.IndexOf("GetRecordedAudioPath()", StringComparison.Ordinal));
        Assert.Contains("string? systemAudioPath", prepareMethod);
        Assert.Contains("TimeSpan systemAudioStartOffset", prepareMethod);
        Assert.Contains("systemAudioPath", buildMethod);
        Assert.Contains("systemAudioStartOffset", buildMethod);
        Assert.Contains("selection.Format == RecordingSaveFormat.Gif", buildMethod);
        Assert.Contains("selection.Mp4Quality.IncludeSystemAudio", buildMethod);
        Assert.DoesNotContain("GetMethod", code);
        Assert.DoesNotContain("Invoke(", code);
    }

    [Fact]
    public void RecordingPage_Cleans_System_Audio_Wav_Temp_File()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var stopMethod = ExtractMethod(code, "private async Task StopRecordingAsync");

        Assert.Contains("DeleteSystemAudioIfExists(systemAudioPath);", stopMethod);
        Assert.Contains("StopSystemAudioRecordingBestEffortAsync", code);
        Assert.Contains("DeleteSystemAudioIfExists", code);
    }

    [Fact]
    public void RecordingPage_Updates_Last_Save_Folder_After_Successful_Save()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var saveMethod = ExtractMethod(code, "private async Task SaveVideoEditSourceAsync");

        Assert.Contains("UpdateLastRecordingSaveDirectory(preparedSave.OutputPath);", saveMethod);
        Assert.Contains("AppServices.LastRecordingSaveDirectory", code);
        Assert.Contains("OpenSaveFolderButton_Click", code);
        Assert.Contains("CanOpenRecordingSaveFolder", code);
    }

    [Fact]
    public void RecordingPage_Opens_Save_Folder_After_Successful_Save()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var saveMethod = ExtractMethod(code, "private async Task SaveVideoEditSourceAsync");

        Assert.Contains("UpdateLastRecordingSaveDirectory(preparedSave.OutputPath);", saveMethod);
        Assert.Contains("OpenRecordingSaveFolder(showMissingStatus: false);", saveMethod);
        Assert.Contains("private void OpenRecordingSaveFolder(bool showMissingStatus)", code);
        Assert.Contains("ProcessStartInfo", code);
        Assert.Contains("UseShellExecute = true", code);
    }

    [Fact]
    // 네이티브 저장 전환 후에도 기존 원본·출력·진행 창 연결을 확인합니다.
    public void RecordingPage_Shows_Save_Progress_Window_While_Final_Save_Runs()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var saveMethod = ExtractMethod(code, "private async Task SaveVideoEditSourceAsync");

        Assert.Contains("RecordingSaveProgressWindow", code);
        Assert.Contains("ShowSaveProgressWindow", code);
        Assert.Contains("CloseSaveProgressWindow", code);
        Assert.Contains("preparedSave.Request", saveMethod);
        Assert.Contains("progress => progressWindow.UpdateProgress(progress)", saveMethod);
        Assert.Contains(
            "await exporter.ExportAsync(preparedSave.Request, progress, CancellationToken.None);",
            saveMethod);
    }

    [Fact]
    // 최소 녹화 길이 검사는 보관소에 원본을 등록하기 전에 완료합니다.
    public void RecordingPage_Rejects_Recordings_Shorter_Than_Minimum_Trim_Duration()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var stopMethod = ExtractMethod(code, "private async Task StopRecordingAsync");

        var minimumDurationIndex = stopMethod.IndexOf("segment.Duration < RecordingTrimRange.MinimumDuration", StringComparison.Ordinal);
        var sourceIndex = stopMethod.IndexOf("AppServices.VideoLibrary.ImportRecordingAsync", StringComparison.Ordinal);

        Assert.True(minimumDurationIndex >= 0);
        Assert.True(sourceIndex >= 0);
        Assert.True(minimumDurationIndex < sourceIndex);
        Assert.Contains("SetStatus(", stopMethod[minimumDurationIndex..sourceIndex]);
        Assert.Contains("return;", stopMethod[minimumDurationIndex..sourceIndex]);
    }

    [Fact]
    // 원본 트림은 유지하면서 저장 진행 시간에는 배속 적용 길이를 사용한다.
    public void RecordingPage_Uses_Selected_Trim_Range_For_Final_Save_And_Progress()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));
        var dialogCode = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));
        var buildMethod = ExtractMethod(code, "private static NativeRecordingExportRequest BuildNativeExportRequest");
        var prepareMethod = ExtractMethod(code, "private async Task<PreparedRecordingSave?> PrepareVideoEditSaveAsync");
        var createSelectionMethod = ExtractMethod(dialogCode, "public RecordingSaveSelection CreateSelection");

        Assert.Contains("SelectedTrimRange", createSelectionMethod);
        Assert.Contains("selection.OutputDuration", prepareMethod);
        Assert.Contains("new PreparedRecordingSave(", prepareMethod);
        Assert.Contains("source.SourceFrameRate", prepareMethod);
        Assert.Contains("selection.TrimRange", buildMethod);
        Assert.Contains("selection.GifQuality", buildMethod);
        Assert.Contains("selection.GifQuality", buildMethod);
        Assert.Contains("selection.Mp4Quality.IncludeSystemAudio", buildMethod);
        Assert.Contains("NativeRecordingExporter", code);
        Assert.DoesNotContain("BuildMp4RemuxFromEncodedInputArgs(", code);
        Assert.Contains("selection.TrimRange", code);
    }

    // 직접 입력 배속에 확정 이벤트와 오류 안내가 연결되어 있는지 확인한다.
    [Fact]
    public void RecordingSaveDialog_Uses_Direct_Playback_Speed_Input_With_Explicit_Validation()
    {
        var document = XDocument.Load(FindAppFilePath("Views", "RecordingSaveDialog.xaml"));
        var input = FindXamlElementByName(document, "PlaybackSpeedTextBox");
        var error = FindXamlElementByName(document, "PlaybackSpeedErrorText");
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));

        Assert.Equal("TextBox", input.Name.LocalName);
        Assert.Equal("1.0", (string?)input.Attribute("Text"));
        Assert.Equal("PlaybackSpeedTextBox_KeyDown", (string?)input.Attribute("KeyDown"));
        Assert.Equal("PlaybackSpeedTextBox_LostFocus", (string?)input.Attribute("LostFocus"));
        Assert.Equal("Wrap", (string?)error.Attribute("TextWrapping"));
        Assert.Contains("TryCommitPlaybackSpeed()", ExtractMethod(code, "private void SaveRecordingButton_Click"));
        Assert.DoesNotContain("TryCommitPlaybackSpeed()", ExtractMethod(code, "private void PlaybackSpeedTextBox_TextChanged"));
        Assert.DoesNotContain("PlaybackSpeedTextBox.Text =", code);
        Assert.Contains("or TextBox", ExtractMethod(code, "private static bool IsInteractiveElement"));
        Assert.Contains("_isSavePathPickerOpen", ExtractMethod(code, "private void UpdatePlaybackSpeedInputStatus"));
        Assert.Contains("PlaybackSpeed = _playbackSpeed", ExtractMethod(code, "public RecordingSaveSelection CreateSelection"));
    }

    // 미디어 배속 확인과 출력 길이 기반 용량 계산 연결의 회귀를 확인한다.
    [Fact]
    public void RecordingSaveDialog_Verifies_Session_Speed_And_Estimates_Output_Duration()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));
        var apply = ExtractMethod(code, "private bool TryApplyPreviewPlaybackSpeed");
        var estimate = ExtractMethod(code, "private void UpdateEstimate");
        var detach = ExtractMethod(code, "private void DetachPreviewMediaEvents");

        Assert.Contains("IsSupportedPlaybackRateRange(speed, speed)", apply);
        Assert.Contains("session.PlaybackRate != speed", apply);
        Assert.Contains("RestorePreviewPlaybackSpeed(player)", apply);
        Assert.DoesNotContain("MediaPlayer.PlaybackRate", code);
        Assert.Contains("PlaybackRateChanged -=", detach);
        Assert.Contains("SupportedPlaybackRatesChanged -=", detach);
        Assert.Contains("MediaOpened -=", detach);
        Assert.Contains("outputDuration = selection.OutputDuration", estimate);
        Assert.Contains("EstimateMp4Bytes(selection.Mp4Quality, outputDuration)", estimate);
        Assert.Contains("EstimateGifBytesRange(selection.GifQuality, outputDuration)", estimate);
    }

    // 로딩 중 요청 배속의 길이 오류가 남지 않고 트림이나 프레임률 변경 때 입력을 다시 검증한다.
    [Fact]
    public void RecordingSaveDialog_Revalidates_Output_Duration_Without_Persisting_A_Media_Error()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "RecordingSaveDialog.xaml.cs"));
        var commit = ExtractMethod(code, "private bool CommitPreviewPlaybackSpeed");
        var durationValidation = commit[..commit.IndexOf("if (!TryApplyPreviewPlaybackSpeed", StringComparison.Ordinal)];
        var status = ExtractMethod(code, "private void UpdatePlaybackSpeedInputStatus");
        var read = ExtractMethod(code, "private bool TryReadPlaybackSpeed");
        var estimate = ExtractMethod(code, "private void UpdateEstimate");
        var trimChange = ExtractMethod(code, "private void UpdateTrimRangeFromThumbs");
        var optionChange = ExtractMethod(code, "private void SaveOption_SelectionChanged");
        var opened = ExtractMethod(code, "private void PreviewMediaPlayer_MediaOpened");

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RecordingPlaybackSpeedPolicy.CalculateOutputDuration(TimeSpan.FromMilliseconds(100), 2d, 30));
        Assert.Equal(TimeSpan.FromMilliseconds(500),
            RecordingPlaybackSpeedPolicy.CalculateOutputDuration(TimeSpan.FromSeconds(1), 2d, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RecordingPlaybackSpeedPolicy.CalculateOutputDuration(TimeSpan.FromSeconds(1), 2d, 1));
        Assert.Equal(TimeSpan.FromMilliseconds(500),
            RecordingPlaybackSpeedPolicy.CalculateOutputDuration(TimeSpan.FromSeconds(1), 2d, 2));
        Assert.Contains("CommitPreviewPlaybackSpeed(_pendingPlaybackSpeed)", opened);
        Assert.Contains("CalculateOutputDuration", durationValidation);
        Assert.Contains("UpdatePlaybackSpeedInputStatus();", durationValidation);
        Assert.DoesNotContain("_previewSpeedFailure =", durationValidation);
        Assert.DoesNotContain("_playbackSpeed =", durationValidation);
        Assert.DoesNotContain("_pendingPlaybackSpeed =", durationValidation);
        Assert.Contains("TryReadPlaybackSpeed", status);
        Assert.Contains("CalculateOutputDuration(_trimRange.Duration, speed, SelectedOutputFrameRate)", read);
        Assert.Contains("UpdatePlaybackSpeedInputStatus();", estimate);
        Assert.Contains("UpdateEstimate();", trimChange);
        Assert.Contains("UpdateEstimate();", optionChange);
        Assert.DoesNotContain("TryCommitPlaybackSpeed", trimChange);
        Assert.DoesNotContain("TryCommitPlaybackSpeed", optionChange);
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

    private static XElement FindXamlElementByName(XContainer container, string name)
    {
        XNamespace xamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

        return container
            .Descendants()
            .Single(element => (string?)element.Attribute(xamlNamespace + "Name") == name);
    }

    private static string ExtractMethod(string code, string signature)
    {
        var startIndex = code.IndexOf(signature, StringComparison.Ordinal);
        if (startIndex < 0)
        {
            throw new InvalidOperationException($"{signature} 메서드를 찾을 수 없습니다.");
        }

        var openingBraceIndex = code.IndexOf('{', startIndex);
        if (openingBraceIndex < 0)
        {
            throw new InvalidOperationException($"{signature} 메서드 본문을 찾을 수 없습니다.");
        }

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

    private static void AssertAppearsBefore(string text, string earlier, string later)
    {
        var earlierIndex = text.IndexOf(earlier, StringComparison.Ordinal);
        var laterIndex = text.IndexOf(later, StringComparison.Ordinal);

        Assert.True(earlierIndex >= 0);
        Assert.True(laterIndex >= 0);
        Assert.True(earlierIndex < laterIndex);
    }
}
