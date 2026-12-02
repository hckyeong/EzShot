namespace EzShot.Core.Tests.App;

public sealed class ImageEditorWindowLayoutTests
{
    [Fact]
    // 기본·추가 옵션의 자동 줄바꿈과 기존 결과창의 명령·분류·테마 계약을 확인합니다.
    public void ImageEditorWindow_UsesAdaptiveToolbarAndDarkSurface()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));

        Assert.DoesNotContain("VariableSizedWrapGrid", xaml);
        Assert.DoesNotContain("Height=\"120\"", xaml);
        Assert.Contains("HorizontalScrollMode=\"Enabled\"", xaml);
        Assert.Contains("x:Name=\"ToolPropertiesPanel\"", xaml);
        Assert.DoesNotContain("x:Name=\"ToolbarFirstRow\"", xaml);
        Assert.DoesNotContain("x:Name=\"ToolbarSecondRow\"", xaml);
        var document = System.Xml.Linq.XDocument.Parse(xaml);
        var properties = FindNamedElement(document, "ToolPropertiesPanel");
        var row = FindNamedElement(document, "ToolPropertiesRow");
        Assert.Equal("EditorOptionsPanel", row.Name.LocalName);
        Assert.Equal("Stretch", (string?)row.Attribute("HorizontalAlignment"));
        Assert.Empty(properties.Descendants().Where(element => element.Name.LocalName == "ScrollViewer"));
        foreach (var name in new[] { "CurrentToolText", "ColorPropertyPanel", "ThicknessPropertyPanel", "TextSizePropertyPanel", "CropActionPanel", "ToolDescriptionText" })
        {
            Assert.Same(row, FindNamedElement(document, name).Parent);
        }
        Assert.Same(properties, row.Parent);
        Assert.DoesNotContain("AdditionalToolPropertiesPanel", xaml);
        var ui = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.Ui.cs"));
        Assert.Contains("AddToolPropertyElement(panel);", ui);
        Assert.Contains("ToolPropertiesRow.Children.IndexOf(ToolDescriptionText)", ui);
        Assert.DoesNotContain("x:Name=\"ToolbarRow\"", xaml);
        Assert.Contains("x:Name=\"EditorCommandRow\"", xaml);
        Assert.Equal("NoWrap", (string?)FindNamedElement(document, "EditorAvailabilityText").Attribute("TextWrapping"));
        Assert.Contains("Grid.Row=\"1\"", xaml);
        Assert.Contains("Orientation=\"Horizontal\"", xaml);
        Assert.Contains("Spacing=\"8\"", xaml);
        Assert.Contains("Background=\"#202020\"", xaml);
        Assert.DoesNotContain("Background=\"#F6F8FB\"", xaml);
        Assert.DoesNotContain("Background=\"#F9FAFC\"", xaml);
        Assert.Contains("Foreground=\"#F4F4F5\"", xaml);
        Assert.DoesNotContain("새 캡처", xaml);
        Assert.DoesNotContain("Content=\"저장\"", xaml);
        Assert.DoesNotContain("Content=\"새 기록으로 적용\"", xaml);
    }

    [Fact]
    // 기존 결과창의 화면·기록·출력 계약을 새 세션 연결에서도 유지하는지 확인합니다.
    public void ImageEditorWindow_CentersImageSurfaceAndFitsToViewport()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = ReadEditorCode();

        Assert.Contains("HorizontalAlignment=\"Center\"", xaml);
        Assert.Contains("VerticalAlignment=\"Center\"", xaml);
        Assert.Contains("SizeChanged=\"EditorScrollViewer_SizeChanged\"", xaml);
        Assert.Contains("ApplyInitialFitZoom();", code);
        Assert.Contains("Math.Min(", code);
        Assert.Contains("availableWidth / Math.Max(1, _sourcePixelWidth)", code);
        Assert.Contains("availableHeight / Math.Max(1, _sourcePixelHeight)", code);
    }

    [Fact]
    // 기존 결과창의 화면·기록·출력 계약을 새 세션 연결에서도 유지하는지 확인합니다.
    public void ImageEditorWindow_KeepsDefaultWindowSizeForAllImageDimensions()
    {
        var code = ReadEditorCode();

        Assert.Contains("WindowSizingPolicy.GetImageEditorWindowSize(AppWindow)", code);
        Assert.DoesNotContain("new(1120, 760)", code);
        Assert.DoesNotContain("InitialWindowSize", code);
        Assert.DoesNotContain("ImageWindowExtraWidth", code);
        Assert.DoesNotContain("ImageWindowExtraHeight", code);
        Assert.DoesNotContain("ResizeWindowForSourceImage", code);
        Assert.DoesNotContain("_sourcePixelWidth +", code);
        Assert.DoesNotContain("_sourcePixelHeight +", code);
        Assert.DoesNotContain("AppWindow.Resize(new SizeInt32", code);
    }

    [Fact]
    // 캡처가 없는 화면에서도 클립보드 붙여넣기를 안내하고 로딩 후에는 안내를 숨깁니다.
    public void ImageEditorWindow_ShowsEmptyCanvasPlaceholderWhenNoCaptureIsSelected()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = ReadEditorCode();

        Assert.Contains("x:Name=\"EmptyCanvasPlaceholder\"", xaml);
        Assert.Contains("Text=\"Ctrl+V로 이미지를 붙여넣거나 캡처를 선택하세요.\"", xaml);
        Assert.Contains("EmptyCanvasPlaceholder.Visibility = Visibility.Visible;", code);
        Assert.Contains("EmptyCanvasPlaceholder.Visibility = Visibility.Collapsed;", code);
    }

    [Fact]
    // 기존 결과창의 화면·기록·출력 계약을 새 세션 연결에서도 유지하는지 확인합니다.
    public void HistoryPage_NoLongerOpensSeparateEditorOnDoubleClick()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "HistoryPage.xaml.cs"));

        Assert.DoesNotContain("HistoryListView_DoubleTapped", xaml);
        Assert.DoesNotContain("PreviewSurface_DoubleTapped", xaml);
        Assert.DoesNotContain("OpenSelectedItemInEditorAsync", code);
        Assert.DoesNotContain("ImageEditorWindow.OpenOrActivateAsync(item)", code);
    }

    [Fact]
    // 전체 출력은 확정 PNG를 사용하고 키보드 복사는 선택 영역 분기 경로로 연결되는지 검사합니다.
    public void ImageEditorWindow_CopiesAndSavesRenderedPng()
    {
        var code = ReadEditorCode();
        var copyMethod = ExtractMethod(code, "private async Task CopyCurrentEditToAsync(");
        var saveMethod = ExtractMethod(code, "private async Task SaveCurrentEditAsync()");
        var keyDownMethod = ExtractMethod(code, "private async void EditorUiRoot_KeyDown");

        Assert.Contains("CopyEditButton_Click", code);
        Assert.Contains("SaveEditButton_Click", code);
        Assert.Contains("RenderCurrentPng", code);
        Assert.Contains("TryBeginOutputAction()", copyMethod);
        Assert.Contains("TryBeginOutputAction()", saveMethod);
        Assert.Contains("EndOutputAction();", copyMethod);
        Assert.Contains("EndOutputAction();", saveMethod);
        Assert.Contains("CopyCurrentEditToAsync(AppServices.Clipboard.CopyPngAsync)", code);
        Assert.Contains("receivePng(RenderCurrentPng())", copyMethod);
        Assert.Contains("FileIO.WriteBytesAsync(file, RenderCurrentPng())", saveMethod);
        AssertAppearsBefore(copyMethod, "CommitInlineTextEdit();", "receivePng(RenderCurrentPng())");
        AssertAppearsBefore(saveMethod, "CommitInlineTextEdit();", "FileIO.WriteBytesAsync(file, RenderCurrentPng())");
        AssertAppearsBefore(ExtractMethod(code, "private byte[] RenderCurrentPng()"), "CommitInlineTextEdit();", "_session?.RenderPng()");
        AssertAppearsBefore(ExtractMethod(code, "private void CommitInlineTextEdit()"), "CompleteInlineTextEdit();", "CommitPendingEditInteractions();");
        Assert.DoesNotContain("_sourceItem.PngBytes", copyMethod);
        Assert.DoesNotContain("_sourceItem.PngBytes", saveMethod);
        Assert.Contains("await CopyImageFromShortcutToAsync(entireImage, AppServices.Clipboard.CopyPngAsync);", keyDownMethod);
        Assert.Contains("await SaveFromKeyboardShortcutAsync();", keyDownMethod);
        Assert.Contains("FileSavePicker", code);
        Assert.Contains("OpenSavedFolder", code);
    }

    [Fact]
    // 새 캔버스 생성과 달리 기존 편집 확정은 같은 기록을 갱신하는지 확인합니다.
    public void ImageEditorWindow_RemovesApplyAsNewHistoryFlow()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = ReadEditorCode();

        Assert.DoesNotContain("x:Name=\"ApplyEditButton\"", xaml);
        Assert.DoesNotContain("새 기록으로 적용", xaml);
        Assert.DoesNotContain("ApplyEditButton_Click", code);
        Assert.DoesNotContain("ApplyCurrentEditAsHistoryAsync", code);
        Assert.DoesNotContain("AppServices.History.Add", ExtractMethod(code, "private async Task<bool> CommitCurrentHistoryEditAsync()"));
        Assert.DoesNotContain("clipboardCopied: false", code);
    }

    [Fact]
    // 기존 결과창의 화면·기록·출력 계약을 새 세션 연결에서도 유지하는지 확인합니다.
    public void ImageEditorWindow_OpenLatest_ShowsEmptyIntegratedWindowWhenHistoryIsEmpty()
    {
        var code = ReadEditorCode();
        var method = ExtractMethod(code, "public static Task OpenOrActivateLatestAsync()");

        Assert.Contains("OpenOrActivateEmptyAsync()", method);
        Assert.Contains("new ImageEditorWindow(null)", code);
        Assert.Contains("ClearCurrentSourceItem();", code);
    }

    [Fact]
    // 새 캡처 표시도 현재 편집을 보관한 뒤 원본 연결을 교체하는지 확인합니다.
    public void ImageEditorWindow_OpenExisting_CommitsBeforeReplacingCurrentItem()
    {
        var code = ReadEditorCode();
        var openMethod = ExtractMethod(code, "public static async Task OpenOrActivateAsync");
        var switchMethod = ExtractMethod(code, "private async Task<bool> TrySwitchSourceItemAsync");

        Assert.Contains("await _current.TrySwitchSourceItemAsync(sourceItem)", openMethod);
        Assert.Contains("CommitCurrentHistoryEditAsync()", switchMethod);
        AssertAppearsBefore(switchMethod, "CommitCurrentHistoryEditAsync()", "SetSourceItem(sourceItem, restoreHistorySelection);");
    }

    [Fact]
    // 전환 확정은 확인창이나 새 기록 추가 없이 기존 기록의 편집 결과만 갱신합니다.
    public void ImageEditorWindow_HistorySwitchCommitsWithoutDiscardDialog()
    {
        var code = ReadEditorCode();
        var method = ExtractMethod(code, "private async Task<bool> CommitCurrentHistoryEditAsync()");
        Assert.Contains("CommitInlineTextEdit();", method);
        Assert.Contains("AppServices.History.UpdateEditedImage(item.Id, editedPng)", method);
        Assert.DoesNotContain("ContentDialog", method);
        Assert.DoesNotContain("AppServices.History.Add", method);
        Assert.DoesNotContain("ConfirmSwitchHistoryItemAsync", code);
    }

    [Fact]
    // 기존 결과창의 화면·기록·출력 계약을 새 세션 연결에서도 유지하는지 확인합니다.
    public void ImageEditorWindow_HistoryCollectionRefresh_DoesNotReplaceCurrentSource()
    {
        var code = ReadEditorCode();
        var collectionChangedMethod = ExtractMethod(code, "private void HistoryItems_CollectionChanged");
        var refreshMethod = ExtractMethod(code, "private void RefreshHistoryItems()");

        Assert.Contains("RefreshHistoryItems();", collectionChangedMethod);
        Assert.DoesNotContain("selectLatest: true", collectionChangedMethod);
        Assert.DoesNotContain("SetSourceItem(", refreshMethod);
    }

    [Fact]
    // 기존 결과창의 화면·기록·출력 계약을 새 세션 연결에서도 유지하는지 확인합니다.
    public void ImageEditorWindow_Preserves_RecentCapture_MultiSelection_When_Switching_Source()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = ReadEditorCode();
        var selectionChangedMethod = ExtractMethod(code, "private async void RecentCaptureListView_SelectionChanged");
        var setSourceMethod = ExtractMethod(code, "private void SetSourceItem(ScreenshotHistoryItem sourceItem, bool restoreHistorySelection = true)");

        Assert.Contains("SelectionMode=\"Extended\"", xaml);
        Assert.Contains("TrySwitchSourceItemAsync(entry.Item, restoreHistorySelection: false)", selectionChangedMethod);
        Assert.Contains("if (restoreHistorySelection)", setSourceMethod);
        AssertAppearsBefore(setSourceMethod, "if (restoreHistorySelection)", "RestoreHistorySelection(sourceItem.Id);");
    }

    [Fact]
    // 기존 결과창의 화면·기록·출력 계약을 새 세션 연결에서도 유지하는지 확인합니다.
    public void ImageEditorWindow_DeleteCurrentSource_ConfirmsPendingEditBeforeRemoval()
    {
        var code = ReadEditorCode();
        var deleteMethod = ExtractMethod(code, "private async Task DeleteHistoryItemsAsync");
        var confirmMethod = ExtractMethod(code, "private async Task<bool> ConfirmRemovingCurrentSourceIfNeededAsync");
        var keyDownMethod = ExtractMethod(code, "private async void EditorUiRoot_KeyDown");
        var deleteAllMethod = ExtractMethod(code, "private async void DeleteAllHistoryButton_Click");

        Assert.Contains("await ConfirmRemovingCurrentSourceIfNeededAsync(items)", deleteMethod);
        AssertAppearsBefore(deleteMethod, "await ConfirmRemovingCurrentSourceIfNeededAsync(items)", "AppServices.History.RemoveMany(items);");
        Assert.Contains("SelectAvailableHistoryAfterRemoval(items);", deleteMethod);
        Assert.Contains("HasPendingEdit()", confirmMethod);
        Assert.Contains("ConfirmDiscardHistoryItemAsync()", confirmMethod);
        Assert.Contains("await DeleteSelectedHistoryItemsAsync();", keyDownMethod);
        Assert.Contains("await DeleteHistoryItemsAsync(items);", deleteAllMethod);
    }

    [Fact]
    // 기존 결과창의 화면·기록·출력 계약을 새 세션 연결에서도 유지하는지 확인합니다.
    public void ImageEditorWindow_SaveAllHistory_Opens_Selected_Folder()
    {
        var code = ReadEditorCode();
        var saveAllMethod = ExtractMethod(code, "private async Task SaveAllHistoryAsync()");
        var openSavedFolderMethod = ExtractMethod(code, "private void OpenSavedFolder");

        Assert.Contains("TryBeginOutputAction()", saveAllMethod);
        Assert.Contains("EndOutputAction();", saveAllMethod);
        Assert.Contains("GetHistorySavePngBytes(item)", saveAllMethod);
        Assert.DoesNotContain("FileIO.WriteBytesAsync(file, item.PngBytes)", saveAllMethod);
        Assert.Contains("OpenFolder(folder.Path);", saveAllMethod);
        Assert.Contains("private void OpenFolder(string folderPath)", code);
        Assert.Contains("OpenFolder(directory);", openSavedFolderMethod);
    }

    [Fact]
    // 기존 결과창의 화면·기록·출력 계약을 새 세션 연결에서도 유지하는지 확인합니다.
    public void ImageEditorWindow_CtrlS_Saves_Selected_Captures_When_Multiple_RecentCaptures_Are_Selected()
    {
        var code = ReadEditorCode();
        var rootKeyDownMethod = ExtractMethod(code, "private async void EditorUiRoot_KeyDown");
        var shortcutMethod = ExtractMethod(code, "private async Task SaveFromKeyboardShortcutAsync()");
        var selectedSaveMethod = ExtractMethod(code, "private async Task SaveSelectedHistoryAsync");
        var selectedItemsMethod = ExtractMethod(code, "private ScreenshotHistoryItem[] GetSelectedHistoryItems()");

        Assert.Contains("await SaveFromKeyboardShortcutAsync();", rootKeyDownMethod);
        Assert.Contains("var selectedItems = GetSelectedHistoryItems();", shortcutMethod);
        Assert.Contains("selectedItems.Length > 1", shortcutMethod);
        Assert.Contains("await SaveSelectedHistoryAsync(selectedItems);", shortcutMethod);
        Assert.Contains("await SaveCurrentEditAsync();", shortcutMethod);
        Assert.Contains("RecentCaptureListView.SelectedItems", selectedItemsMethod);
        Assert.Contains("return _recentCaptures", selectedItemsMethod);
        Assert.Contains(".Where(entry => selectedEntries.Contains(entry))", selectedItemsMethod);
        Assert.Contains("selectedEntries.Contains(entry)", selectedItemsMethod);
        Assert.Contains("CommitInlineTextEdit();", selectedSaveMethod);
        Assert.Contains("FolderPicker", selectedSaveMethod);
        Assert.Contains("GetHistorySavePngBytes(item)", selectedSaveMethod);
        Assert.Contains("OpenFolder(folder.Path);", selectedSaveMethod);
        Assert.DoesNotContain("AppServices.History.Items.ToArray()", selectedSaveMethod);
    }

    [Fact]
    // 기존 결과창의 화면·기록·출력 계약을 새 세션 연결에서도 유지하는지 확인합니다.
    public void ImageEditorWindow_TopToolbarDoesNotExposeNewCapture()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = ReadEditorCode();

        Assert.DoesNotContain("x:Name=\"NewCaptureButton\"", xaml);
        Assert.DoesNotContain("NewCaptureButton_Click", code);
        Assert.DoesNotContain("ShowCapturePage();", code);
    }

    [Fact]
    // 기존 결과창의 화면·기록·출력 계약을 새 세션 연결에서도 유지하는지 확인합니다.
    public void CaptureAndRecordingHideImageEditorWindowDuringSensitiveOperations()
    {
        var capturePageCode = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));
        var recordingPageCode = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("ImageEditorWindow.HideForCaptureOrRecording();", capturePageCode);
        Assert.Contains("ImageEditorWindow.RestoreAfterCaptureOrRecording();", capturePageCode);
        Assert.Contains("ImageEditorWindow.HideForCaptureOrRecording();", recordingPageCode);
        Assert.Contains("ImageEditorWindow.RestoreAfterCaptureOrRecording();", recordingPageCode);
    }

    [Fact]
    // 기존 창의 공개 진입점과 비동기 로드 완료 확인 계약을 유지합니다.
    public void PublicWindowApiConfirmsCurrentImageAndLoadVersion()
    {
        var code = ReadEditorCode();
        foreach (var signature in new[] { "public static async Task OpenOrActivateAsync", "public static Task OpenOrActivateLatestAsync", "public static async Task<bool> OpenAndConfirmImageAsync", "public static nint CurrentWindowHandle", "public static IDisposable SuspendCurrentTopmostForModalDialog", "public static bool HideForCaptureOrRecording", "public static void RestoreAfterCaptureOrRecording" })
            Assert.Contains(signature, code);
        var confirm = ExtractMethod(code, "public static async Task<bool> OpenAndConfirmImageAsync");
        AssertAppearsBefore(confirm, "await OpenOrActivateAsync(sourceItem);", "await window._sourceImageLoadTask;");
        Assert.Contains("ReferenceEquals(_current, window)", confirm);
        Assert.Contains("window._sourceItem?.Id == sourceItem.Id", confirm);
        Assert.Contains("loadVersion == window._imageLoadVersion", confirm);
        Assert.Contains("window._session is not null", confirm);
    }

    [Fact]
    // 인라인 텍스트와 포인터 확정을 포함한 단일 ShareX 세션의 미리보기·출력 계약을 검사합니다.
    public void PreviewAndOutputUseOneShareXSession()
    {
        var code = ReadEditorCode();
        Assert.Contains("private ShareXEditorSession? _session;", code);
        foreach (var oldType in new[] { "ImageEditRenderService", "EzShot.Core.ImageEditing", "WorkingImageSnapshot", "_workingPngBytes", "_document" })
            Assert.DoesNotContain(oldType, code);
        var render = ExtractMethod(code, "private void RenderSession()");
        Assert.Contains("using var bitmap = _session.Render();", render);
        Assert.Contains("PresentBitmap(bitmap);", render);
        var output = ExtractMethod(code, "private byte[] RenderCurrentPng()");
        AssertAppearsBefore(output, "CommitInlineTextEdit();", "_session?.RenderPng()");
        var commit = ExtractMethod(code, "private void CommitInlineTextEdit()");
        AssertAppearsBefore(commit, "CompleteInlineTextEdit();", "CommitPendingEditInteractions();");
        var text = ExtractMethod(code, "private void CompleteInlineTextEdit()");
        AssertAppearsBefore(text, "!ReferenceEquals(session, _session)", "SetEditorOption(_inlineTextToolId + \".text\", content);");
        AssertAppearsBefore(text, "SetEditorOption(_inlineTextToolId + \".text\", content);", "session.PointerReleased(");
        Assert.Contains("_inlineComposing", text);
        Assert.Contains("_isClosed", text);
        Assert.Contains("session.Core.SelectedAnnotation?.Id != annotationId", text);
        var pointer = ExtractMethod(code, "private void CommitPendingEditInteractions()");
        Assert.Contains("if (_pointerActive)", pointer);
        AssertAppearsBefore(pointer, "_session?.PointerReleased(_lastPointerPoint);", "_pointerActive = false;");
        Assert.Contains("throw new InvalidOperationException", output);
        Assert.DoesNotContain("PngBytes =", code);
        Assert.DoesNotContain("AppServices.History.Add", output);
        // 도형·지우개·이력의 구현 문자열 검사는 ShareX 세션 상태 검사와 렌더링 픽셀 검사로 대체했습니다.
    }

    [Fact]
    // 빈 작업 구분을 복원하는 중에도 오래된 로드·이벤트가 현재 화면을 덮어쓰지 못합니다.
    public void SourceLoadsAndQueuedRendersCheckCurrentSession()
    {
        var code = ReadEditorCode();
        var load = ExtractMethod(code, "private async Task LoadSourceImageAsync");
        AssertAppearsBefore(load, "loadVersion != _imageLoadVersion", "new ShareXEditorSession(item.PngBytes, item.EditedPngBytes, item.OriginalIsEmptyCanvas)");
        AssertAppearsBefore(load, "_sourceItem?.Id != item.Id", "new ShareXEditorSession(item.PngBytes, item.EditedPngBytes, item.OriginalIsEmptyCanvas)");
        Assert.Contains("_isClosed", load);
        var change = ExtractMethod(code, "private void SessionChanged()");
        AssertAppearsBefore(change, "!ReferenceEquals(session, _session)", "RenderSession();");
        Assert.Contains("DispatcherQueue.TryEnqueue", change);
        var dispose = ExtractMethod(code, "private void DisposeSession()");
        Assert.Contains("CancelEffectPreview();", dispose);
        Assert.Contains("_session.Changed -= SessionChanged", dispose);
        Assert.Contains("_session.Dispose();", dispose);
        Assert.Contains("DisposeSession();", ExtractMethod(code, "private void ImageEditorWindow_Closed"));
    }

    [Fact]
    // 픽셀 선택과 채우기를 포함한 카탈로그의 모든 도구가 중복 없이 실제 엔진 메뉴로 연결됩니다.
    public void CatalogToolsAndGroupsSelectRealEngineTools()
    {
        var xaml = System.Xml.Linq.XDocument.Load(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var tools = xaml.Descendants().Where(element => (string?)element.Attribute("Click") == "EditorUiTool_Click").ToArray();
        Assert.Equal(EzShot.App.Views.ImageEditorUiCatalog.Tools.Count, tools.Length);
        Assert.Equal(EzShot.App.Views.ImageEditorUiCatalog.Tools.Select(tool => tool.Id).Order(), tools.Select(element => (string?)element.Attribute("Tag")).Order());
        Assert.Single(tools.Where(element => element.Name.LocalName == "ToggleButton"));
        Assert.Equal(EzShot.App.Views.ImageEditorUiCatalog.Groups.Count, xaml.Descendants().Count(element => element.Name.LocalName == "DropDownButton"));
        foreach (var group in EzShot.App.Views.ImageEditorUiCatalog.Groups)
        {
            var menu = FindNamedElement(xaml, group.Id + "ToolMenu");
            Assert.Equal(EzShot.App.Views.ImageEditorUiCatalog.GetToolsForGroup(group.Id).Select(tool => tool.Id), menu.Elements().Select(element => (string?)element.Attribute("Tag")));
            Assert.Equal("EditorToolMenu_Opening", (string?)menu.Attribute("Opening"));
            Assert.Equal("EditorToolMenu_Closed", (string?)menu.Attribute("Closed"));
        }
        var code = ReadEditorCode();
        var select = ExtractMethod(code, "private void SelectEditorUiTool");
        AssertAppearsBefore(select, "CancelPointerInteraction();", "_session?.SelectTool(id);");
        Assert.Contains("UpdateEditorUiProperties(definition);", select);
        Assert.DoesNotContain("SelectEditorUiTool(", ExtractMethod(code, "private void EditorToolMenu_Opening"));
        Assert.Contains("SelectEditorUiTool(DefaultUiToolId);", ExtractMethod(code, "private void InitializeEditorUi()"));
        Assert.Contains("private const string DefaultUiToolId = \"Select\";", code);
    }

    [Fact]
    // 비동기 채우기와 기존 포인터 입력이 엔진 좌표를 공유하고 캡처 손실은 취소로 연결됩니다.
    public void CanvasPointerEventsReachSessionAndPreservePan()
    {
        var code = ReadEditorCode();
        var xaml = System.Xml.Linq.XDocument.Load(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var surface = FindNamedElement(xaml, "ImageSurface");
        foreach (var suffix in new[] { "Moved", "Released", "Canceled", "CaptureLost" })
            Assert.Equal("ImageSurface_Pointer" + suffix, (string?)surface.Attribute("Pointer" + suffix));
        Assert.Equal("ImageSurface_UiPointerPressed", (string?)surface.Attribute("PointerPressed"));
        var pressed = ExtractMethod(code, "private async void ImageSurface_UiPointerPressed");
        Assert.Contains("PointerUpdateKind.MiddleButtonPressed", pressed);
        Assert.Contains("BeginScrollPan(e);", pressed);
        Assert.Contains("OriginalViewButton.IsChecked != true", pressed);
        Assert.Contains("_session.PointerPressed(_lastPointerPoint);", pressed);
        Assert.Contains("_session?.PointerMoved(_lastPointerPoint);", ExtractMethod(code, "private void ImageSurface_PointerMoved"));
        Assert.Contains("_session?.PointerReleased(", ExtractMethod(code, "private void ImageSurface_PointerReleased"));
        Assert.Contains("CancelPointerInteraction();", ExtractMethod(code, "private void ImageSurface_PointerCaptureLost"));
        Assert.Contains("_session?.CancelInteraction();", ExtractMethod(code, "private void CancelPointerInteraction()"));
        Assert.Contains("_session.Core.GetSelectionHandles()", ExtractMethod(code, "private void DrawSelectionHandles()"));
        Assert.Equal("False", (string?)FindNamedElement(xaml, "SelectionHandlesCanvas").Attribute("IsHitTestVisible"));
    }

    [Fact]
    // 입력기의 문자 편집을 보호하면서 선택 복사·전체 복사·이미지 묶음 붙여넣기를 연결합니다.
    public void KeyboardProtectsPropertyInputAndKeepsOutputAndEditingShortcuts()
    {
        var code = ReadEditorCode();
        Assert.Contains("IntegratedResultRoot.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(EditorUiRoot_KeyDown), true);", code);
        var keyboard = ExtractMethod(code, "private async void EditorUiRoot_KeyDown");
        AssertAppearsBefore(keyboard, "TryCloseOpenEditorSelectionPopup(e)", "IsUiPropertyInput(e.OriginalSource)");
        AssertAppearsBefore(keyboard, "IsUiPropertyInput(e.OriginalSource)", "await SaveFromKeyboardShortcutAsync();");
        Assert.Contains("await CopyImageFromShortcutToAsync(entireImage, AppServices.Clipboard.CopyPngAsync);", keyboard);
        Assert.Contains("GetAsyncKeyState(0x10)", ExtractMethod(keyboard, "else if (IsControlPressed() && e.Key == VirtualKey.C)"));
        Assert.Contains("_session.NudgeSelected(delta);", keyboard);
        Assert.DoesNotContain("_session?.CopySelected();", keyboard);
        Assert.Contains("await PasteImagesFromAsync(AppServices.Clipboard.ReadImagesAsync);", keyboard);
        Assert.Contains("_session?.Undo();", keyboard);
        Assert.Contains("_session?.Redo();", keyboard);
        Assert.Contains("_session?.DeleteSelected();", keyboard);
        AssertAppearsBefore(keyboard, "IsEventSourceWithinElement(e.OriginalSource, RecentCaptureListView)", "_session?.DeleteSelected();");
        var input = ExtractMethod(code, "private bool IsUiPropertyInput");
        foreach (var control in new[] { "ToolPropertiesPanel", "EffectSearchBox", "EffectPropertiesPanel" }) Assert.Contains(control, input);
        Assert.Contains("FocusManager.GetFocusedElement", input);
    }

    [Fact]
    // 픽셀 선택·팝업의 취소를 우선하며 일반 속성 입력기의 조기 반환보다 먼저 Esc 종료를 처리합니다.
    public void EscapeClosesPopupsBeforeCancelingTool()
    {
        var code = ReadEditorCode();
        var keyboard = ExtractMethod(code, "private async void EditorUiRoot_KeyDown");
        AssertAppearsBefore(keyboard, "TryCloseOpenEditorSelectionPopup(e)", "CancelPointerInteraction();");
        Assert.Contains("SelectEditorUiTool(DefaultUiToolId);", keyboard);
        AssertAppearsBefore(keyboard, "TryCloseOpenEditorSelectionPopup(e)", "Close();");
        AssertAppearsBefore(keyboard, "if (e.Handled)", "Close();");
        AssertAppearsBefore(keyboard, "Close();", "if (IsUiPropertyInput(e.OriginalSource))");
        AssertAppearsBefore(keyboard, "if (e.KeyStatus.WasKeyDown) return;", "Close();");
        Assert.Contains("var wasPointerInteractionActive = _pointerActive || _isScrollPanning || _pendingImageMove is not null;", keyboard);
        AssertAppearsBefore(keyboard, "var wasPointerInteractionActive", "CancelPointerInteraction();");
        AssertAppearsBefore(keyboard, "SelectEditorUiTool(DefaultUiToolId);", "else if (!wasPointerInteractionActive)");
        Assert.Contains("Close();", ExtractMethod(keyboard, "else if (!wasPointerInteractionActive)"));
        var popup = ExtractMethod(code, "private bool TryCloseOpenEditorSelectionPopup");
        Assert.Contains("TryCloseOpenEditorToolMenu()", popup);
        Assert.Contains("_dynamicUiComboBoxes.Any(TryCloseOpenComboBox)", popup);
        Assert.Contains("_suppressNextEscapeCloseFromEditorSelectionPopup = false;", popup);
        Assert.Contains("finally", popup);
        Assert.Contains("_isClosingEditorSelectionPopupFromRoot = false;", popup);
        Assert.Contains("FocusEditorRootForKeyboardShortcuts();", popup);
    }

    [Fact]
    // 자르기는 명시적 적용과 Enter에 연결하고 취소는 원본 복원 후 선택 도구로 돌아갑니다.
    public void CropAppliesOnlyThroughExplicitCommandAndCancelReturnsToSelect()
    {
        var code = ReadEditorCode();
        Assert.Contains("_session?.Execute(\"Crop\");", ExtractMethod(code, "private void CropApplyButton_Click"));
        var cancel = ExtractMethod(code, "private void CropCancelButton_Click");
        AssertAppearsBefore(cancel, "CancelPointerInteraction();", "SelectEditorUiTool(DefaultUiToolId);");
        Assert.Contains("FocusEditorRootForKeyboardShortcuts();", cancel);
        var keyboard = ExtractMethod(code, "private async void EditorUiRoot_KeyDown");
        Assert.Contains("e.Key == VirtualKey.Enter", keyboard);
        Assert.Contains("_session?.Execute(_selectedUiToolId);", keyboard);
        Assert.DoesNotContain("Execute(\"Crop\")", ExtractMethod(code, "private byte[] RenderCurrentPng()"));
        Assert.Contains("_session?.Reset();", ExtractMethod(code, "private void ResetEditButton_Click"));
    }

    [Fact]
    // 원본 보기는 별도 이미지 표시만 바꾸고 편집 세션과 저장 결과를 변경하지 않습니다.
    public void OriginalViewOnlyChangesDisplayAndDisablesEditing()
    {
        var code = ReadEditorCode();
        var original = ExtractMethod(code, "private void OriginalViewButton_Click");
        Assert.Contains("OriginalPreviewImage.Source = showOriginal ? _originalImage : null;", original);
        Assert.Contains("ToolSelectionPanel.IsEnabled = !showOriginal;", original);
        Assert.Contains("ToolPropertiesPanel.IsEnabled = !showOriginal;", original);
        Assert.Contains("SelectionHandlesCanvas.Visibility = ToUiVisibility(!showOriginal);", original);
        Assert.DoesNotContain("_session =", original);
        Assert.DoesNotContain("Reset()", original);
        Assert.DoesNotContain("OriginalViewButton", ExtractMethod(code, "private byte[] RenderCurrentPng()"));
    }

    [Fact]
    // 공통 효과 확정 경로도 취소·세션·리비전·요청 버전을 확인하고 적용과 취소를 구분합니다.
    public void EffectPreviewAndApplyAreVersionedAndCancelable()
    {
        var code = ReadEditorCode();
        var preview = ExtractMethod(code, "private async Task UpdateEffectPreviewAsync()");
        foreach (var guard in new[] { "cancellation.IsCancellationRequested", "version != _effectPreviewVersion", "!ReferenceEquals(session, _session)", "revision != session.Revision", "EditorEffectPanel.Visibility != Visibility.Visible" })
            AssertAppearsBefore(preview, guard, "PresentBitmap(result);");
        Assert.Contains("PreviewEffectAsync", preview);
        Assert.Contains("PreviewCommandAsync", preview);
        Assert.Contains("await ApplySelectedEffectAsync();", ExtractMethod(code, "private async void EffectApplyButton_Click"));
        var apply = ExtractMethod(code, "private async Task<bool> ApplySelectedEffectCoreAsync()");
        Assert.Contains("session.ApplyEffectAsync", apply);
        Assert.Contains("ReferenceEquals(session, _session)", apply);
        Assert.Contains("CancelEffectPreview();", ExtractMethod(code, "private void CloseEditorEffectPanel()"));
        Assert.Contains("RenderSession();", ExtractMethod(code, "private void CloseEditorEffectPanel()"));
        var xaml = System.Xml.Linq.XDocument.Load(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        Assert.Equal("EffectApplyButton_Click", (string?)FindNamedElement(xaml, "EffectApplyButton").Attribute("Click"));
        Assert.Contains("EffectListView.ItemsSource = ShareXEffectCatalog.All;", code);
    }

    [Fact]
    // 저장 선택기 취소 시 쓰지 않고 최상위 속성과 출력 동작 잠금을 복구합니다.
    public void SavePickerCancellationRestoresWindowAndOutputState()
    {
        var code = ReadEditorCode();
        var save = ExtractMethod(code, "private async Task SaveCurrentEditAsync()");
        Assert.Contains("using (SuspendTopmostForModalDialog())", save);
        AssertAppearsBefore(save, "if (file is null)", "FileIO.WriteBytesAsync(file, RenderCurrentPng())");
        Assert.Contains("저장이 취소되었습니다.", save);
        Assert.Contains("finally", save);
        Assert.Contains("EndOutputAction();", save);
        Assert.Contains("RestoreTopmostAfterModalDialog", code);
        Assert.Contains("FocusEditorRootForKeyboardShortcuts();", code);
    }

    [Fact]
    // 캡처 중 숨김과 복원은 같은 결과창에 적용하며 세션은 폐기하지 않습니다.
    public void CaptureHideAndRestorePreserveCurrentSession()
    {
        var code = ReadEditorCode();
        var hide = ExtractMethod(code, "public static bool HideForCaptureOrRecording()");
        var restore = ExtractMethod(code, "public static void RestoreAfterCaptureOrRecording()");
        Assert.Contains("_current.AppWindow.Hide();", hide);
        Assert.Contains("_isHiddenForCaptureOrRecording = true;", hide);
        Assert.Contains("_current.AppWindow.Show(true);", restore);
        Assert.Contains("_current.Activate();", restore);
        Assert.Contains("_isHiddenForCaptureOrRecording = false;", restore);
        Assert.DoesNotContain("DisposeSession", hide + restore);
        Assert.DoesNotContain("new ImageEditorWindow", hide + restore);
    }

    // 새로 분리된 모든 창 부분 파일을 읽어 실제 연결을 검사합니다.
    private static string ReadEditorCode()
    {
        var directory = Path.GetDirectoryName(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"))!;
        return string.Join("\n", Directory.GetFiles(directory, "ImageEditorWindow*.cs").OrderBy(path => path).Select(File.ReadAllText));
    }

    // 실제 XAML에서 지정된 이름의 요소를 하나만 찾습니다.
    private static System.Xml.Linq.XElement FindNamedElement(System.Xml.Linq.XDocument document, string name) =>
        Assert.Single(document.Descendants().Where(element => (string?)element.Attribute(System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == name));

    // 검사 실행 위치에 상관없이 저장소의 앱 파일을 찾습니다.
    private static string FindAppFilePath(params string[] relativePathParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var path = Path.Combine(new[] { directory.FullName, "src", "EzShot.App" }.Concat(relativePathParts).ToArray());
            if (File.Exists(path)) return path;
            directory = directory.Parent;
        }
        throw new FileNotFoundException(Path.Combine(relativePathParts));
    }

    // 중괄호 본문을 추출하여 해당 UI 동작의 연결과 보호 조건만 검사합니다.
    private static string ExtractMethod(string code, string signature)
    {
        int start = code.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{signature} 메서드를 찾을 수 없습니다.");
        int opening = code.IndexOf('{', start);
        Assert.True(opening >= 0, $"{signature} 메서드 본문을 찾을 수 없습니다.");
        int depth = 0;
        for (int index = opening; index < code.Length; index++)
        {
            if (code[index] == '{') depth++;
            else if (code[index] == '}' && --depth == 0) return code[start..(index + 1)];
        }
        throw new InvalidOperationException($"{signature} 메서드 본문을 찾을 수 없습니다.");
    }

    // 보호 조건이 쓰기나 출력보다 먼저 실행되는지 검사합니다.
    private static void AssertAppearsBefore(string text, string first, string second)
    {
        int firstIndex = text.IndexOf(first, StringComparison.Ordinal);
        int secondIndex = text.IndexOf(second, StringComparison.Ordinal);
        Assert.True(firstIndex >= 0, $"{first} 문자열을 찾을 수 없습니다.");
        Assert.True(secondIndex >= 0, $"{second} 문자열을 찾을 수 없습니다.");
        Assert.True(firstIndex < secondIndex, $"{first} 문자열이 {second} 문자열보다 먼저 나와야 합니다.");
    }
}
