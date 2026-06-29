namespace EzShot.Core.Tests.App;

public sealed class ImageEditorWindowLayoutTests
{
    [Fact]
    public void ImageEditRenderService_RendersAnnotationsTextAndCrop()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "ImageEditRenderService.cs"));

        Assert.Contains("public sealed class ImageEditRenderService", code);
        Assert.Contains("RenderPng", code);
        Assert.Contains("ImageEditDocument", code);
        Assert.Contains("Graphics.FromImage", code);
        Assert.Contains("SmoothingMode.AntiAlias", code);
        Assert.Contains("DrawStroke", code);
        Assert.Contains("DrawRectangle", code);
        Assert.Contains("DrawEllipse", code);
        Assert.Contains("DrawArrow", code);
        Assert.Contains("DrawText", code);
        Assert.Contains("CropBitmap", code);
        Assert.Contains("ImageEditTool.PixelEraser", code);
        Assert.Contains("CompositingMode.SourceCopy", code);
        Assert.Contains("graphics.Restore(state);", code);
        Assert.Contains("ImageFormat.Png", code);
    }

    [Fact]
    public void ImageEditRenderService_IsolatesPixelEraserGraphicsState()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "ImageEditRenderService.cs"));
        var eraserMethod = ExtractMethod(code, "private static void DrawPixelEraser");

        Assert.Contains("var state = graphics.Save();", eraserMethod);
        Assert.Contains("graphics.CompositingMode = CompositingMode.SourceCopy;", eraserMethod);
        Assert.Contains("graphics.Restore(state);", eraserMethod);
        Assert.DoesNotContain("graphics.CompositingMode = CompositingMode.SourceOver;", eraserMethod);
        AssertAppearsBefore(eraserMethod, "var state = graphics.Save();", "graphics.CompositingMode = CompositingMode.SourceCopy;");
        AssertAppearsBefore(eraserMethod, "graphics.CompositingMode = CompositingMode.SourceCopy;", "graphics.DrawLines(pen, points);");
        AssertAppearsBefore(eraserMethod, "graphics.DrawLines(pen, points);", "graphics.Restore(state);");
    }

    [Fact]
    public void ImageEditorWindow_ContainsToolbarCanvasAndActions()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

        Assert.Contains("x:Class=\"EzShot.App.Views.ImageEditorWindow\"", xaml);
        Assert.Contains("x:Name=\"IntegratedResultRoot\"", xaml);
        Assert.Contains("x:Name=\"IntegratedToolBar\"", xaml);
        Assert.DoesNotContain("x:Name=\"NewCaptureButton\"", xaml);
        Assert.DoesNotContain("x:Name=\"ToolbarSaveEditButton\"", xaml);
        Assert.DoesNotContain("x:Name=\"ToolbarCopyEditButton\"", xaml);
        Assert.Contains("x:Name=\"ResetEditButton\"", xaml);
        Assert.Contains("x:Name=\"EditorWorkspaceGrid\"", xaml);
        Assert.Contains("x:Name=\"RecentCapturePanel\"", xaml);
        Assert.Contains("x:Name=\"RecentCaptureListView\"", xaml);
        Assert.Contains("x:Name=\"RecentCaptureThumbnail\"", xaml);
        Assert.Contains("x:Name=\"SaveAllHistoryButton\"", xaml);
        Assert.Contains("x:Name=\"DeleteAllHistoryButton\"", xaml);
        Assert.Contains("x:Name=\"WindowTitleBar\"", xaml);
        Assert.DoesNotContain("x:Name=\"ToolSelector\"", xaml);
        Assert.DoesNotContain("x:Name=\"ThicknessSlider\"", xaml);
        Assert.DoesNotContain("x:Name=\"TextInputBox\"", xaml);
        Assert.DoesNotContain("x:Name=\"EditToolSelector\"", xaml);
        Assert.Contains("x:Name=\"DrawToolSelector\"", xaml);
        Assert.Contains("x:Name=\"ShapeToolSelector\"", xaml);
        Assert.Contains("x:Name=\"EraserToolSelector\"", xaml);
        Assert.DoesNotContain("Content=\"그리기\"", xaml);
        Assert.DoesNotContain("Content=\"도형\"", xaml);
        Assert.DoesNotContain("Content=\"지우개\"", xaml);
        Assert.Contains("Content=\"펜\"", xaml);
        Assert.Contains("Content=\"형광펜\"", xaml);
        Assert.Contains("Content=\"사각형\"", xaml);
        Assert.Contains("Content=\"원형\"", xaml);
        Assert.Contains("Content=\"화살표\"", xaml);
        Assert.Contains("Content=\"픽셀 지우개\"", xaml);
        Assert.Contains("Content=\"획 지우개\"", xaml);
        Assert.Contains("Content=\"자르기\"", xaml);
        Assert.Contains("Content=\"텍스트\"", xaml);
        Assert.DoesNotContain("x:Name=\"PenToolButton\"", xaml);
        Assert.DoesNotContain("x:Name=\"HighlighterToolButton\"", xaml);
        Assert.DoesNotContain("x:Name=\"RectangleToolButton\"", xaml);
        Assert.DoesNotContain("x:Name=\"ArrowToolButton\"", xaml);
        Assert.DoesNotContain("x:Name=\"PixelEraserToolButton\"", xaml);
        Assert.DoesNotContain("x:Name=\"StrokeEraserToolButton\"", xaml);
        Assert.Contains("x:Name=\"CropToolButton\"", xaml);
        Assert.Contains("x:Name=\"TextToolButton\"", xaml);
        Assert.Contains("x:Name=\"ColorSelector\"", xaml);
        Assert.Contains("x:Name=\"ThicknessComboBox\"", xaml);
        Assert.Contains("x:Name=\"TextSizeComboBox\"", xaml);
        AssertAppearsBefore(xaml, "x:Name=\"DrawToolSelector\"", "x:Name=\"ColorSelector\"");
        AssertAppearsBefore(xaml, "x:Name=\"ShapeToolSelector\"", "x:Name=\"ColorSelector\"");
        AssertAppearsBefore(xaml, "x:Name=\"EraserToolSelector\"", "x:Name=\"ColorSelector\"");
        AssertAppearsBefore(xaml, "x:Name=\"ColorSelector\"", "x:Name=\"ThicknessComboBox\"");
        AssertAppearsBefore(xaml, "x:Name=\"ThicknessComboBox\"", "x:Name=\"TextSizeComboBox\"");
        Assert.Contains("x:Name=\"ImageSurface\"", xaml);
        Assert.Contains("x:Name=\"SourceImage\"", xaml);
        Assert.Contains("x:Name=\"RenderedEditPreviewImage\"", xaml);
        Assert.Contains("x:Name=\"DrawingCanvas\"", xaml);
        Assert.Contains("x:Name=\"CropHandleCanvas\"", xaml);
        Assert.Contains("x:Name=\"CropPreviewImage\"", xaml);
        Assert.Contains("x:Name=\"EditorInputCanvas\"", xaml);
        Assert.Contains("x:Name=\"InlineTextBox\"", xaml);
        AssertAppearsBefore(xaml, "x:Name=\"EditorInputCanvas\"", "x:Name=\"InlineTextBox\"");
        Assert.DoesNotContain("x:Name=\"ApplyEditButton\"", xaml);
        Assert.Contains("x:Name=\"CopyEditButton\"", xaml);
        Assert.Contains("x:Name=\"SaveEditButton\"", xaml);
        Assert.Contains("OpenOrActivateAsync", code);
        Assert.Contains("OpenOrActivateLatestAsync", code);
        Assert.Contains("RefreshHistoryItems", code);
        Assert.Contains("RecentCaptureListView_SelectionChanged", code);
        Assert.DoesNotContain("NotifyCollectionChangedAction.Add", code);
        Assert.Contains("LoadThumbnailAsync", code);
        Assert.Contains("public BitmapImage Thumbnail", code);
        Assert.Contains("DeleteSelectedHistoryItems", code);
        Assert.Contains("ClearCurrentSourceItem", code);
        Assert.Contains("SaveAllHistoryAsync", code);
        Assert.Contains("ApplyIntegratedTitleBar();", code);
        Assert.Contains("ImageEditDocument", code);
        Assert.Contains("ImageEditRenderService", code);
        Assert.Contains("ApplyInitialFitZoom", code);
        Assert.Contains("ToolSelector_SelectionChanged", code);
        Assert.Contains("PointerUpdateKind.MiddleButtonPressed", code);
        Assert.Contains("BeginScrollPan", code);
        Assert.Contains("UpdateCropFromHandle", code);
        Assert.Contains("BeginInlineTextEdit", code);
        Assert.Contains("CommitInlineTextEdit", code);
        Assert.Contains("ToolButton_Click", code);
        Assert.Contains("CommitPendingEditInteractions", code);
        Assert.Contains("CommitPendingEditInteractions();", code);
        Assert.Contains("ApplyImageSurfaceZoom(1d);", code);
        Assert.Contains("EditorInputCanvas.Width = ImageSurface.Width;", code);
        Assert.Contains("EditorInputCanvas.Height = ImageSurface.Height;", code);
        Assert.Contains("_imageLoadVersion", code);
        Assert.Contains("QueueLoadSourceImage", code);
        Assert.Contains("loadVersion != _imageLoadVersion || _sourceItem is null || item.Id != _sourceItem.Id", code);
        Assert.Contains("UpdateRenderedEditPreviewImageAsync", code);
        Assert.Contains("|| _sourceItem is null", code);
        Assert.Contains("|| sourceItemId != _sourceItem.Id", code);
        Assert.Contains("CommitActiveCropEdit", code);
        Assert.DoesNotContain("NewCaptureButton_Click", code);
        Assert.Contains("ResetEditButton_Click", code);
    }

    [Fact]
    public void ImageEditorWindow_UsesTwoRowToolbarAndDarkSurface()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));

        Assert.DoesNotContain("VariableSizedWrapGrid", xaml);
        Assert.Contains("Height=\"120\"", xaml);
        Assert.Contains("x:Name=\"ToolbarFirstRow\"", xaml);
        Assert.Contains("x:Name=\"ToolbarSecondRow\"", xaml);
        Assert.Contains("Grid.Row=\"1\"", xaml);
        Assert.Contains("Orientation=\"Horizontal\"", xaml);
        Assert.Contains("RowSpacing=\"8\"", xaml);
        Assert.Contains("Background=\"#202020\"", xaml);
        Assert.DoesNotContain("Background=\"#F6F8FB\"", xaml);
        Assert.DoesNotContain("Background=\"#F9FAFC\"", xaml);
        Assert.Contains("Foreground=\"#F4F4F5\"", xaml);
        Assert.DoesNotContain("새 캡처", xaml);
        Assert.DoesNotContain("Content=\"저장\"", xaml);
        Assert.DoesNotContain("Content=\"새 기록으로 적용\"", xaml);
    }

    [Fact]
    public void ImageEditorWindow_CentersImageSurfaceAndFitsToViewport()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

        Assert.Contains("HorizontalAlignment=\"Center\"", xaml);
        Assert.Contains("VerticalAlignment=\"Center\"", xaml);
        Assert.Contains("SizeChanged=\"EditorScrollViewer_SizeChanged\"", xaml);
        Assert.Contains("ApplyInitialFitZoom();", code);
        Assert.Contains("Math.Min(", code);
        Assert.Contains("availableWidth / Math.Max(1, _sourcePixelWidth)", code);
        Assert.Contains("availableHeight / Math.Max(1, _sourcePixelHeight)", code);
    }

    [Fact]
    public void ImageEditorWindow_KeepsDefaultWindowSizeForAllImageDimensions()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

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
    public void ImageEditorWindow_ShowsEmptyCanvasPlaceholderWhenNoCaptureIsSelected()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

        Assert.Contains("x:Name=\"EmptyCanvasPlaceholder\"", xaml);
        Assert.Contains("Text=\"캡처 기록이 없습니다.\"", xaml);
        Assert.Contains("EmptyCanvasPlaceholder.Visibility = Visibility.Visible;", code);
        Assert.Contains("EmptyCanvasPlaceholder.Visibility = Visibility.Collapsed;", code);
    }

    [Fact]
    public void ImageEditorWindow_RecordsPointerInputForAllTools()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

        Assert.Contains("ImageSurface_PointerPressed", code);
        Assert.Contains("ImageSurface_PointerMoved", code);
        Assert.Contains("ImageSurface_PointerReleased", code);
        Assert.Contains("MapPointerToImagePoint", code);
        Assert.Contains("MapImageToSurfacePoint", code);
        Assert.Contains("CreateOperationFromActivePoints", code);
        Assert.Contains("ImageEditOperation.CreateStroke", code);
        Assert.Contains("ImageEditOperation.CreateRectangle", code);
        Assert.Contains("ImageEditOperation.CreateEllipse", code);
        Assert.Contains("ImageEditOperation.CreateArrow", code);
        Assert.Contains("ImageEditOperation.CreateText", code);
        Assert.Contains("_document.SetCropRect", code);
        Assert.Contains("_document.RemoveOperation", code);
        Assert.Contains("RedrawOperations", code);
    }

    [Fact]
    public void ImageEditorWindow_SkipsInvalidShapePreviewWithoutCrashing()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var redrawMethod = ExtractMethod(code, "private void RedrawOperations");
        var activePreviewMethod = ExtractMethod(code, "private void DrawActivePreviewOperation");
        var tryPreviewMethod = ExtractMethod(code, "private bool TryCreateOperationFromPreviewPoints");

        Assert.Contains("DrawActivePreviewOperation(previewPoints);", redrawMethod);
        Assert.Contains("TryCreateOperationFromPreviewPoints(previewPoints, out var previewOperation)", activePreviewMethod);
        Assert.Contains("DrawPreviewOperation(previewOperation);", activePreviewMethod);
        Assert.DoesNotContain("DrawPreviewOperation(CreateOperationFromPreviewPoints(previewPoints));", redrawMethod);
        Assert.Contains("catch (ArgumentException)", tryPreviewMethod);
        Assert.Contains("operation = null;", tryPreviewMethod);
        Assert.Contains("return false;", tryPreviewMethod);
    }

    [Fact]
    public void ImageEditorWindow_CommitsActiveDrawingBeforeToolSwitchOrCaptureLoss()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var selectToolMethod = ExtractMethod(code, "private void SelectTool");
        var cancelPointerMethod = ExtractMethod(code, "private void CancelPointerInteraction()");

        Assert.Contains("CommitActiveDrawingIfPossible();", code);
        AssertAppearsBefore(selectToolMethod, "CommitActiveDrawingIfPossible();", "_currentTool = tool;");
        Assert.Contains("CommitActiveDrawingIfPossible();", cancelPointerMethod);
        Assert.Contains("_document.AddOperation(CreateOperationFromPoints", code);
    }

    [Fact]
    public void ImageEditorWindow_IgnoresToolSelectorEventsDuringXamlInitialization()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var constructor = ExtractMethod(code, "private ImageEditorWindow(ScreenshotHistoryItem? sourceItem)");
        var selectorHandler = ExtractMethod(code, "private void ToolSelector_SelectionChanged");

        Assert.Contains("private bool _isWindowInitialized;", code);
        AssertAppearsBefore(constructor, "InitializeComponent();", "_isWindowInitialized = true;");
        Assert.Contains("if (!_isWindowInitialized || _isToolSelectorUpdateInternal)", selectorHandler);
        AssertAppearsBefore(selectorHandler, "if (!_isWindowInitialized || _isToolSelectorUpdateInternal)", "TrySelectToolFromComboBoxItem(item);");
    }

    [Fact]
    public void ImageEditorWindow_UsesManualSurfaceZoomInsteadOfScrollViewerZoomMode()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

        Assert.DoesNotContain("ZoomMode=\"Enabled\"", xaml);
        Assert.DoesNotContain("MinZoomFactor", xaml);
        Assert.Contains("PointerWheelChanged=\"ImageSurface_PointerWheelChanged\"", xaml);
        Assert.Contains("private double _imageZoom = 1d;", code);
        Assert.Contains("ApplyImageSurfaceZoom", code);
        Assert.Contains("ImageSurface.Width = _sourcePixelWidth * _imageZoom;", code);
        Assert.Contains("ImageSurface.Height = _sourcePixelHeight * _imageZoom;", code);
        Assert.Contains("10 / Math.Max(MinimumImageZoom, _imageZoom)", code);
        Assert.DoesNotContain("EditorScrollViewer.ZoomFactor", code);
        Assert.DoesNotContain("ChangeView(null, null, (float)", code);
    }

    [Fact]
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
    public void ImageEditorWindow_CopiesAndSavesRenderedPng()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var copyMethod = ExtractMethod(code, "private async Task CopyCurrentEditAsync()");
        var saveMethod = ExtractMethod(code, "private async Task SaveCurrentEditAsync()");
        var keyDownMethod = ExtractMethod(code, "private async void EditorWindowRoot_KeyDown");

        Assert.Contains("CopyEditButton_Click", code);
        Assert.Contains("SaveEditButton_Click", code);
        Assert.Contains("RenderCurrentPng", code);
        Assert.Contains("TryBeginOutputAction()", copyMethod);
        Assert.Contains("TryBeginOutputAction()", saveMethod);
        Assert.Contains("EndOutputAction();", copyMethod);
        Assert.Contains("EndOutputAction();", saveMethod);
        Assert.Contains("AppServices.Clipboard.CopyPngAsync(RenderCurrentPng())", copyMethod);
        Assert.Contains("FileIO.WriteBytesAsync(file, RenderCurrentPng())", saveMethod);
        Assert.Contains("CommitPendingEditInteractions();", ExtractMethod(code, "private byte[] RenderCurrentPng()"));
        Assert.DoesNotContain("_sourceItem.PngBytes", copyMethod);
        Assert.DoesNotContain("_sourceItem.PngBytes", saveMethod);
        Assert.Contains("await CopyCurrentEditAsync();", keyDownMethod);
        Assert.Contains("await SaveFromKeyboardShortcutAsync();", keyDownMethod);
        Assert.Contains("FileSavePicker", code);
        Assert.Contains("OpenSavedFolder", code);
    }

    [Fact]
    public void ImageEditorWindow_RemovesApplyAsNewHistoryFlow()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

        Assert.DoesNotContain("x:Name=\"ApplyEditButton\"", xaml);
        Assert.DoesNotContain("새 기록으로 적용", xaml);
        Assert.DoesNotContain("ApplyEditButton_Click", code);
        Assert.DoesNotContain("ApplyCurrentEditAsHistoryAsync", code);
        Assert.DoesNotContain("AppServices.History.Add", code);
        Assert.DoesNotContain("clipboardCopied: false", code);
    }

    [Fact]
    public void ImageEditorWindow_OpenLatest_ShowsEmptyIntegratedWindowWhenHistoryIsEmpty()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var method = ExtractMethod(code, "public static Task OpenOrActivateLatestAsync()");

        Assert.Contains("OpenOrActivateEmptyAsync()", method);
        Assert.Contains("new ImageEditorWindow(null)", code);
        Assert.Contains("ClearCurrentSourceItem();", code);
    }

    [Fact]
    public void ImageEditorWindow_OpenExisting_ConfirmsBeforeReplacingCurrentItem()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var openMethod = ExtractMethod(code, "public static async Task OpenOrActivateAsync");
        var switchMethod = ExtractMethod(code, "private async Task<bool> TrySwitchSourceItemAsync");

        Assert.Contains("await _current.TrySwitchSourceItemAsync(sourceItem)", openMethod);
        Assert.Contains("ConfirmSwitchHistoryItemAsync()", switchMethod);
        AssertAppearsBefore(switchMethod, "ConfirmSwitchHistoryItemAsync()", "SetSourceItem(sourceItem);");
    }

    [Fact]
    public void ImageEditorWindow_HistorySwitchDiscardDialogDoesNotApplyNewHistory()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var method = ExtractMethod(code, "private async Task<bool> ConfirmSwitchHistoryItemAsync()");

        Assert.Contains("PrimaryButtonText = \"버리기\"", method);
        Assert.Contains("CloseButtonText = \"취소\"", method);
        Assert.Contains("return result == ContentDialogResult.Primary;", method);
        Assert.DoesNotContain("SecondaryButtonText", method);
        Assert.DoesNotContain("새 기록으로 적용", method);
        Assert.DoesNotContain("ApplyCurrentEditAsHistoryAsync", method);
        Assert.DoesNotContain("ContentDialogResult.Secondary", method);
    }

    [Fact]
    public void ImageEditorWindow_HistoryCollectionRefresh_DoesNotReplaceCurrentSource()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var collectionChangedMethod = ExtractMethod(code, "private void HistoryItems_CollectionChanged");
        var refreshMethod = ExtractMethod(code, "private void RefreshHistoryItems()");

        Assert.Contains("RefreshHistoryItems();", collectionChangedMethod);
        Assert.DoesNotContain("selectLatest: true", collectionChangedMethod);
        Assert.DoesNotContain("SetSourceItem(", refreshMethod);
    }

    [Fact]
    public void ImageEditorWindow_Preserves_RecentCapture_MultiSelection_When_Switching_Source()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var selectionChangedMethod = ExtractMethod(code, "private async void RecentCaptureListView_SelectionChanged");
        var setSourceMethod = ExtractMethod(code, "private void SetSourceItem(ScreenshotHistoryItem sourceItem, bool restoreHistorySelection = true)");

        Assert.Contains("SelectionMode=\"Extended\"", xaml);
        Assert.Contains("SetSourceItem(entry.Item, restoreHistorySelection: false);", selectionChangedMethod);
        Assert.Contains("if (restoreHistorySelection)", setSourceMethod);
        AssertAppearsBefore(setSourceMethod, "if (restoreHistorySelection)", "RestoreHistorySelection(sourceItem.Id);");
    }

    [Fact]
    public void ImageEditorWindow_DeleteCurrentSource_ConfirmsPendingEditBeforeRemoval()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var deleteMethod = ExtractMethod(code, "private async Task DeleteHistoryItemsAsync");
        var confirmMethod = ExtractMethod(code, "private async Task<bool> ConfirmRemovingCurrentSourceIfNeededAsync");
        var keyDownMethod = ExtractMethod(code, "private async void EditorWindowRoot_KeyDown");
        var deleteAllMethod = ExtractMethod(code, "private async void DeleteAllHistoryButton_Click");

        Assert.Contains("await ConfirmRemovingCurrentSourceIfNeededAsync(items)", deleteMethod);
        AssertAppearsBefore(deleteMethod, "await ConfirmRemovingCurrentSourceIfNeededAsync(items)", "AppServices.History.RemoveMany(items);");
        Assert.Contains("SelectAvailableHistoryAfterRemoval(items);", deleteMethod);
        Assert.Contains("HasPendingEdit()", confirmMethod);
        Assert.Contains("ConfirmSwitchHistoryItemAsync()", confirmMethod);
        Assert.Contains("await DeleteSelectedHistoryItemsAsync();", keyDownMethod);
        Assert.Contains("await DeleteHistoryItemsAsync(items);", deleteAllMethod);
    }

    [Fact]
    public void ImageEditorWindow_SaveAllHistory_Opens_Selected_Folder()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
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
    public void ImageEditorWindow_CtrlS_Saves_Selected_Captures_When_Multiple_RecentCaptures_Are_Selected()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var rootKeyDownMethod = ExtractMethod(code, "private async void EditorWindowRoot_KeyDown");
        var inlineKeyDownMethod = ExtractMethod(code, "private async void InlineTextBox_KeyDown");
        var shortcutMethod = ExtractMethod(code, "private async Task SaveFromKeyboardShortcutAsync()");
        var selectedSaveMethod = ExtractMethod(code, "private async Task SaveSelectedHistoryAsync");
        var selectedItemsMethod = ExtractMethod(code, "private ScreenshotHistoryItem[] GetSelectedHistoryItems()");

        Assert.Contains("await SaveFromKeyboardShortcutAsync();", rootKeyDownMethod);
        Assert.Contains("await SaveFromKeyboardShortcutAsync();", inlineKeyDownMethod);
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
    public void ImageEditorWindow_InlineTextShortcutsCopyAndSaveEditedImage()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var method = ExtractMethod(code, "private async void InlineTextBox_KeyDown");

        Assert.Contains("InlineTextBox.AddHandler(UIElement.KeyDownEvent", code);
        Assert.DoesNotContain("EditableTextBox_KeyDown", code);
        Assert.DoesNotContain("KeyDown=\"InlineTextBox_KeyDown\"", File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml")));
        Assert.Contains("IsControlPressed() && e.Key == VirtualKey.C", method);
        Assert.Contains("await CopyCurrentEditAsync();", method);
        Assert.Contains("IsControlPressed() && e.Key == VirtualKey.S", method);
        Assert.Contains("await SaveFromKeyboardShortcutAsync();", method);
    }

    [Fact]
    public void ImageEditorWindow_CropSelectionDoesNotCommitDefaultCropOnRender()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var updateCropMethod = ExtractMethod(code, "private void UpdateCropFromHandle");
        var commitCropMethod = ExtractMethod(code, "private void CommitActiveCropEdit()");
        var renderMethod = ExtractMethod(code, "private byte[] RenderCurrentPng()");

        Assert.Contains("private bool _hasUncommittedCropEdit;", code);
        Assert.Contains("_hasUncommittedCropEdit = true;", updateCropMethod);
        Assert.Contains("_hasUncommittedCropEdit", commitCropMethod);
        Assert.Contains("CommitPendingEditInteractions();", renderMethod);
        Assert.DoesNotContain("if (_editingCropRect is { } cropRect)", commitCropMethod);
    }

    [Fact]
    public void ImageEditorWindow_CropEnterMovesFocusAndGuardsCropButtonReentry()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var toolButtonMethod = ExtractMethod(code, "private void ToolButton_Click");
        var keyDownMethod = ExtractMethod(code, "private async void EditorWindowRoot_KeyDown");
        var applyMethod = ExtractMethod(code, "private async Task ApplyCropEditFromKeyboardAsync()");
        var focusMethod = ExtractMethod(code, "private void FocusEditorRootForKeyboardShortcuts()");

        Assert.Contains("private bool _isApplyingCropFromKeyboard;", code);
        Assert.Contains("IntegratedResultRoot.Focus(FocusState.Programmatic);", focusMethod);
        Assert.Contains("_isApplyingCropFromKeyboard", toolButtonMethod);
        Assert.Contains("sender is ToggleButton { Tag: string pendingTag }", toolButtonMethod);
        Assert.Contains("pendingTag == nameof(ImageEditTool.Crop)", toolButtonMethod);
        Assert.Contains("return;", toolButtonMethod);
        AssertAppearsBefore(toolButtonMethod, "pendingTag == nameof(ImageEditTool.Crop)", "SelectTool(tool);");
        AssertAppearsBefore(toolButtonMethod, "return;", "SelectTool(tool);");
        Assert.Contains("SelectTool(tool);", toolButtonMethod);
        Assert.Contains("FocusEditorRootForKeyboardShortcuts();", toolButtonMethod);
        AssertAppearsBefore(toolButtonMethod, "SelectTool(tool);", "FocusEditorRootForKeyboardShortcuts();");
        Assert.Contains("FocusEditorRootForKeyboardShortcuts();", keyDownMethod);
        AssertAppearsBefore(keyDownMethod, "FocusEditorRootForKeyboardShortcuts();", "await ApplyCropEditFromKeyboardAsync();");
        Assert.Contains("_isApplyingCropFromKeyboard = true;", applyMethod);
        Assert.Contains("finally", applyMethod);
        Assert.Contains("_isApplyingCropFromKeyboard = false;", applyMethod);
        AssertAppearsBefore(applyMethod, "_isApplyingCropFromKeyboard = true;", "try");
        AssertAppearsBefore(applyMethod, "try", "PushWorkingImageUndoSnapshot(clearCrop: true);");
        AssertAppearsBefore(applyMethod, "if (!await LoadWorkingImageAsync(croppedPngBytes, cropLoadVersion, cropSourceItemId))", "finally");
        AssertAppearsBefore(applyMethod, "finally", "_isApplyingCropFromKeyboard = false;");
        Assert.Contains("SelectTool(DefaultEditTool);", applyMethod);
        Assert.Contains("FocusEditorRootForKeyboardShortcuts();", applyMethod);
        AssertAppearsBefore(applyMethod, "SelectTool(DefaultEditTool);", "FocusEditorRootForKeyboardShortcuts();");
    }

    [Fact]
    public void ImageEditorWindow_CropModeEnterAppliesAndEscapeCancels()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var keyDownMethod = ExtractMethod(code, "private async void EditorWindowRoot_KeyDown");
        var applyMethod = ExtractMethod(code, "private async Task ApplyCropEditFromKeyboardAsync()");
        var cancelMethod = ExtractMethod(code, "private void CancelCropEditFromKeyboard()");
        var isCropEditActiveMethod = ExtractMethod(code, "private bool IsCropEditActive()");
        var renderMethod = ExtractMethod(code, "private byte[] RenderCurrentPng()");

        Assert.Contains("e.Key == VirtualKey.Enter && _currentTool == ImageEditTool.Crop", keyDownMethod);
        Assert.Contains("await ApplyCropEditFromKeyboardAsync();", keyDownMethod);
        Assert.Contains("IsCropEditActive()", keyDownMethod);
        Assert.Contains("CancelCropEditFromKeyboard();", keyDownMethod);
        Assert.Contains("_hasUncommittedCropEdit = true;", applyMethod);
        Assert.Contains("CommitActiveCropEdit();", applyMethod);
        Assert.Contains("_workingPngBytes = croppedPngBytes;", applyMethod);
        Assert.Contains("if (!await LoadWorkingImageAsync(croppedPngBytes, cropLoadVersion, cropSourceItemId))", applyMethod);
        Assert.Contains("_document = new ImageEditDocument();", applyMethod);
        Assert.Contains("SelectTool(DefaultEditTool);", applyMethod);
        Assert.Contains("_hasUncommittedCropEdit = false;", cancelMethod);
        Assert.Contains("_editingCropRect = null;", cancelMethod);
        Assert.Contains("SelectTool(DefaultEditTool);", cancelMethod);
        Assert.Contains("_currentTool == ImageEditTool.Crop", isCropEditActiveMethod);
        Assert.Contains("_editingCropRect is not null", isCropEditActiveMethod);
        Assert.Contains("_isCropDragging", isCropEditActiveMethod);
        Assert.Contains("_workingPngBytes", renderMethod);
    }

    [Fact]
    public void ImageEditorWindow_TextModeEscapeReturnsToPenBeforeClosingWindow()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var keyDownMethod = ExtractMethod(code, "private async void EditorWindowRoot_KeyDown");
        var cancelTextToolMethod = ExtractMethod(code, "private void CancelTextToolFromKeyboard()");

        Assert.Contains("CancelTextToolFromKeyboard();", keyDownMethod);
        AssertAppearsBefore(keyDownMethod, "CancelTextToolFromKeyboard();", "Close();");
        Assert.Contains("_currentTool != ImageEditTool.Text", cancelTextToolMethod);
        Assert.Contains("SelectTool(DefaultEditTool);", cancelTextToolMethod);
        Assert.Contains("FocusEditorRootForKeyboardShortcuts();", cancelTextToolMethod);
        AssertAppearsBefore(cancelTextToolMethod, "SelectTool(DefaultEditTool);", "FocusEditorRootForKeyboardShortcuts();");
    }

    [Fact]
    public void ImageEditorWindow_CropEnterStoresWorkingImageUndoSnapshotBeforeReplacingPng()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var applyMethod = ExtractMethod(code, "private async Task ApplyCropEditFromKeyboardAsync()");
        var snapshotMethod = ExtractMethod(code, "private void PushWorkingImageUndoSnapshot");
        var captureMethod = ExtractMethod(code, "private WorkingImageSnapshot CaptureWorkingImageSnapshot");

        Assert.Contains("private readonly Stack<WorkingImageSnapshot> _workingImageUndoStack = new();", code);
        Assert.Contains("private readonly Stack<WorkingImageSnapshot> _workingImageRedoStack = new();", code);
        Assert.Contains("PushWorkingImageUndoSnapshot(clearCrop: true);", applyMethod);
        AssertAppearsBefore(applyMethod, "PushWorkingImageUndoSnapshot(clearCrop: true);", "CommitActiveCropEdit();");
        AssertAppearsBefore(applyMethod, "PushWorkingImageUndoSnapshot(clearCrop: true);", "_workingPngBytes = croppedPngBytes;");
        Assert.Contains("_document.CloneWithUndoHistoryWithoutCrop()", captureMethod);
        Assert.Contains("_document.CloneWithHistory()", captureMethod);
        Assert.Contains("_workingImageRedoStack.Clear();", snapshotMethod);
    }

    [Fact]
    public void ImageEditorWindow_CropEnterExitsCropModeAfterAppliedCropLoads()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var applyMethod = ExtractMethod(code, "private async Task ApplyCropEditFromKeyboardAsync()");

        Assert.Contains("_document = new ImageEditDocument();", applyMethod);
        Assert.Contains("_editingCropRect = null;", applyMethod);
        Assert.Contains("_isCropDragging = false;", applyMethod);
        Assert.Contains("_hasUncommittedCropEdit = false;", applyMethod);
        Assert.Contains("if (!await LoadWorkingImageAsync(croppedPngBytes, cropLoadVersion, cropSourceItemId))", applyMethod);
        Assert.Contains("SelectTool(DefaultEditTool);", applyMethod);
        AssertAppearsBefore(applyMethod, "if (!await LoadWorkingImageAsync(croppedPngBytes, cropLoadVersion, cropSourceItemId))", "SelectTool(DefaultEditTool);");
    }

    [Fact]
    public void ImageEditorWindow_UndoAndRedoRestoreAppliedCropWorkingImageSnapshots()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var undoButtonMethod = ExtractMethod(code, "private async void UndoButton_Click");
        var redoButtonMethod = ExtractMethod(code, "private async void RedoButton_Click");
        var keyDownMethod = ExtractMethod(code, "private async void EditorWindowRoot_KeyDown");
        var undoMethod = ExtractMethod(code, "private async Task UndoAsync()");
        var redoMethod = ExtractMethod(code, "private async Task RedoAsync()");
        var restoreMethod = ExtractMethod(code, "private async Task RestoreWorkingImageSnapshotAsync");

        Assert.Contains("await UndoAsync();", undoButtonMethod);
        Assert.Contains("await RedoAsync();", redoButtonMethod);
        Assert.Contains("await UndoAsync();", keyDownMethod);
        Assert.Contains("await RedoAsync();", keyDownMethod);
        Assert.Contains("_workingImageUndoStack.Count > 0", undoMethod);
        Assert.Contains("_workingImageRedoStack.Push(CaptureWorkingImageSnapshot());", undoMethod);
        Assert.Contains("await RestoreWorkingImageSnapshotAsync(_workingImageUndoStack.Pop());", undoMethod);
        Assert.Contains("_workingImageRedoStack.Count > 0", redoMethod);
        Assert.Contains("_workingImageUndoStack.Push(CaptureWorkingImageSnapshot());", redoMethod);
        Assert.Contains("await RestoreWorkingImageSnapshotAsync(_workingImageRedoStack.Pop());", redoMethod);
        Assert.Contains("_workingPngBytes = snapshot.PngBytes.ToArray();", restoreMethod);
        Assert.Contains("_document = snapshot.Document.CloneWithHistory();", restoreMethod);
        Assert.Contains("_editingCropRect = null;", restoreMethod);
        Assert.Contains("var restoreLoadVersion = ++_imageLoadVersion;", restoreMethod);
        Assert.Contains("var restoreSourceItemId = _sourceItem?.Id;", restoreMethod);
        Assert.Contains("if (!await LoadWorkingImageAsync(_workingPngBytes, restoreLoadVersion, restoreSourceItemId))", restoreMethod);
        Assert.Contains("SelectTool(DefaultEditTool);", restoreMethod);
    }

    [Fact]
    public void ImageEditorWindow_CropApplyGuardsAsyncImageLoadAgainstSourceSwitch()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var applyMethod = ExtractMethod(code, "private async Task ApplyCropEditFromKeyboardAsync()");

        Assert.Contains("var cropLoadVersion = ++_imageLoadVersion;", applyMethod);
        Assert.Contains("var cropSourceItemId = _sourceItem?.Id;", applyMethod);
        Assert.Contains("if (!await LoadWorkingImageAsync(croppedPngBytes, cropLoadVersion, cropSourceItemId))", applyMethod);
        AssertAppearsBefore(applyMethod, "var cropLoadVersion = ++_imageLoadVersion;", "var croppedPngBytes = _renderService.RenderPng");
    }

    [Fact]
    public void ImageEditorWindow_WorkingImageUndoHistoryResetsWhenSourceChanges()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var setSourceMethod = ExtractMethod(code, "private void SetSourceItem(ScreenshotHistoryItem sourceItem, bool restoreHistorySelection = true)");
        var clearSourceMethod = ExtractMethod(code, "private void ClearCurrentSourceItem()");
        var resetMethod = ExtractMethod(code, "private async void ResetEditButton_Click");
        var clearHistoryMethod = ExtractMethod(code, "private void ClearWorkingImageHistory()");

        Assert.Contains("ClearWorkingImageHistory();", setSourceMethod);
        Assert.Contains("ClearWorkingImageHistory();", clearSourceMethod);
        Assert.Contains("ClearWorkingImageHistory();", resetMethod);
        Assert.Contains("_workingPngBytes = _sourceItem.PngBytes.ToArray();", resetMethod);
        Assert.Contains("var resetLoadVersion = ++_imageLoadVersion;", resetMethod);
        Assert.Contains("var resetSourceItemId = _sourceItem.Id;", resetMethod);
        Assert.Contains("if (!await LoadWorkingImageAsync(_workingPngBytes, resetLoadVersion, resetSourceItemId))", resetMethod);
        Assert.Contains("_workingImageUndoStack.Clear();", clearHistoryMethod);
        Assert.Contains("_workingImageRedoStack.Clear();", clearHistoryMethod);
    }

    [Fact]
    public void ImageEditorWindow_LoadWorkingImageCanBeGuardedByCurrentSourceAndVersion()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var method = ExtractMethod(code, "private async Task<bool> LoadWorkingImageAsync");

        Assert.Contains("int? loadVersion = null", method);
        Assert.Contains("Guid? sourceItemId = null", method);
        Assert.Contains("loadVersion is not null && loadVersion.Value != _imageLoadVersion", method);
        Assert.Contains("sourceItemId is not null && (_sourceItem is null || sourceItemId.Value != _sourceItem.Id)", method);
        Assert.Contains("return false;", method);
        Assert.Contains("return true;", method);
    }

    [Fact]
    public void ImageEditorWindow_InitialLoadSeedsWorkingPngBeforeQueueingImageDecode()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var constructor = ExtractMethod(code, "private ImageEditorWindow(ScreenshotHistoryItem? sourceItem)");

        Assert.Contains("_workingPngBytes = sourceItem.PngBytes;", constructor);
        AssertAppearsBefore(constructor, "_workingPngBytes = sourceItem.PngBytes;", "QueueLoadSourceImage(sourceItem);");
    }

    [Fact]
    public void ImageEditorWindow_RenderPreviewUsesCurrentWorkingPngSnapshot()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var method = ExtractMethod(code, "private async Task UpdateRenderedEditPreviewImageAsync");

        Assert.Contains("var sourcePngBytes = _workingPngBytes.ToArray();", method);
        Assert.DoesNotContain("var sourcePngBytes = _sourceItem.PngBytes;", method);
    }

    [Fact]
    public void ImageEditorWindow_KeyboardShortcutsReceiveHandledKeyEvents()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var constructor = ExtractMethod(code, "private ImageEditorWindow(ScreenshotHistoryItem? sourceItem)");

        Assert.DoesNotContain("KeyDown=\"EditorWindowRoot_KeyDown\"", xaml);
        Assert.Contains("IntegratedResultRoot.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(EditorWindowRoot_KeyDown), true);", constructor);
    }

    [Fact]
    public void ImageEditorWindow_RootKeyboardHandlerSkipsInlineTextEventsAlreadyHandledByTextBox()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var keyDownMethod = ExtractMethod(code, "private async void EditorWindowRoot_KeyDown");
        var inlineEventMethod = ExtractMethod(code, "private bool IsInlineTextInputEvent");
        var sourceWithinTextBoxMethod = ExtractMethod(code, "private bool IsEventSourceWithinInlineTextBox");
        var elementCheckMethod = ExtractMethod(code, "private static bool IsEventSourceWithinElement");

        Assert.Contains("IsInlineTextInputEvent(e)", keyDownMethod);
        AssertAppearsBefore(keyDownMethod, "IsInlineTextInputEvent(e)", "e.Key == VirtualKey.Enter && _currentTool == ImageEditTool.Crop");
        Assert.Contains("InlineTextBox.Visibility != Visibility.Visible", inlineEventMethod);
        Assert.Contains("InlineTextBox.FocusState != FocusState.Unfocused", inlineEventMethod);
        Assert.Contains("IsEventSourceWithinInlineTextBox(e.OriginalSource)", inlineEventMethod);
        AssertAppearsBefore(inlineEventMethod, "IsEventSourceWithinInlineTextBox(e.OriginalSource)", "_inlineTextPoint is null");
        Assert.Contains("IsEventSourceWithinElement(source, InlineTextBox)", sourceWithinTextBoxMethod);
        Assert.DoesNotContain("_editableTextOverlays", sourceWithinTextBoxMethod);
        Assert.Contains("VisualTreeHelper.GetParent", elementCheckMethod);
    }

    [Fact]
    public void ImageEditorWindow_EscapeClosesEditorSelectionPopupsBeforeWindow()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var constructor = ExtractMethod(code, "private ImageEditorWindow(ScreenshotHistoryItem? sourceItem)");
        var keyDownMethod = ExtractMethod(code, "private async void EditorWindowRoot_KeyDown");
        var registerMethod = ExtractMethod(code, "private void RegisterEditorSelectionComboBoxes");
        var registerComboBoxMethod = ExtractMethod(code, "private void RegisterEditorSelectionComboBox(");
        var openedMethod = ExtractMethod(code, "private void EditorSelectionComboBox_DropDownOpened");
        var closedMethod = ExtractMethod(code, "private void EditorSelectionComboBox_DropDownClosed");
        var selectionChangedMethod = ExtractMethod(code, "private void EditorSelectionComboBox_SelectionChanged");
        var closePopupMethod = ExtractMethod(code, "private bool TryCloseOpenEditorSelectionPopup");
        var closeComboBoxMethod = ExtractMethod(code, "private static bool TryCloseOpenComboBox");
        var sourceCheckMethod = ExtractMethod(code, "private bool IsEventSourceWithinEditorSelectionComboBox");
        var elementCheckMethod = ExtractMethod(code, "private static bool IsEventSourceWithinElement");
        var escapePressedMethod = ExtractMethod(code, "private static bool IsEscapePressed");

        Assert.Contains("_suppressNextEscapeCloseFromEditorSelectionPopup", code);
        Assert.Contains("_isEditorSelectionPopupOpenOrClosing", code);
        Assert.Contains("private const int VirtualKeyEscape = 0x1B;", code);
        Assert.Contains("RegisterEditorSelectionComboBoxes();", constructor);
        Assert.Contains("RegisterEditorSelectionComboBox(DrawToolSelector);", registerMethod);
        Assert.Contains("RegisterEditorSelectionComboBox(ShapeToolSelector);", registerMethod);
        Assert.Contains("RegisterEditorSelectionComboBox(EraserToolSelector);", registerMethod);
        Assert.Contains("RegisterEditorSelectionComboBox(ColorSelector);", registerMethod);
        Assert.Contains("RegisterEditorSelectionComboBox(ThicknessComboBox);", registerMethod);
        Assert.Contains("RegisterEditorSelectionComboBox(TextSizeComboBox);", registerMethod);
        Assert.Contains("DropDownOpened += EditorSelectionComboBox_DropDownOpened;", registerComboBoxMethod);
        Assert.Contains("DropDownClosed += EditorSelectionComboBox_DropDownClosed;", registerComboBoxMethod);
        Assert.Contains("SelectionChanged += EditorSelectionComboBox_SelectionChanged;", registerComboBoxMethod);
        Assert.Contains("_suppressNextEscapeCloseFromEditorSelectionPopup = false;", openedMethod);
        Assert.Contains("_isEditorSelectionPopupOpenOrClosing = true;", openedMethod);
        Assert.Contains("IsEscapePressed()", closedMethod);
        Assert.Contains("_suppressNextEscapeCloseFromEditorSelectionPopup = true;", closedMethod);
        Assert.Contains("DispatcherQueue.TryEnqueue", closedMethod);
        Assert.Contains("_isEditorSelectionPopupOpenOrClosing = false;", closedMethod);
        Assert.Contains("FocusEditorRootForKeyboardShortcuts();", selectionChangedMethod);
        Assert.Contains("(GetAsyncKeyState(VirtualKeyEscape) & KeyStatePressed) != 0", escapePressedMethod);
        Assert.Contains("TryCloseOpenEditorSelectionPopup(e)", keyDownMethod);
        AssertAppearsBefore(keyDownMethod, "TryCloseOpenEditorSelectionPopup(e)", "Close();");
        Assert.Contains("TryCloseOpenComboBox(DrawToolSelector)", closePopupMethod);
        Assert.Contains("TryCloseOpenComboBox(ShapeToolSelector)", closePopupMethod);
        Assert.Contains("TryCloseOpenComboBox(EraserToolSelector)", closePopupMethod);
        Assert.Contains("TryCloseOpenComboBox(ColorSelector)", closePopupMethod);
        Assert.Contains("TryCloseOpenComboBox(ThicknessComboBox)", closePopupMethod);
        Assert.Contains("TryCloseOpenComboBox(TextSizeComboBox)", closePopupMethod);
        Assert.Contains("e.Handled && _suppressNextEscapeCloseFromEditorSelectionPopup", closePopupMethod);
        Assert.Contains("_isEditorSelectionPopupOpenOrClosing", closePopupMethod);
        Assert.Contains("if (IsEventSourceWithinEditorSelectionComboBox(e.OriginalSource))", closePopupMethod);
        Assert.DoesNotContain("e.Handled && IsEventSourceWithinEditorSelectionComboBox(e.OriginalSource)", closePopupMethod);
        Assert.Contains("FocusEditorRootForKeyboardShortcuts();", closePopupMethod);
        Assert.Contains("comboBox.IsDropDownOpen", closeComboBoxMethod);
        Assert.Contains("comboBox.IsDropDownOpen = false", closeComboBoxMethod);
        Assert.Contains("IsEventSourceWithinElement(source, DrawToolSelector)", sourceCheckMethod);
        Assert.Contains("IsEventSourceWithinElement(source, ShapeToolSelector)", sourceCheckMethod);
        Assert.Contains("IsEventSourceWithinElement(source, EraserToolSelector)", sourceCheckMethod);
        Assert.Contains("IsEventSourceWithinElement(source, ColorSelector)", sourceCheckMethod);
        Assert.Contains("IsEventSourceWithinElement(source, ThicknessComboBox)", sourceCheckMethod);
        Assert.Contains("IsEventSourceWithinElement(source, TextSizeComboBox)", sourceCheckMethod);
        Assert.Contains("VisualTreeHelper.GetParent", elementCheckMethod);
    }

    [Fact]
    public void ImageEditorWindow_DirectPopupCloseDoesNotLeaveEscapeSuppressionFlag()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var closePopupMethod = ExtractMethod(code, "private bool TryCloseOpenEditorSelectionPopup");
        var closedMethod = ExtractMethod(code, "private void EditorSelectionComboBox_DropDownClosed");

        Assert.Contains("_isClosingEditorSelectionPopupFromRoot", code);
        Assert.Contains("_isClosingEditorSelectionPopupFromRoot = true;", closePopupMethod);
        Assert.Contains("_isClosingEditorSelectionPopupFromRoot = false;", closePopupMethod);
        Assert.Contains("_suppressNextEscapeCloseFromEditorSelectionPopup = false;", closePopupMethod);
        AssertAppearsBefore(closePopupMethod, "_isClosingEditorSelectionPopupFromRoot = true;", "TryCloseOpenComboBox(DrawToolSelector)");
        AssertAppearsBefore(closePopupMethod, "TryCloseOpenComboBox(TextSizeComboBox)", "_isClosingEditorSelectionPopupFromRoot = false;");
        AssertAppearsBefore(closePopupMethod, "_suppressNextEscapeCloseFromEditorSelectionPopup = false;", "FocusEditorRootForKeyboardShortcuts();");
        Assert.Contains("!_isClosingEditorSelectionPopupFromRoot && IsEscapePressed()", closedMethod);
    }

    [Fact]
    public void ImageEditorWindow_ToolSelectorItemsActivateAlreadySelectedDefaultTools()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var selectionChangedMethod = ExtractMethod(code, "private void ToolSelector_SelectionChanged");
        var tappedMethod = ExtractMethod(code, "private void ToolSelectorItem_Tapped");
        var selectItemMethod = ExtractMethod(code, "private bool TrySelectToolFromComboBoxItem");

        Assert.Contains("Tapped=\"ToolSelectorItem_Tapped\"", xaml);
        Assert.Contains("TrySelectToolFromComboBoxItem(item)", selectionChangedMethod);
        Assert.Contains("TrySelectToolFromComboBoxItem(item)", tappedMethod);
        Assert.DoesNotContain("e.Handled = TrySelectToolFromComboBoxItem(item)", tappedMethod);
        Assert.Contains("sender is ComboBoxItem item", tappedMethod);
        Assert.Contains("item.Tag is not string tag", selectItemMethod);
        Assert.Contains("Enum.TryParse<ImageEditTool>(tag, out var tool)", selectItemMethod);
        Assert.Contains("SelectTool(tool);", selectItemMethod);
        Assert.Contains("FocusEditorRootForKeyboardShortcuts();", selectItemMethod);
    }

    [Fact]
    public void ImageEditorWindow_EscapeLeavesActiveToolModeBeforeClosingWindow()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var keyDownMethod = ExtractMethod(code, "private async void EditorWindowRoot_KeyDown");
        var cancelToolModeMethod = ExtractMethod(code, "private bool TryCancelActiveToolModeFromKeyboard");

        Assert.Contains("TryCancelActiveToolModeFromKeyboard()", keyDownMethod);
        AssertAppearsBefore(keyDownMethod, "TryCancelActiveToolModeFromKeyboard()", "Close();");
        Assert.Contains("_currentTool == DefaultEditTool", cancelToolModeMethod);
        Assert.Contains("return false;", cancelToolModeMethod);
        Assert.Contains("SelectTool(DefaultEditTool);", cancelToolModeMethod);
        Assert.Contains("FocusEditorRootForKeyboardShortcuts();", cancelToolModeMethod);
        Assert.Contains("return true;", cancelToolModeMethod);
    }

    [Fact]
    public void ImageEditRenderService_RendersArrowAsErasableLineSegments()
    {
        var code = File.ReadAllText(FindAppFilePath("Services", "ImageEditRenderService.cs"));
        var drawArrowMethod = ExtractMethod(code, "private static void DrawArrow");

        Assert.DoesNotContain("AdjustableArrowCap", drawArrowMethod);
        Assert.DoesNotContain("CustomEndCap", drawArrowMethod);
        Assert.Contains("graphics.DrawLine(pen, start, end);", drawArrowMethod);
        Assert.Contains("graphics.DrawLine(pen, end, first);", drawArrowMethod);
        Assert.Contains("graphics.DrawLine(pen, end, second);", drawArrowMethod);
        Assert.Contains("Math.Atan2", drawArrowMethod);
    }

    [Fact]
    public void ImageEditorWindow_UsesRenderedCacheForCommittedEditsAndXamlOnlyForActivePreview()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var redrawMethod = ExtractMethod(code, "private void RedrawOperations");
        var ensureMethod = ExtractMethod(code, "private void EnsureRenderedEditPreviewImage");
        var updateMethod = ExtractMethod(code, "private async Task UpdateRenderedEditPreviewImageAsync");
        var activePreviewMethod = ExtractMethod(code, "private void DrawActivePreviewOperation");

        Assert.Contains("EnsureRenderedEditPreviewImage();", redrawMethod);
        Assert.Contains("DrawActivePreviewOperation(previewPoints);", redrawMethod);
        Assert.DoesNotContain("foreach (var operation in _document.Operations)", redrawMethod);
        Assert.DoesNotContain("ShouldUseRenderedEditPreview", code);
        Assert.DoesNotContain("CreatePreviewDocument", code);
        Assert.Contains("_document.Operations.Count == 0", ensureMethod);
        Assert.Contains("_renderedEditPreviewRevision == _editPreviewRevision", ensureMethod);
        Assert.Contains("_isRenderedEditPreviewRefreshPending", ensureMethod);
        Assert.Contains("_document.CloneCurrentState()", updateMethod);
        Assert.DoesNotContain("previewPoints", updateMethod);
        Assert.Contains("ImageEditTool.PixelEraser", activePreviewMethod);
        Assert.Contains("DrawPreviewOperation(previewOperation);", activePreviewMethod);
    }

    [Fact]
    public void ImageEditorWindow_InvalidatesRenderedCacheWhenCommittedEditsChange()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var invalidateMethod = ExtractMethod(code, "private void InvalidateRenderedEditPreview");
        var textMethod = ExtractMethod(code, "private void CommitInlineTextEdit()");
        var drawingMethod = ExtractMethod(code, "private void CommitActiveDrawingIfPossible()");
        var eraseMethod = ExtractMethod(code, "private void EraseStrokeAtPoint");
        var undoMethod = ExtractMethod(code, "private async Task UndoAsync()");
        var redoMethod = ExtractMethod(code, "private async Task RedoAsync()");
        var applyWorkingImageMethod = ExtractMethod(code, "private void ApplyWorkingImage");
        var cropCommitMethod = ExtractMethod(code, "private void CommitActiveCropEdit");

        Assert.Contains("_editPreviewRevision++;", invalidateMethod);
        Assert.Contains("_isRenderedEditPreviewRefreshPending = false;", invalidateMethod);
        AssertAppearsBefore(textMethod, "_document.AddOperation(", "InvalidateRenderedEditPreview();");
        AssertAppearsBefore(drawingMethod, "_document.AddOperation(CreateOperationFromPoints", "InvalidateRenderedEditPreview();");
        AssertAppearsBefore(eraseMethod, "_document.RemoveOperation(operation);", "InvalidateRenderedEditPreview();");
        AssertAppearsBefore(undoMethod, "_document.Undo();", "InvalidateRenderedEditPreview();");
        AssertAppearsBefore(redoMethod, "_document.Redo();", "InvalidateRenderedEditPreview();");
        Assert.Contains("InvalidateRenderedEditPreview();", applyWorkingImageMethod);
        Assert.DoesNotContain("InvalidateRenderedEditPreview();", cropCommitMethod);
    }

    [Fact]
    public void ImageEditorWindow_RenderPreviewRunsOffUiThread()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var method = ExtractMethod(code, "private async Task UpdateRenderedEditPreviewImageAsync");

        Assert.Contains("Task.Run", method);
        Assert.Contains("_renderService.RenderPng", method);
    }

    [Fact]
    public void ImageEditorWindow_TopToolbarDoesNotExposeNewCapture()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

        Assert.DoesNotContain("x:Name=\"NewCaptureButton\"", xaml);
        Assert.DoesNotContain("NewCaptureButton_Click", code);
        Assert.DoesNotContain("ShowCapturePage();", code);
    }

    [Fact]
    public void ImageEditorWindow_DefaultToolIsStrokeEraser()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var constructor = ExtractMethod(code, "private ImageEditorWindow(ScreenshotHistoryItem? sourceItem)");
        var resetMethod = ExtractMethod(code, "private async void ResetEditButton_Click");
        var restoreMethod = ExtractMethod(code, "private async Task RestoreWorkingImageSnapshotAsync");
        var cancelToolModeMethod = ExtractMethod(code, "private bool TryCancelActiveToolModeFromKeyboard");

        Assert.Contains("private const ImageEditTool DefaultEditTool = ImageEditTool.StrokeEraser;", code);
        Assert.Contains("private ImageEditTool _currentTool = DefaultEditTool;", code);
        Assert.Contains("x:Name=\"EraserToolSelector\"", xaml);
        Assert.Contains("SelectedIndex=\"1\"", ExtractElement(xaml, "x:Name=\"EraserToolSelector\""));
        Assert.Contains("SelectTool(DefaultEditTool);", constructor);
        Assert.Contains("SelectTool(DefaultEditTool);", resetMethod);
        Assert.Contains("SelectTool(DefaultEditTool);", restoreMethod);
        Assert.Contains("_currentTool == DefaultEditTool", cancelToolModeMethod);
        Assert.Contains("SelectTool(DefaultEditTool);", cancelToolModeMethod);
    }

    [Fact]
    public void ImageEditorWindow_CommitsInlineTextImmediatelyWhenEditingEnds()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));
        var beginMethod = ExtractMethod(code, "private void BeginInlineTextEdit");
        var commitMethod = ExtractMethod(code, "private void CommitInlineTextEdit()");
        var renderMethod = ExtractMethod(code, "private byte[] RenderCurrentPng()");
        var copyMethod = ExtractMethod(code, "private async Task CopyCurrentEditAsync()");
        var saveMethod = ExtractMethod(code, "private async Task SaveCurrentEditAsync()");
        var pendingMethod = ExtractMethod(code, "private void CommitPendingEditInteractions");

        Assert.Contains("CancelInlineTextEdit(commit: true);", beginMethod);
        Assert.Contains("InlineTextBox.Visibility = Visibility.Visible;", beginMethod);
        Assert.Contains("Canvas.SetLeft(InlineTextBox", beginMethod);
        Assert.Contains("_document.AddOperation(ImageEditOperation.CreateText", commitMethod);
        Assert.Contains("InvalidateRenderedEditPreview();", commitMethod);
        Assert.Contains("ClearWorkingImageRedoHistory();", commitMethod);
        Assert.Contains("RedrawOperations();", commitMethod);
        Assert.Contains("CommitPendingEditInteractions();", renderMethod);
        Assert.Contains("_renderService.RenderPng(_workingPngBytes, _document)", renderMethod);
        Assert.Contains("CommitInlineTextEdit();", copyMethod);
        Assert.Contains("CommitInlineTextEdit();", saveMethod);
        Assert.Contains("CommitInlineTextEdit();", pendingMethod);
        Assert.DoesNotContain("EditableTextOverlay", code);
        Assert.DoesNotContain("CreateRenderDocumentWithEditableTextOverlays", code);
    }

    [Fact]
    public void ImageEditorWindow_SupportsShortcutsAndSuspendsTopmostForSavePicker()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "ImageEditorWindow.xaml.cs"));

        Assert.Contains("VirtualKey.Z", code);
        Assert.Contains("VirtualKey.Y", code);
        Assert.Contains("VirtualKey.C", code);
        Assert.Contains("VirtualKey.S", code);
        Assert.Contains("VirtualKey.Escape", code);
        Assert.Contains("GetAsyncKeyState", code);
        Assert.Contains("UndoButton_Click", code);
        Assert.Contains("RedoButton_Click", code);
        Assert.Contains("SuspendTopmostForModalDialog", code);
        Assert.Contains("RestoreTopmostAfterModalDialog", code);
    }

    [Fact]
    public void CaptureAndRecordingHideImageEditorWindowDuringSensitiveOperations()
    {
        var capturePageCode = File.ReadAllText(FindAppFilePath("Views", "CapturePage.xaml.cs"));
        var recordingPageCode = File.ReadAllText(FindAppFilePath("Views", "RecordingPage.xaml.cs"));

        Assert.Contains("ImageEditorWindow.HideForCaptureOrRecording();", capturePageCode);
        Assert.Contains("ImageEditorWindow.RestoreAfterCaptureOrRecording();", capturePageCode);
        Assert.Contains("ImageEditorWindow.HideForCaptureOrRecording();", recordingPageCode);
        Assert.Contains("ImageEditorWindow.RestoreAfterCaptureOrRecording();", recordingPageCode);
    }

    private static string FindAppFilePath(params string[] relativePathParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var path = Path.Combine(new[] { directory.FullName, "src", "EzShot.App" }.Concat(relativePathParts).ToArray());
            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException(Path.Combine(relativePathParts));
    }

    private static string ExtractMethod(string code, string signature)
    {
        var startIndex = code.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(startIndex >= 0, $"{signature} 메서드를 찾을 수 없습니다.");

        var openingBraceIndex = code.IndexOf('{', startIndex);
        Assert.True(openingBraceIndex >= 0, $"{signature} 메서드 본문을 찾을 수 없습니다.");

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

        throw new InvalidOperationException($"{signature} 메서드 본문을 찾을 수 없습니다.");
    }

    private static string ExtractElement(string xaml, string marker)
    {
        var markerIndex = xaml.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(markerIndex >= 0, $"{marker} 요소를 찾을 수 없습니다.");

        var elementStart = xaml.LastIndexOf('<', markerIndex);
        Assert.True(elementStart >= 0, $"{marker} 요소 시작을 찾을 수 없습니다.");

        var elementEnd = xaml.IndexOf("</ComboBox>", markerIndex, StringComparison.Ordinal);
        Assert.True(elementEnd >= 0, $"{marker} 요소 끝을 찾을 수 없습니다.");

        return xaml[elementStart..(elementEnd + "</ComboBox>".Length)];
    }

    private static void AssertAppearsBefore(string text, string first, string second)
    {
        var firstIndex = text.IndexOf(first, StringComparison.Ordinal);
        var secondIndex = text.IndexOf(second, StringComparison.Ordinal);

        Assert.True(firstIndex >= 0, $"{first} 문자열을 찾을 수 없습니다.");
        Assert.True(secondIndex >= 0, $"{second} 문자열을 찾을 수 없습니다.");
        Assert.True(firstIndex < secondIndex, $"{first} 문자열이 {second} 문자열보다 먼저 나와야 합니다.");
    }
}
