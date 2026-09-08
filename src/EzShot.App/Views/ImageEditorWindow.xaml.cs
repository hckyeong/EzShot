using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Runtime.InteropServices;
using EzShot.App.Services;
using EzShot.Core.History;
using EzShot.Core.ImageEditing;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using WinRT.Interop;
using XamlEllipse = Microsoft.UI.Xaml.Shapes.Ellipse;
using XamlLine = Microsoft.UI.Xaml.Shapes.Line;
using XamlPolyline = Microsoft.UI.Xaml.Shapes.Polyline;
using XamlRectangle = Microsoft.UI.Xaml.Shapes.Rectangle;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow : Window
{
    private const int KeyStatePressed = 0x8000;
    private const int VirtualKeyControl = 0x11;
    private const int VirtualKeyEscape = 0x1B;
    private const nint HwndNotopmost = -2;
    private const nint HwndTopmost = -1;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const double CropHandleSize = 10;
    private const double MinimumCropSize = 4;
    private const double MinimumImageZoom = 0.05d;
    private const double MaximumImageZoom = 8d;
    private const double ImageZoomStep = 1.12d;
    private const ImageEditTool DefaultEditTool = ImageEditTool.StrokeEraser;
    private static readonly Color TitleBarSurfaceColor = Color.FromArgb(255, 32, 32, 32);
    private static readonly Color TitleBarButtonForegroundColor = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color TitleBarButtonHoverBackgroundColor = Color.FromArgb(255, 45, 45, 45);
    private static readonly Color TitleBarButtonPressedBackgroundColor = Color.FromArgb(255, 58, 58, 58);
    private static ImageEditorWindow? _current;
    private static bool _isHiddenForCaptureOrRecording;

    private readonly ImageEditRenderService _renderService = new();
    private readonly List<ImageEditPoint> _activePoints = new();
    private readonly ObservableCollection<RecentCaptureEntry> _recentCaptures = new();
    private readonly Stack<WorkingImageSnapshot> _workingImageUndoStack = new();
    private readonly Stack<WorkingImageSnapshot> _workingImageRedoStack = new();
    private readonly INotifyCollectionChanged _historyChanges = AppServices.History.Items;
    private readonly nint _hwnd;
    private ScreenshotHistoryItem? _sourceItem;
    private ImageEditDocument _document = new();
    private ImageEditTool _currentTool = DefaultEditTool;
    private string _currentColor = "#E5484D";
    private bool _isWindowInitialized;
    private bool _isToolSelectorUpdateInternal;
    private bool _isClosed;
    private bool _isDrawing;
    private bool _isScrollPanning;
    private bool _isStrokeErasing;
    private bool _isCropDragging;
    private bool _hasUncommittedCropEdit;
    private bool _isOutputActionInProgress;
    private bool _isApplyingCropFromKeyboard;
    private Point _scrollPanStartPoint;
    private double _scrollPanStartHorizontalOffset;
    private double _scrollPanStartVerticalOffset;
    private CropDragMode _cropDragMode = CropDragMode.None;
    private ImageEditPoint _cropDragStartPoint;
    private ImageEditRect _cropDragStartRect;
    private ImageEditRect? _editingCropRect;
    private ImageEditPoint? _inlineTextPoint;
    private double _imageZoom = 1d;
    private int _imageLoadVersion;
    private Task _sourceImageLoadTask = Task.CompletedTask;
    private int _renderPreviewVersion;
    private int _editPreviewRevision;
    private int _renderedEditPreviewRevision = -1;
    private bool _isRenderedEditPreviewRefreshPending;
    private int _sourcePixelWidth;
    private int _sourcePixelHeight;
    private byte[] _workingPngBytes = Array.Empty<byte>();
    private bool _isHistorySelectionInternal;
    private bool _isSwitchingHistoryItem;
    private bool _hasSourceItem;
    private bool _suppressNextEscapeCloseFromEditorSelectionPopup;
    private bool _isClosingEditorSelectionPopupFromRoot;
    private bool _isEditorSelectionPopupOpenOrClosing;

    private ImageEditorWindow(ScreenshotHistoryItem? sourceItem)
    {
        InitializeComponent();
        RegisterEditorSelectionComboBoxes();
        IntegratedResultRoot.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(EditorWindowRoot_KeyDown), true);
        InlineTextBox.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(InlineTextBox_KeyDown), true);
        _isWindowInitialized = true;
        _sourceItem = sourceItem;
        _hasSourceItem = sourceItem is not null;
        _hwnd = WindowNative.GetWindowHandle(this);
        ApplySelectedColor();
        SelectTool(DefaultEditTool);
        ApplyIntegratedTitleBar();
        AppWindow.Resize(WindowSizingPolicy.GetImageEditorWindowSize(AppWindow));
        RecentCaptureListView.ItemsSource = _recentCaptures;
        _historyChanges.CollectionChanged += HistoryItems_CollectionChanged;
        Closed += ImageEditorWindow_Closed;
        RefreshHistoryItems();
        if (sourceItem is not null)
        {
            _workingPngBytes = sourceItem.PngBytes;
            QueueLoadSourceImage(sourceItem);
        }
    }

    public static async Task OpenOrActivateAsync(ScreenshotHistoryItem sourceItem)
    {
        if (_current is not null)
        {
            _current.AppWindow.Show(true);
            _current.Activate();
            _current.BringWindowAboveHistory();
            _isHiddenForCaptureOrRecording = false;
            await _current.TrySwitchSourceItemAsync(sourceItem);
            return;
        }

        _current = new ImageEditorWindow(sourceItem);
        _current.Activate();
        _current.BringWindowAboveHistory();
    }

    public static Task OpenOrActivateLatestAsync()
    {
        var latest = AppServices.History.Items.FirstOrDefault();
        return latest is null
            ? OpenOrActivateEmptyAsync()
            : OpenOrActivateAsync(latest);
    }

    // 기존 편집 전환 동의를 유지하면서 지정한 결과 이미지의 비동기 로딩 완료를 확인합니다.
    public static async Task<bool> OpenAndConfirmImageAsync(ScreenshotHistoryItem sourceItem)
    {
        await OpenOrActivateAsync(sourceItem);
        var window = _current;
        if (window is null || window._sourceItem?.Id != sourceItem.Id) return false;
        var loadVersion = window._imageLoadVersion;
        await window._sourceImageLoadTask;
        return ReferenceEquals(_current, window) && window._sourceItem?.Id == sourceItem.Id
            && loadVersion == window._imageLoadVersion;
    }

    private static Task OpenOrActivateEmptyAsync()
    {
        if (_current is null)
        {
            _current = new ImageEditorWindow(null);
        }

        _current.AppWindow.Show(true);
        _current.Activate();
        _current.BringWindowAboveHistory();
        _isHiddenForCaptureOrRecording = false;
        return Task.CompletedTask;
    }

    public static nint CurrentWindowHandle => _current?._hwnd ?? nint.Zero;

    public static IDisposable SuspendCurrentTopmostForModalDialog()
    {
        return _current?.SuspendTopmostForModalDialog() ?? EmptyTopmostScope.Instance;
    }

    public static bool HideForCaptureOrRecording()
    {
        if (_current is null)
        {
            return false;
        }

        _current.AppWindow.Hide();
        _isHiddenForCaptureOrRecording = true;
        return true;
    }

    public static void RestoreAfterCaptureOrRecording()
    {
        if (_current is null || !_isHiddenForCaptureOrRecording)
        {
            return;
        }

        _current.AppWindow.Show(true);
        _current.Activate();
        _current.BringWindowAboveHistory();
        _isHiddenForCaptureOrRecording = false;
    }

    public IDisposable SuspendTopmostForModalDialog()
    {
        ClearWindowTopmost();
        return new TopmostRestoreScope(this);
    }

    private void ApplyIntegratedTitleBar()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(WindowTitleBar);
        ApplyTitleBarColors(AppWindow.TitleBar);
    }

    private static void ApplyTitleBarColors(AppWindowTitleBar titleBar)
    {
        titleBar.BackgroundColor = TitleBarSurfaceColor;
        titleBar.InactiveBackgroundColor = TitleBarSurfaceColor;
        titleBar.ButtonBackgroundColor = TitleBarSurfaceColor;
        titleBar.ButtonForegroundColor = TitleBarButtonForegroundColor;
        titleBar.ButtonInactiveBackgroundColor = TitleBarSurfaceColor;
        titleBar.ButtonInactiveForegroundColor = TitleBarButtonForegroundColor;
        titleBar.ButtonHoverBackgroundColor = TitleBarButtonHoverBackgroundColor;
        titleBar.ButtonHoverForegroundColor = TitleBarButtonForegroundColor;
        titleBar.ButtonPressedBackgroundColor = TitleBarButtonPressedBackgroundColor;
        titleBar.ButtonPressedForegroundColor = TitleBarButtonForegroundColor;
    }

    private void SetSourceItem(ScreenshotHistoryItem sourceItem, bool restoreHistorySelection = true)
    {
        _hasSourceItem = true;
        _sourceItem = sourceItem;
        _workingPngBytes = sourceItem.PngBytes;
        ClearWorkingImageHistory();
        _document = new ImageEditDocument();
        _renderPreviewVersion++;
        InvalidateRenderedEditPreview();
        _activePoints.Clear();
        _editingCropRect = null;
        _inlineTextPoint = null;
        _isDrawing = false;
        _isScrollPanning = false;
        _isStrokeErasing = false;
        _isCropDragging = false;
        _hasUncommittedCropEdit = false;
        DrawingCanvas.Children.Clear();
        CropHandleCanvas.Children.Clear();
        CropHandleCanvas.Visibility = Visibility.Collapsed;
        RenderedEditPreviewImage.Source = null;
        RenderedEditPreviewImage.Visibility = Visibility.Collapsed;
        CropPreviewImage.Visibility = Visibility.Collapsed;
        CropPreviewImage.Clip = null;
        EmptyCanvasPlaceholder.Visibility = Visibility.Collapsed;
        InlineTextBox.Visibility = Visibility.Collapsed;
        InlineTextBox.Text = string.Empty;
        EditorStatusText.Text = string.Empty;
        _imageZoom = 1d;
        UpdateOutputActionButtons();
        ResetEditButton.IsEnabled = true;
        if (restoreHistorySelection)
        {
            RestoreHistorySelection(sourceItem.Id);
        }

        QueueLoadSourceImage(sourceItem);
    }

    private void ClearCurrentSourceItem()
    {
        _hasSourceItem = false;
        _workingPngBytes = Array.Empty<byte>();
        ClearWorkingImageHistory();
        _document = new ImageEditDocument();
        _renderPreviewVersion++;
        InvalidateRenderedEditPreview();
        _imageLoadVersion++;
        _activePoints.Clear();
        _editingCropRect = null;
        _inlineTextPoint = null;
        _isDrawing = false;
        _isScrollPanning = false;
        _isStrokeErasing = false;
        _isCropDragging = false;
        _hasUncommittedCropEdit = false;
        _sourcePixelWidth = 0;
        _sourcePixelHeight = 0;
        SourceImage.Source = null;
        RenderedEditPreviewImage.Source = null;
        RenderedEditPreviewImage.Visibility = Visibility.Collapsed;
        CropPreviewImage.Source = null;
        CropPreviewImage.Visibility = Visibility.Collapsed;
        CropPreviewImage.Clip = null;
        EmptyCanvasPlaceholder.Visibility = Visibility.Visible;
        DrawingCanvas.Children.Clear();
        CropHandleCanvas.Children.Clear();
        CropHandleCanvas.Visibility = Visibility.Collapsed;
        InlineTextBox.Visibility = Visibility.Collapsed;
        InlineTextBox.Text = string.Empty;
        ImageSurface.Width = 0;
        ImageSurface.Height = 0;
        UpdateOutputActionButtons();
        ResetEditButton.IsEnabled = false;
        EditorStatusText.Text = "선택된 캡처가 없습니다.";
    }

    private void HistoryItems_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshHistoryItems();
    }

    private void RefreshHistoryItems()
    {
        var previousSelectedId = (RecentCaptureListView.SelectedItem as RecentCaptureEntry)?.Item.Id;
        _recentCaptures.Clear();
        foreach (var item in AppServices.History.Items)
        {
            _recentCaptures.Add(new RecentCaptureEntry(item));
        }

        UpdateOutputActionButtons();
        DeleteAllHistoryButton.IsEnabled = _recentCaptures.Count > 0;

        if (_recentCaptures.Count == 0)
        {
            SetHistorySelection(null);
            if (!_hasSourceItem || !HasPendingEdit())
            {
                ClearCurrentSourceItem();
            }

            return;
        }

        var target = _sourceItem is null
            ? null
            : _recentCaptures.FirstOrDefault(entry => entry.Item.Id == _sourceItem.Id);
        target ??= previousSelectedId is null
            ? null
            : _recentCaptures.FirstOrDefault(entry => entry.Item.Id == previousSelectedId.Value);
        SetHistorySelection(target);
    }

    private async void RecentCaptureListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isHistorySelectionInternal || _isSwitchingHistoryItem)
        {
            return;
        }

        if (RecentCaptureListView.SelectedItem is not RecentCaptureEntry entry)
        {
            return;
        }

        _isSwitchingHistoryItem = true;
        try
        {
            if (!await ConfirmSwitchHistoryItemAsync())
            {
                if (_sourceItem is null)
                {
                    SetHistorySelection(null);
                }
                else
                {
                    RestoreHistorySelection(_sourceItem.Id);
                }
                return;
            }

            SetSourceItem(entry.Item, restoreHistorySelection: false);
        }
        finally
        {
            _isSwitchingHistoryItem = false;
        }
    }

    private async Task<bool> TrySwitchSourceItemAsync(ScreenshotHistoryItem sourceItem)
    {
        if (_hasSourceItem && _sourceItem?.Id == sourceItem.Id)
        {
            return true;
        }

        if (!await ConfirmSwitchHistoryItemAsync())
        {
            return false;
        }

        SetSourceItem(sourceItem);
        return true;
    }

    private async Task<bool> ConfirmSwitchHistoryItemAsync()
    {
        if (!HasPendingEdit())
        {
            return true;
        }

        CommitInlineTextEdit();
        var dialog = new ContentDialog
        {
            XamlRoot = IntegratedResultRoot.XamlRoot,
            Title = "편집 내용 버리기",
            Content = "현재 편집 중인 내용이 저장되지 않았습니다. 버리고 다른 기록으로 전환할까요?",
            PrimaryButtonText = "버리기",
            CloseButtonText = "취소",
            DefaultButton = ContentDialogButton.Close
        };

        ContentDialogResult result;
        using (SuspendTopmostForModalDialog())
        {
            result = await dialog.ShowAsync();
        }

        return result == ContentDialogResult.Primary;
    }

    private bool HasPendingEdit()
    {
        return _document.Operations.Count > 0
            || _document.CropRect is not null
            || _workingImageUndoStack.Count > 0
            || _hasUncommittedCropEdit
            || _inlineTextPoint is not null;
    }

    private void ClearWorkingImageHistory()
    {
        _workingImageUndoStack.Clear();
        _workingImageRedoStack.Clear();
    }

    private WorkingImageSnapshot CaptureWorkingImageSnapshot(bool clearCrop = false)
    {
        var document = clearCrop
            ? _document.CloneWithUndoHistoryWithoutCrop()
            : _document.CloneWithHistory();
        return new WorkingImageSnapshot(_workingPngBytes.ToArray(), document);
    }

    private void PushWorkingImageUndoSnapshot(bool clearCrop = false)
    {
        if (_workingPngBytes.Length == 0)
        {
            return;
        }

        _workingImageUndoStack.Push(CaptureWorkingImageSnapshot(clearCrop));
        _workingImageRedoStack.Clear();
    }

    private void ClearWorkingImageRedoHistory()
    {
        _workingImageRedoStack.Clear();
    }

    private bool TryBeginOutputAction()
    {
        if (_isOutputActionInProgress)
        {
            return false;
        }

        _isOutputActionInProgress = true;
        UpdateOutputActionButtons();
        return true;
    }

    private void EndOutputAction()
    {
        _isOutputActionInProgress = false;
        UpdateOutputActionButtons();
    }

    private void UpdateOutputActionButtons()
    {
        if (CopyEditButton is not null)
        {
            CopyEditButton.IsEnabled = _hasSourceItem && !_isOutputActionInProgress;
        }

        if (SaveEditButton is not null)
        {
            SaveEditButton.IsEnabled = _hasSourceItem && !_isOutputActionInProgress;
        }

        if (SaveAllHistoryButton is not null)
        {
            SaveAllHistoryButton.IsEnabled = _recentCaptures.Count > 0 && !_isOutputActionInProgress;
        }
    }

    private void RestoreHistorySelection(Guid itemId)
    {
        var entry = _recentCaptures.FirstOrDefault(candidate => candidate.Item.Id == itemId);
        SetHistorySelection(entry);
    }

    private void SetHistorySelection(RecentCaptureEntry? entry)
    {
        _isHistorySelectionInternal = true;
        try
        {
            RecentCaptureListView.SelectedItem = entry;
        }
        finally
        {
            _isHistorySelectionInternal = false;
        }
    }

    private async Task DeleteSelectedHistoryItemsAsync()
    {
        var selectedItems = RecentCaptureListView.SelectedItems
            .OfType<RecentCaptureEntry>()
            .Select(entry => entry.Item)
            .ToArray();

        await DeleteHistoryItemsAsync(selectedItems);
    }

    private ScreenshotHistoryItem[] GetSelectedHistoryItems()
    {
        var selectedEntries = RecentCaptureListView.SelectedItems
            .OfType<RecentCaptureEntry>()
            .ToHashSet();

        if (selectedEntries.Count == 0)
        {
            return Array.Empty<ScreenshotHistoryItem>();
        }

        return _recentCaptures
            .Where(entry => selectedEntries.Contains(entry))
            .Select(entry => entry.Item)
            .ToArray();
    }

    private async Task DeleteHistoryItemsAsync(ScreenshotHistoryItem[] items)
    {
        if (items.Length == 0)
        {
            return;
        }

        if (!await ConfirmRemovingCurrentSourceIfNeededAsync(items))
        {
            return;
        }

        AppServices.History.RemoveMany(items);
        SelectAvailableHistoryAfterRemoval(items);
        EditorStatusText.Text = items.Length == 1
            ? "선택한 캡처를 삭제했습니다."
            : $"{items.Length}개 캡처를 삭제했습니다.";
    }

    private async Task<bool> ConfirmRemovingCurrentSourceIfNeededAsync(ScreenshotHistoryItem[] items)
    {
        if (_sourceItem is null
            || !items.Any(item => item.Id == _sourceItem.Id)
            || !HasPendingEdit())
        {
            return true;
        }

        return await ConfirmSwitchHistoryItemAsync();
    }

    private void SelectAvailableHistoryAfterRemoval(ScreenshotHistoryItem[] removedItems)
    {
        var removedIds = removedItems
            .Select(item => item.Id)
            .ToHashSet();

        if (_sourceItem is not null && AppServices.History.Items.Any(item => item.Id == _sourceItem.Id))
        {
            RestoreHistorySelection(_sourceItem.Id);
            return;
        }

        if (_sourceItem is not null && !removedIds.Contains(_sourceItem.Id))
        {
            SetHistorySelection(null);
            return;
        }

        var nextItem = AppServices.History.Items.FirstOrDefault();
        if (nextItem is null)
        {
            ClearCurrentSourceItem();
            return;
        }

        SetSourceItem(nextItem);
    }

    private async Task SaveAllHistoryAsync()
    {
        var items = AppServices.History.Items.ToArray();
        if (items.Length == 0)
        {
            EditorStatusText.Text = "저장할 캡처가 없습니다.";
            return;
        }

        if (!TryBeginOutputAction())
        {
            return;
        }

        try
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary
            };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, _hwnd);

            StorageFolder? folder;
            using (SuspendTopmostForModalDialog())
            {
                folder = await picker.PickSingleFolderAsync();
            }

            if (folder is null)
            {
                EditorStatusText.Text = "저장이 취소되었습니다.";
                return;
            }

            for (var index = 0; index < items.Length; index++)
            {
                var item = items[index];
                var fileName = $"EzShot_{item.CapturedAt:yyyyMMdd_HHmmss}_{index + 1:D2}.png";
                var file = await folder.CreateFileAsync(fileName, CreationCollisionOption.GenerateUniqueName);
                await FileIO.WriteBytesAsync(file, GetHistorySavePngBytes(item));
            }

            EditorStatusText.Text = $"{items.Length}개 캡처 저장이 완료되었습니다.";
            OpenFolder(folder.Path);
        }
        catch (Exception ex)
        {
            EditorStatusText.Text = $"전체 저장에 실패했습니다. {ex.Message}";
        }
        finally
        {
            EndOutputAction();
        }
    }

    private async Task SaveSelectedHistoryAsync(ScreenshotHistoryItem[] selectedItems)
    {
        if (selectedItems.Length == 0)
        {
            EditorStatusText.Text = "선택한 캡처가 없습니다.";
            return;
        }

        if (!TryBeginOutputAction())
        {
            return;
        }

        try
        {
            CommitInlineTextEdit();
            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary
            };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, _hwnd);

            StorageFolder? folder;
            using (SuspendTopmostForModalDialog())
            {
                folder = await picker.PickSingleFolderAsync();
            }

            if (folder is null)
            {
                EditorStatusText.Text = "저장이 취소되었습니다.";
                return;
            }

            for (var index = 0; index < selectedItems.Length; index++)
            {
                var item = selectedItems[index];
                var fileName = $"EzShot_{item.CapturedAt:yyyyMMdd_HHmmss}_{index + 1:D2}.png";
                var file = await folder.CreateFileAsync(fileName, CreationCollisionOption.GenerateUniqueName);
                await FileIO.WriteBytesAsync(file, GetHistorySavePngBytes(item));
            }

            EditorStatusText.Text = $"{selectedItems.Length}개 선택 캡처 저장이 완료되었습니다.";
            OpenFolder(folder.Path);
        }
        catch (Exception ex)
        {
            EditorStatusText.Text = $"선택 저장에 실패했습니다. {ex.Message}";
        }
        finally
        {
            EndOutputAction();
        }
    }

    private byte[] GetHistorySavePngBytes(ScreenshotHistoryItem item)
    {
        if (_hasSourceItem && _sourceItem is not null && item.Id == _sourceItem.Id)
        {
            return RenderCurrentPng();
        }

        return item.PngBytes;
    }

    // 기존 이미지 로딩을 시작하고 스크롤 결과 표시 확인용 작업을 보관합니다.
    private void QueueLoadSourceImage(ScreenshotHistoryItem item)
    {
        var loadVersion = ++_imageLoadVersion;
        _sourceImageLoadTask = LoadSourceImageAsync(item, loadVersion);
    }

    private async Task LoadSourceImageAsync(ScreenshotHistoryItem item, int loadVersion)
    {
        var image = await CreateBitmapImageAsync(_workingPngBytes);
        if (loadVersion != _imageLoadVersion || _sourceItem is null || item.Id != _sourceItem.Id)
        {
            return;
        }

        ApplyWorkingImage(image);
    }

    private async Task<bool> LoadWorkingImageAsync(byte[] pngBytes, int? loadVersion = null, Guid? sourceItemId = null)
    {
        var image = await CreateBitmapImageAsync(pngBytes);
        if (loadVersion is not null && loadVersion.Value != _imageLoadVersion)
        {
            return false;
        }

        if (sourceItemId is not null && (_sourceItem is null || sourceItemId.Value != _sourceItem.Id))
        {
            return false;
        }

        ApplyWorkingImage(image);
        return true;
    }

    private void ApplyWorkingImage(BitmapImage image)
    {
        _renderPreviewVersion++;
        InvalidateRenderedEditPreview();
        SourceImage.Source = image;
        RenderedEditPreviewImage.Source = null;
        RenderedEditPreviewImage.Visibility = Visibility.Collapsed;
        CropPreviewImage.Source = image;
        CropPreviewImage.Visibility = Visibility.Collapsed;
        CropPreviewImage.Clip = null;
        _sourcePixelWidth = image.PixelWidth;
        _sourcePixelHeight = image.PixelHeight;

        ApplyImageSurfaceZoom(1d);

        EditorScrollViewer.DispatcherQueue.TryEnqueue(ApplyInitialFitZoom);
    }

    private void ApplyInitialFitZoom()
    {
        if (_sourcePixelWidth <= 0 || _sourcePixelHeight <= 0)
        {
            return;
        }

        var availableWidth = Math.Max(1, EditorScrollViewer.ActualWidth - 24);
        var availableHeight = Math.Max(1, EditorScrollViewer.ActualHeight - 24);
        var fit = Math.Min(
            availableWidth / Math.Max(1, _sourcePixelWidth),
            availableHeight / Math.Max(1, _sourcePixelHeight));
        ApplyImageSurfaceZoom(Math.Clamp(fit, MinimumImageZoom, MaximumImageZoom));
        EditorScrollViewer.ChangeView(0, 0, null, true);
    }

    private void ApplyImageSurfaceZoom(double zoom)
    {
        if (_sourcePixelWidth <= 0 || _sourcePixelHeight <= 0)
        {
            return;
        }

        _imageZoom = Math.Clamp(zoom, MinimumImageZoom, MaximumImageZoom);
        ImageSurface.Width = _sourcePixelWidth * _imageZoom;
        ImageSurface.Height = _sourcePixelHeight * _imageZoom;
        SourceImage.Width = ImageSurface.Width;
        SourceImage.Height = ImageSurface.Height;
        CropPreviewImage.Width = ImageSurface.Width;
        CropPreviewImage.Height = ImageSurface.Height;
        RenderedEditPreviewImage.Width = ImageSurface.Width;
        RenderedEditPreviewImage.Height = ImageSurface.Height;
        DrawingCanvas.Width = ImageSurface.Width;
        DrawingCanvas.Height = ImageSurface.Height;
        CropHandleCanvas.Width = ImageSurface.Width;
        CropHandleCanvas.Height = ImageSurface.Height;
        EditorInputCanvas.Width = ImageSurface.Width;
        EditorInputCanvas.Height = ImageSurface.Height;
        RedrawOperations();
    }

    private void ImageEditorWindow_Closed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        Closed -= ImageEditorWindow_Closed;
        _historyChanges.CollectionChanged -= HistoryItems_CollectionChanged;
        if (ReferenceEquals(_current, this))
        {
            _current = null;
            _isHiddenForCaptureOrRecording = false;
        }
    }

    private void ToolSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isWindowInitialized || _isToolSelectorUpdateInternal)
        {
            return;
        }

        if (sender is ComboBox { SelectedItem: ComboBoxItem item })
        {
            TrySelectToolFromComboBoxItem(item);
        }
    }

    private void ToolSelectorItem_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is ComboBoxItem item)
        {
            TrySelectToolFromComboBoxItem(item);
        }
    }

    private bool TrySelectToolFromComboBoxItem(ComboBoxItem item)
    {
        if (item.Tag is not string tag || !Enum.TryParse<ImageEditTool>(tag, out var tool))
        {
            return false;
        }

        SelectTool(tool);
        FocusEditorRootForKeyboardShortcuts();
        return true;
    }

    private void ToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isApplyingCropFromKeyboard
            && sender is ToggleButton { Tag: string pendingTag }
            && pendingTag == nameof(ImageEditTool.Crop))
        {
            return;
        }

        if (sender is ToggleButton { Tag: string tag }
            && Enum.TryParse<ImageEditTool>(tag, out var tool))
        {
            SelectTool(tool);
            FocusEditorRootForKeyboardShortcuts();
        }
    }

    private void SelectTool(ImageEditTool tool)
    {
        CommitActiveDrawingIfPossible();
        CancelInlineTextEdit(commit: true);
        _currentTool = tool;
        _hasUncommittedCropEdit = false;
        _editingCropRect = tool == ImageEditTool.Crop
            ? _document.CropRect ?? CreateDefaultCropRect()
            : null;
        UpdateToolButtonStates();
        RedrawOperations();
    }

    private void UpdateToolButtonStates()
    {
        _isToolSelectorUpdateInternal = true;
        try
        {
            if (_currentTool is ImageEditTool.Pen or ImageEditTool.Highlighter)
            {
                DrawToolSelector.SelectedIndex = _currentTool == ImageEditTool.Highlighter ? 1 : 0;
            }

            if (_currentTool is ImageEditTool.Rectangle or ImageEditTool.Ellipse or ImageEditTool.Arrow)
            {
                ShapeToolSelector.SelectedIndex = _currentTool switch
                {
                    ImageEditTool.Ellipse => 1,
                    ImageEditTool.Arrow => 2,
                    _ => 0
                };
            }

            if (_currentTool is ImageEditTool.PixelEraser or ImageEditTool.StrokeEraser)
            {
                EraserToolSelector.SelectedIndex = _currentTool == ImageEditTool.StrokeEraser ? 1 : 0;
            }

            CropToolButton.IsChecked = _currentTool == ImageEditTool.Crop;
            TextToolButton.IsChecked = _currentTool == ImageEditTool.Text;
        }
        finally
        {
            _isToolSelectorUpdateInternal = false;
        }
    }

    private void CommitPendingEditInteractions()
    {
        CommitInlineTextEdit();
        if (_isCropDragging || _editingCropRect is not null)
        {
            CommitActiveCropEdit();
            _isCropDragging = false;
        }

        CommitActiveDrawingIfPossible();
        RedrawOperations();
    }
    private void ColorSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ApplySelectedColor();
    }

    private void ApplySelectedColor()
    {
        if (ColorSelector is { SelectedItem: ComboBoxItem item } && item.Tag is string color)
        {
            _currentColor = color;
        }
    }

    private void ImageSurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RedrawOperations();
    }

    private void EditorScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyInitialFitZoom();
    }

    private void ImageSurface_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var currentPoint = e.GetCurrentPoint(ImageSurface);
        if (currentPoint.Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed)
        {
            BeginScrollPan(e);
            e.Handled = true;
            return;
        }

        if (SourceImage.Source is null)
        {
            return;
        }

        var point = MapPointerToImagePoint(currentPoint.Position);
        if (_currentTool == ImageEditTool.Text)
        {
            BeginInlineTextEdit(point);
            e.Handled = true;
            return;
        }

        if (_currentTool == ImageEditTool.StrokeEraser)
        {
            BeginStrokeEraser(point, e);
            e.Handled = true;
            return;
        }

        if (_currentTool == ImageEditTool.Crop)
        {
            BeginCropEdit(point, e);
            e.Handled = true;
            return;
        }

        _activePoints.Clear();
        _activePoints.Add(point);
        _isDrawing = true;
        ImageSurface.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void ImageSurface_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_isScrollPanning)
        {
            MoveScrollPan(e);
            e.Handled = true;
            return;
        }

        if (_isStrokeErasing)
        {
            EraseStrokeAtPoint(MapPointerToImagePoint(e.GetCurrentPoint(ImageSurface).Position));
            e.Handled = true;
            return;
        }

        if (_isCropDragging)
        {
            UpdateCropFromHandle(MapPointerToImagePoint(e.GetCurrentPoint(ImageSurface).Position));
            e.Handled = true;
            return;
        }

        if (!_isDrawing)
        {
            return;
        }

        var point = MapPointerToImagePoint(e.GetCurrentPoint(ImageSurface).Position);
        if (_currentTool is ImageEditTool.Pen or ImageEditTool.Highlighter or ImageEditTool.PixelEraser)
        {
            _activePoints.Add(point);
        }
        else if (_activePoints.Count == 1)
        {
            _activePoints.Add(point);
        }
        else
        {
            _activePoints[^1] = point;
        }

        RedrawOperations(_activePoints.ToArray());
        e.Handled = true;
    }

    private void ImageSurface_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isScrollPanning)
        {
            EndScrollPan(e);
            e.Handled = true;
            return;
        }

        if (_isStrokeErasing)
        {
            EndStrokeEraser(e);
            e.Handled = true;
            return;
        }

        if (_isCropDragging)
        {
            EndCropEdit(e);
            e.Handled = true;
            return;
        }

        if (!_isDrawing)
        {
            return;
        }

        ImageSurface.ReleasePointerCapture(e.Pointer);
        CommitActiveDrawingIfPossible();
        RedrawOperations();
        e.Handled = true;
    }

    private void ImageSurface_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        CancelPointerInteraction();
    }

    private void ImageSurface_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        CancelPointerInteraction();
    }

    private void ImageSurface_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_sourcePixelWidth <= 0 || _sourcePixelHeight <= 0)
        {
            return;
        }

        var pointerOnSurface = e.GetCurrentPoint(ImageSurface);
        var wheelDelta = pointerOnSurface.Properties.MouseWheelDelta;
        if (wheelDelta == 0)
        {
            return;
        }

        var imagePoint = MapPointerToImagePoint(pointerOnSurface.Position);
        var pointerOnViewer = e.GetCurrentPoint(EditorScrollViewer).Position;
        var previousZoom = _imageZoom;
        var nextZoom = wheelDelta > 0
            ? _imageZoom * ImageZoomStep
            : _imageZoom / ImageZoomStep;

        ApplyImageSurfaceZoom(nextZoom);
        if (Math.Abs(previousZoom - _imageZoom) < 0.0001d)
        {
            e.Handled = true;
            return;
        }

        var surfacePoint = new Point(imagePoint.X * _imageZoom, imagePoint.Y * _imageZoom);
        EditorScrollViewer.ChangeView(
            Math.Max(0, surfacePoint.X - pointerOnViewer.X),
            Math.Max(0, surfacePoint.Y - pointerOnViewer.Y),
            null,
            true);
        e.Handled = true;
    }

    private void BeginScrollPan(PointerRoutedEventArgs e)
    {
        _isScrollPanning = true;
        _scrollPanStartPoint = e.GetCurrentPoint(IntegratedResultRoot).Position;
        _scrollPanStartHorizontalOffset = EditorScrollViewer.HorizontalOffset;
        _scrollPanStartVerticalOffset = EditorScrollViewer.VerticalOffset;
        ImageSurface.CapturePointer(e.Pointer);
    }

    private void MoveScrollPan(PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(IntegratedResultRoot).Position;
        var deltaX = point.X - _scrollPanStartPoint.X;
        var deltaY = point.Y - _scrollPanStartPoint.Y;
        EditorScrollViewer.ChangeView(
            _scrollPanStartHorizontalOffset - deltaX,
            _scrollPanStartVerticalOffset - deltaY,
            null,
            true);
    }

    private void EndScrollPan(PointerRoutedEventArgs e)
    {
        _isScrollPanning = false;
        ImageSurface.ReleasePointerCapture(e.Pointer);
    }

    private void BeginStrokeEraser(ImageEditPoint point, PointerRoutedEventArgs e)
    {
        _isStrokeErasing = true;
        ImageSurface.CapturePointer(e.Pointer);
        EraseStrokeAtPoint(point);
    }

    private void EndStrokeEraser(PointerRoutedEventArgs e)
    {
        _isStrokeErasing = false;
        ImageSurface.ReleasePointerCapture(e.Pointer);
    }

    private void EraseStrokeAtPoint(ImageEditPoint point)
    {
        var operation = FindOperationNearPoint(point);
        if (operation is null)
        {
            return;
        }

        ClearWorkingImageRedoHistory();
        _document.RemoveOperation(operation);
        InvalidateRenderedEditPreview();
        RedrawOperations();
    }

    private ImageEditOperation? FindOperationNearPoint(ImageEditPoint point)
    {
        var tolerance = Math.Max(8, GetSelectedThickness() * 2);
        for (var index = _document.Operations.Count - 1; index >= 0; index--)
        {
            var operation = _document.Operations[index];
            if (operation.Tool == ImageEditTool.StrokeEraser)
            {
                continue;
            }

            if (DistanceToOperation(operation, point) <= tolerance)
            {
                return operation;
            }
        }

        return null;
    }

    private static double DistanceToOperation(ImageEditOperation operation, ImageEditPoint point)
    {
        return operation.Tool switch
        {
            ImageEditTool.Text => Distance(operation.Points[0], point),
            ImageEditTool.Rectangle => DistanceToRectangle(operation.Points[0], operation.Points[1], point),
            ImageEditTool.Ellipse => DistanceToEllipse(operation.Points[0], operation.Points[1], point),
            _ => DistanceToPolyline(operation.Points, point)
        };
    }

    private static double DistanceToPolyline(IReadOnlyList<ImageEditPoint> points, ImageEditPoint point)
    {
        if (points.Count == 0)
        {
            return double.MaxValue;
        }

        if (points.Count == 1)
        {
            return Distance(points[0], point);
        }

        var nearest = double.MaxValue;
        for (var index = 1; index < points.Count; index++)
        {
            nearest = Math.Min(nearest, DistanceToSegment(points[index - 1], points[index], point));
        }

        return nearest;
    }

    private static double DistanceToRectangle(ImageEditPoint start, ImageEditPoint end, ImageEditPoint point)
    {
        var rect = ImageEditRect.FromPoints(start, end);
        var topLeft = new ImageEditPoint(rect.X, rect.Y);
        var topRight = new ImageEditPoint(rect.X + rect.Width, rect.Y);
        var bottomRight = new ImageEditPoint(rect.X + rect.Width, rect.Y + rect.Height);
        var bottomLeft = new ImageEditPoint(rect.X, rect.Y + rect.Height);
        return new[]
        {
            DistanceToSegment(topLeft, topRight, point),
            DistanceToSegment(topRight, bottomRight, point),
            DistanceToSegment(bottomRight, bottomLeft, point),
            DistanceToSegment(bottomLeft, topLeft, point)
        }.Min();
    }

    private static double DistanceToEllipse(ImageEditPoint start, ImageEditPoint end, ImageEditPoint point)
    {
        var rect = ImageEditRect.FromPoints(start, end);
        var radiusX = rect.Width / 2;
        var radiusY = rect.Height / 2;
        if (radiusX <= 0 || radiusY <= 0)
        {
            return Distance(start, point);
        }

        var centerX = rect.X + radiusX;
        var centerY = rect.Y + radiusY;
        var normalizedX = (point.X - centerX) / radiusX;
        var normalizedY = (point.Y - centerY) / radiusY;
        var normalizedDistance = Math.Sqrt((normalizedX * normalizedX) + (normalizedY * normalizedY));
        return Math.Abs(normalizedDistance - 1) * ((radiusX + radiusY) / 2);
    }

    private static double DistanceToSegment(ImageEditPoint start, ImageEditPoint end, ImageEditPoint point)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        if (Math.Abs(dx) < double.Epsilon && Math.Abs(dy) < double.Epsilon)
        {
            return Distance(start, point);
        }

        var t = ((point.X - start.X) * dx + (point.Y - start.Y) * dy) / ((dx * dx) + (dy * dy));
        t = Math.Clamp(t, 0, 1);
        var projected = new ImageEditPoint(start.X + (t * dx), start.Y + (t * dy));
        return Distance(projected, point);
    }

    private static double Distance(ImageEditPoint first, ImageEditPoint second)
    {
        var dx = first.X - second.X;
        var dy = first.Y - second.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    private void BeginCropEdit(ImageEditPoint point, PointerRoutedEventArgs e)
    {
        _editingCropRect ??= _document.CropRect ?? CreateDefaultCropRect();
        _cropDragMode = HitTestCrop(point, _editingCropRect.Value);
        if (_cropDragMode == CropDragMode.None)
        {
            RedrawOperations();
            return;
        }

        _isCropDragging = true;
        _cropDragStartPoint = point;
        _cropDragStartRect = _editingCropRect.Value;
        ImageSurface.CapturePointer(e.Pointer);
    }

    private void UpdateCropFromHandle(ImageEditPoint point)
    {
        var dx = point.X - _cropDragStartPoint.X;
        var dy = point.Y - _cropDragStartPoint.Y;
        var left = _cropDragStartRect.X;
        var top = _cropDragStartRect.Y;
        var right = _cropDragStartRect.X + _cropDragStartRect.Width;
        var bottom = _cropDragStartRect.Y + _cropDragStartRect.Height;

        switch (_cropDragMode)
        {
            case CropDragMode.Move:
                _editingCropRect = MoveCropRect(_cropDragStartRect, dx, dy);
                _hasUncommittedCropEdit = true;
                RedrawOperations();
                return;
            case CropDragMode.Left:
                left += dx;
                break;
            case CropDragMode.TopLeft:
                left += dx;
                top += dy;
                break;
            case CropDragMode.Top:
                top += dy;
                break;
            case CropDragMode.TopRight:
                right += dx;
                top += dy;
                break;
            case CropDragMode.Right:
                right += dx;
                break;
            case CropDragMode.BottomRight:
                right += dx;
                bottom += dy;
                break;
            case CropDragMode.Bottom:
                bottom += dy;
                break;
            case CropDragMode.BottomLeft:
                left += dx;
                bottom += dy;
                break;
        }

        _editingCropRect = CreateClampedCropRect(left, top, right, bottom);
        _hasUncommittedCropEdit = true;
        RedrawOperations();
    }

    private void EndCropEdit(PointerRoutedEventArgs e)
    {
        _isCropDragging = false;
        ImageSurface.ReleasePointerCapture(e.Pointer);
        CommitActiveCropEdit();
        RedrawOperations();
    }

    private void CommitActiveCropEdit()
    {
        if (_hasUncommittedCropEdit && _editingCropRect is { } cropRect && cropRect != _document.CropRect)
        {
            ClearWorkingImageRedoHistory();
            _document.SetCropRect(cropRect);
        }

        _hasUncommittedCropEdit = false;
    }

    private async Task ApplyCropEditFromKeyboardAsync()
    {
        if (_currentTool != ImageEditTool.Crop || _editingCropRect is null)
        {
            return;
        }

        _isApplyingCropFromKeyboard = true;
        try
        {
            PushWorkingImageUndoSnapshot(clearCrop: true);
            _hasUncommittedCropEdit = true;
            CommitActiveCropEdit();
            var cropLoadVersion = ++_imageLoadVersion;
            var cropSourceItemId = _sourceItem?.Id;
            var croppedPngBytes = _renderService.RenderPng(_workingPngBytes, _document);
            _workingPngBytes = croppedPngBytes;
            _document = new ImageEditDocument();
            InvalidateRenderedEditPreview();
            _activePoints.Clear();
            _editingCropRect = null;
            _isCropDragging = false;
            _hasUncommittedCropEdit = false;
            ImageSurface.ReleasePointerCaptures();
            if (!await LoadWorkingImageAsync(croppedPngBytes, cropLoadVersion, cropSourceItemId))
            {
                return;
            }

            SelectTool(DefaultEditTool);
            FocusEditorRootForKeyboardShortcuts();
            EditorStatusText.Text = "자르기를 적용했습니다.";
        }
        finally
        {
            _isApplyingCropFromKeyboard = false;
        }
    }

    private void CancelCropEditFromKeyboard()
    {
        if (!IsCropEditActive())
        {
            return;
        }

        _hasUncommittedCropEdit = false;
        _editingCropRect = null;
        _isCropDragging = false;
        ImageSurface.ReleasePointerCaptures();
        SelectTool(DefaultEditTool);
        EditorStatusText.Text = "자르기를 취소했습니다.";
    }

    private bool IsCropEditActive()
    {
        return _currentTool == ImageEditTool.Crop
            || _editingCropRect is not null
            || _isCropDragging;
    }

    private void CancelTextToolFromKeyboard()
    {
        if (_currentTool != ImageEditTool.Text)
        {
            return;
        }

        SelectTool(DefaultEditTool);
        FocusEditorRootForKeyboardShortcuts();
    }

    private bool TryCancelActiveToolModeFromKeyboard()
    {
        if (_currentTool == DefaultEditTool)
        {
            return false;
        }

        SelectTool(DefaultEditTool);
        FocusEditorRootForKeyboardShortcuts();
        return true;
    }

    private CropDragMode HitTestCrop(ImageEditPoint point, ImageEditRect rect)
    {
        var tolerance = Math.Max(8, 10 / Math.Max(MinimumImageZoom, _imageZoom));
        var left = rect.X;
        var top = rect.Y;
        var right = rect.X + rect.Width;
        var bottom = rect.Y + rect.Height;
        var nearLeft = Math.Abs(point.X - left) <= tolerance;
        var nearRight = Math.Abs(point.X - right) <= tolerance;
        var nearTop = Math.Abs(point.Y - top) <= tolerance;
        var nearBottom = Math.Abs(point.Y - bottom) <= tolerance;

        if (nearLeft && nearTop)
        {
            return CropDragMode.TopLeft;
        }

        if (nearRight && nearTop)
        {
            return CropDragMode.TopRight;
        }

        if (nearRight && nearBottom)
        {
            return CropDragMode.BottomRight;
        }

        if (nearLeft && nearBottom)
        {
            return CropDragMode.BottomLeft;
        }

        if (nearLeft && point.Y >= top && point.Y <= bottom)
        {
            return CropDragMode.Left;
        }

        if (nearTop && point.X >= left && point.X <= right)
        {
            return CropDragMode.Top;
        }

        if (nearRight && point.Y >= top && point.Y <= bottom)
        {
            return CropDragMode.Right;
        }

        if (nearBottom && point.X >= left && point.X <= right)
        {
            return CropDragMode.Bottom;
        }

        if (point.X >= left && point.X <= right && point.Y >= top && point.Y <= bottom)
        {
            return CropDragMode.Move;
        }

        return CropDragMode.None;
    }

    private ImageEditRect CreateDefaultCropRect()
    {
        var width = Math.Max(1, _sourcePixelWidth);
        var height = Math.Max(1, _sourcePixelHeight);
        var insetX = Math.Min(width * 0.05, Math.Max(0, (width - MinimumCropSize) / 2));
        var insetY = Math.Min(height * 0.05, Math.Max(0, (height - MinimumCropSize) / 2));
        return new ImageEditRect(
            insetX,
            insetY,
            Math.Max(MinimumCropSize, width - (insetX * 2)),
            Math.Max(MinimumCropSize, height - (insetY * 2)));
    }

    private ImageEditRect MoveCropRect(ImageEditRect rect, double dx, double dy)
    {
        var x = Math.Clamp(rect.X + dx, 0, Math.Max(0, _sourcePixelWidth - rect.Width));
        var y = Math.Clamp(rect.Y + dy, 0, Math.Max(0, _sourcePixelHeight - rect.Height));
        return new ImageEditRect(x, y, rect.Width, rect.Height);
    }

    private ImageEditRect CreateClampedCropRect(double left, double top, double right, double bottom)
    {
        left = Math.Clamp(left, 0, Math.Max(0, _sourcePixelWidth - MinimumCropSize));
        top = Math.Clamp(top, 0, Math.Max(0, _sourcePixelHeight - MinimumCropSize));
        right = Math.Clamp(right, MinimumCropSize, Math.Max(MinimumCropSize, _sourcePixelWidth));
        bottom = Math.Clamp(bottom, MinimumCropSize, Math.Max(MinimumCropSize, _sourcePixelHeight));

        if (right - left < MinimumCropSize)
        {
            if (_cropDragMode is CropDragMode.Left or CropDragMode.TopLeft or CropDragMode.BottomLeft)
            {
                left = Math.Max(0, right - MinimumCropSize);
            }
            else
            {
                right = Math.Min(_sourcePixelWidth, left + MinimumCropSize);
            }
        }

        if (bottom - top < MinimumCropSize)
        {
            if (_cropDragMode is CropDragMode.Top or CropDragMode.TopLeft or CropDragMode.TopRight)
            {
                top = Math.Max(0, bottom - MinimumCropSize);
            }
            else
            {
                bottom = Math.Min(_sourcePixelHeight, top + MinimumCropSize);
            }
        }

        return new ImageEditRect(left, top, right - left, bottom - top);
    }

    private void BeginInlineTextEdit(ImageEditPoint point)
    {
        CancelInlineTextEdit(commit: true);
        _inlineTextPoint = point;
        InlineTextBox.Text = string.Empty;
        InlineTextBox.FontSize = ScaleForDisplay(GetSelectedTextSize());
        InlineTextBox.Foreground = CreateBrush(_currentColor);
        InlineTextBox.Visibility = Visibility.Visible;
        var surfacePoint = MapImageToSurfacePoint(point);
        Canvas.SetLeft(InlineTextBox, surfacePoint.X);
        Canvas.SetTop(InlineTextBox, surfacePoint.Y);
        InlineTextBox.Focus(FocusState.Programmatic);
    }

    private void CommitInlineTextEdit()
    {
        if (_inlineTextPoint is not { } point)
        {
            return;
        }

        var text = InlineTextBox.Text.Trim();
        _inlineTextPoint = null;
        InlineTextBox.Visibility = Visibility.Collapsed;

        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _document.AddOperation(ImageEditOperation.CreateText(
            text,
            _currentColor,
            GetSelectedTextSize(),
            point));
        InvalidateRenderedEditPreview();
        ClearWorkingImageRedoHistory();
        RedrawOperations();
    }

    private void CancelInlineTextEdit(bool commit)
    {
        if (_inlineTextPoint is null)
        {
            return;
        }

        if (commit)
        {
            CommitInlineTextEdit();
            return;
        }

        _inlineTextPoint = null;
        InlineTextBox.Text = string.Empty;
        InlineTextBox.Visibility = Visibility.Collapsed;
    }

    private async void InlineTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (IsControlPressed() && e.Key == VirtualKey.C)
        {
            e.Handled = true;
            await CopyCurrentEditAsync();
            return;
        }

        if (IsControlPressed() && e.Key == VirtualKey.S)
        {
            e.Handled = true;
            await SaveFromKeyboardShortcutAsync();
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            CommitInlineTextEdit();
            FocusEditorRootForKeyboardShortcuts();
            return;
        }

        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CancelInlineTextEdit(commit: false);
            FocusEditorRootForKeyboardShortcuts();
        }
    }

    private void FocusEditorRootForKeyboardShortcuts()
    {
        IntegratedResultRoot.Focus(FocusState.Programmatic);
    }

    private void InlineTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        CommitInlineTextEdit();
    }

    private void CancelPointerInteraction()
    {
        if (_isCropDragging)
        {
            CommitActiveCropEdit();
        }

        CommitActiveDrawingIfPossible();
        _isScrollPanning = false;
        _isStrokeErasing = false;
        _isCropDragging = false;
        ImageSurface.ReleasePointerCaptures();
        RedrawOperations();
    }

    private ImageEditPoint MapPointerToImagePoint(Point point)
    {
        var surfaceWidth = Math.Max(1d, ImageSurface.ActualWidth > 0 ? ImageSurface.ActualWidth : ImageSurface.Width);
        var surfaceHeight = Math.Max(1d, ImageSurface.ActualHeight > 0 ? ImageSurface.ActualHeight : ImageSurface.Height);
        var scaleX = _sourcePixelWidth / surfaceWidth;
        var scaleY = _sourcePixelHeight / surfaceHeight;
        return new ImageEditPoint(
            Math.Clamp(point.X * scaleX, 0, Math.Max(0, _sourcePixelWidth - 1)),
            Math.Clamp(point.Y * scaleY, 0, Math.Max(0, _sourcePixelHeight - 1)));
    }

    private Point MapImageToSurfacePoint(ImageEditPoint point)
    {
        var surfaceWidth = Math.Max(1d, ImageSurface.ActualWidth > 0 ? ImageSurface.ActualWidth : ImageSurface.Width);
        var surfaceHeight = Math.Max(1d, ImageSurface.ActualHeight > 0 ? ImageSurface.ActualHeight : ImageSurface.Height);
        var scaleX = surfaceWidth / Math.Max(1, _sourcePixelWidth);
        var scaleY = surfaceHeight / Math.Max(1, _sourcePixelHeight);
        return new Point(point.X * scaleX, point.Y * scaleY);
    }

    private double ScaleForDisplay(double value)
    {
        return value * _imageZoom;
    }

    private void CommitActiveDrawingIfPossible()
    {
        if (!_isDrawing)
        {
            return;
        }

        _isDrawing = false;
        if (_activePoints.Count >= 2)
        {
            try
            {
                _document.AddOperation(CreateOperationFromPoints(_currentTool, _activePoints));
                InvalidateRenderedEditPreview();
                ClearWorkingImageRedoHistory();
            }
            catch (ArgumentException)
            {
                EditorStatusText.Text = "편집 영역이 너무 작습니다.";
            }
        }

        _activePoints.Clear();
    }

    private ImageEditOperation CreateOperationFromActivePoints()
    {
        return CreateOperationFromPoints(_currentTool, _activePoints);
    }

    private ImageEditOperation CreateOperationFromPoints(
        ImageEditTool tool,
        IReadOnlyList<ImageEditPoint> points)
    {
        return tool switch
        {
            ImageEditTool.Rectangle => ImageEditOperation.CreateRectangle(
                _currentColor,
                GetSelectedThickness(),
                points[0],
                points[^1]),
            ImageEditTool.Ellipse => ImageEditOperation.CreateEllipse(
                _currentColor,
                GetSelectedThickness(),
                points[0],
                points[^1]),
            ImageEditTool.Arrow => ImageEditOperation.CreateArrow(
                _currentColor,
                GetSelectedThickness(),
                points[0],
                points[^1]),
            _ => ImageEditOperation.CreateStroke(
                tool,
                _currentColor,
                GetSelectedThickness(),
                points)
        };
    }

    private ImageEditOperation CreateOperationFromPreviewPoints(IReadOnlyList<ImageEditPoint> points)
    {
        return CreateOperationFromPoints(_currentTool, points);
    }

    private double GetSelectedThickness()
    {
        if (ThicknessComboBox.SelectedItem is ComboBoxItem item
            && double.TryParse(item.Content?.ToString(), out var thickness))
        {
            return thickness;
        }

        return 4;
    }

    private double GetSelectedTextSize()
    {
        if (TextSizeComboBox.SelectedItem is ComboBoxItem item
            && double.TryParse(item.Content?.ToString(), out var size))
        {
            return size;
        }

        return 24;
    }

    private void RedrawOperations(IReadOnlyList<ImageEditPoint>? previewPoints = null)
    {
        DrawingCanvas.Children.Clear();
        CropHandleCanvas.Children.Clear();
        CropHandleCanvas.Visibility = Visibility.Collapsed;
        CropPreviewImage.Visibility = Visibility.Collapsed;
        CropPreviewImage.Clip = null;

        EnsureRenderedEditPreviewImage();
        DrawActivePreviewOperation(previewPoints);

        var cropRect = _editingCropRect ?? _document.CropRect;
        if (cropRect is not null)
        {
            DrawCropHandles(cropRect.Value);
            UpdateCropPreviewImage(cropRect.Value);
        }
    }

    private void InvalidateRenderedEditPreview()
    {
        _editPreviewRevision++;
        _isRenderedEditPreviewRefreshPending = false;
    }

    private void EnsureRenderedEditPreviewImage()
    {
        if (_sourceItem is null || _document.Operations.Count == 0)
        {
            _renderPreviewVersion++;
            _renderedEditPreviewRevision = _editPreviewRevision;
            _isRenderedEditPreviewRefreshPending = false;
            RenderedEditPreviewImage.Source = null;
            RenderedEditPreviewImage.Visibility = Visibility.Collapsed;
            return;
        }

        if (RenderedEditPreviewImage.Source is not null)
        {
            RenderedEditPreviewImage.Visibility = Visibility.Visible;
        }

        if (_renderedEditPreviewRevision == _editPreviewRevision
            && RenderedEditPreviewImage.Source is not null)
        {
            return;
        }

        if (_isRenderedEditPreviewRefreshPending)
        {
            return;
        }

        _isRenderedEditPreviewRefreshPending = true;
        var previewVersion = ++_renderPreviewVersion;
        var editPreviewRevision = _editPreviewRevision;
        _ = UpdateRenderedEditPreviewImageAsync(previewVersion, editPreviewRevision);
    }

    private async Task UpdateRenderedEditPreviewImageAsync(int previewVersion, int editPreviewRevision)
    {
        try
        {
            if (_sourceItem is null)
            {
                return;
            }

            var sourceItemId = _sourceItem.Id;
            var sourcePngBytes = _workingPngBytes.ToArray();
            var previewDocument = _document.CloneCurrentState();
            var pngBytes = await Task.Run(() => _renderService.RenderPng(sourcePngBytes, previewDocument, applyCrop: false));
            var previewImage = await CreateBitmapImageAsync(pngBytes);

            if (_isClosed
                || previewVersion != _renderPreviewVersion
                || editPreviewRevision != _editPreviewRevision
                || _sourceItem is null
                || sourceItemId != _sourceItem.Id)
            {
                return;
            }

            RenderedEditPreviewImage.Source = previewImage;
            RenderedEditPreviewImage.Visibility = Visibility.Visible;
            _renderedEditPreviewRevision = editPreviewRevision;
            if (_currentTool == ImageEditTool.Crop)
            {
                CropPreviewImage.Source = previewImage;
            }
        }
        catch (Exception ex)
        {
            if (!_isClosed
                && previewVersion == _renderPreviewVersion
                && editPreviewRevision == _editPreviewRevision)
            {
                EditorStatusText.Text = $"편집 미리보기를 갱신하지 못했습니다. {ex.Message}";
            }
        }
        finally
        {
            if (previewVersion == _renderPreviewVersion)
            {
                _isRenderedEditPreviewRefreshPending = false;
                if (!_isClosed
                    && editPreviewRevision != _editPreviewRevision
                    && _document.Operations.Count > 0)
                {
                    EnsureRenderedEditPreviewImage();
                    var cropRect = _editingCropRect ?? _document.CropRect;
                    if (cropRect is not null)
                    {
                        UpdateCropPreviewImage(cropRect.Value);
                    }
                }
            }
        }
    }

    private void DrawActivePreviewOperation(IReadOnlyList<ImageEditPoint>? previewPoints)
    {
        if (previewPoints is { Count: >= 2 }
            && _currentTool is ImageEditTool.Pen
                or ImageEditTool.Highlighter
                or ImageEditTool.Rectangle
                or ImageEditTool.Ellipse
                or ImageEditTool.Arrow
                or ImageEditTool.PixelEraser
            && TryCreateOperationFromPreviewPoints(previewPoints, out var previewOperation)
            && previewOperation is not null)
        {
            DrawPreviewOperation(previewOperation);
        }
    }

    private bool TryCreateOperationFromPreviewPoints(
        IReadOnlyList<ImageEditPoint> previewPoints,
        out ImageEditOperation? operation)
    {
        try
        {
            operation = CreateOperationFromPreviewPoints(previewPoints);
            return true;
        }
        catch (ArgumentException)
        {
            operation = null;
            return false;
        }
    }

    private static async Task<BitmapImage> CreateBitmapImageAsync(byte[] pngBytes)
    {
        using var stream = new InMemoryRandomAccessStream();
        using var writer = new DataWriter(stream);
        writer.WriteBytes(pngBytes);
        await writer.StoreAsync();
        await writer.FlushAsync();
        writer.DetachStream();
        stream.Seek(0);

        var image = new BitmapImage();
        await image.SetSourceAsync(stream);
        return image;
    }

    private void DrawPreviewOperation(ImageEditOperation operation)
    {
        switch (operation.Tool)
        {
            case ImageEditTool.Pen:
            case ImageEditTool.Highlighter:
                DrawPreviewStroke(operation);
                break;
            case ImageEditTool.PixelEraser:
                DrawPreviewPixelEraser(operation);
                break;
            case ImageEditTool.Rectangle:
                DrawPreviewRectangle(operation);
                break;
            case ImageEditTool.Ellipse:
                DrawPreviewEllipse(operation);
                break;
            case ImageEditTool.Arrow:
                DrawPreviewArrow(operation);
                break;
            case ImageEditTool.Text:
                DrawPreviewText(operation);
                break;
            case ImageEditTool.StrokeEraser:
                break;
        }
    }

    private void DrawPreviewStroke(ImageEditOperation operation)
    {
        var polyline = new XamlPolyline
        {
            Stroke = CreateBrush(operation.Color, (byte)(operation.Tool == ImageEditTool.Highlighter ? 96 : 255)),
            StrokeThickness = ScaleForDisplay(operation.Thickness),
            StrokeLineJoin = PenLineJoin.Round,
            Points = CreatePointCollection(operation.Points)
        };
        DrawingCanvas.Children.Add(polyline);
    }

    private void DrawPreviewPixelEraser(ImageEditOperation operation)
    {
        var polyline = new XamlPolyline
        {
            Stroke = CreateBrush("#FFFFFF", 180),
            StrokeThickness = ScaleForDisplay(operation.Thickness),
            StrokeLineJoin = PenLineJoin.Round,
            Points = CreatePointCollection(operation.Points)
        };
        DrawingCanvas.Children.Add(polyline);
    }

    private void DrawPreviewRectangle(ImageEditOperation operation)
    {
        var rect = ImageEditRect.FromPoints(operation.Points[0], operation.Points[1]);
        var start = MapImageToSurfacePoint(new ImageEditPoint(rect.X, rect.Y));
        var end = MapImageToSurfacePoint(new ImageEditPoint(rect.X + rect.Width, rect.Y + rect.Height));
        var rectangle = new XamlRectangle
        {
            Width = Math.Abs(end.X - start.X),
            Height = Math.Abs(end.Y - start.Y),
            Fill = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            Stroke = CreateBrush(operation.Color),
            StrokeThickness = ScaleForDisplay(operation.Thickness)
        };

        Canvas.SetLeft(rectangle, Math.Min(start.X, end.X));
        Canvas.SetTop(rectangle, Math.Min(start.Y, end.Y));
        DrawingCanvas.Children.Add(rectangle);
    }

    private void DrawPreviewEllipse(ImageEditOperation operation)
    {
        var rect = ImageEditRect.FromPoints(operation.Points[0], operation.Points[1]);
        var start = MapImageToSurfacePoint(new ImageEditPoint(rect.X, rect.Y));
        var end = MapImageToSurfacePoint(new ImageEditPoint(rect.X + rect.Width, rect.Y + rect.Height));
        var ellipse = new XamlEllipse
        {
            Width = Math.Abs(end.X - start.X),
            Height = Math.Abs(end.Y - start.Y),
            Fill = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            Stroke = CreateBrush(operation.Color),
            StrokeThickness = ScaleForDisplay(operation.Thickness)
        };

        Canvas.SetLeft(ellipse, Math.Min(start.X, end.X));
        Canvas.SetTop(ellipse, Math.Min(start.Y, end.Y));
        DrawingCanvas.Children.Add(ellipse);
    }

    private void DrawPreviewArrow(ImageEditOperation operation)
    {
        var start = MapImageToSurfacePoint(operation.Points[0]);
        var end = MapImageToSurfacePoint(operation.Points[1]);
        var brush = CreateBrush(operation.Color);
        var line = new XamlLine
        {
            X1 = start.X,
            Y1 = start.Y,
            X2 = end.X,
            Y2 = end.Y,
            Stroke = brush,
            StrokeThickness = ScaleForDisplay(operation.Thickness),
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        DrawingCanvas.Children.Add(line);

        var angle = Math.Atan2(end.Y - start.Y, end.X - start.X);
        var headLength = Math.Max(ScaleForDisplay(10), ScaleForDisplay(operation.Thickness) * 4);
        var headAngle = Math.PI / 7;
        var first = new Point(
            end.X - (Math.Cos(angle - headAngle) * headLength),
            end.Y - (Math.Sin(angle - headAngle) * headLength));
        var second = new Point(
            end.X - (Math.Cos(angle + headAngle) * headLength),
            end.Y - (Math.Sin(angle + headAngle) * headLength));

        var arrowHead = new XamlPolyline
        {
            Stroke = brush,
            StrokeThickness = ScaleForDisplay(operation.Thickness),
            StrokeLineJoin = PenLineJoin.Round,
            Points = new PointCollection { end, first, end, second }
        };
        DrawingCanvas.Children.Add(arrowHead);
    }

    private void DrawPreviewText(ImageEditOperation operation)
    {
        var point = MapImageToSurfacePoint(operation.Points[0]);
        var textBlock = new TextBlock
        {
            Text = operation.Text ?? string.Empty,
            Foreground = CreateBrush(operation.Color),
            FontSize = ScaleForDisplay(operation.FontSize)
        };

        Canvas.SetLeft(textBlock, point.X);
        Canvas.SetTop(textBlock, point.Y);
        DrawingCanvas.Children.Add(textBlock);
    }

    private void DrawCropHandles(ImageEditRect rect)
    {
        CropHandleCanvas.Visibility = Visibility.Visible;
        var start = MapImageToSurfacePoint(new ImageEditPoint(rect.X, rect.Y));
        var end = MapImageToSurfacePoint(new ImageEditPoint(rect.X + rect.Width, rect.Y + rect.Height));
        var left = Math.Min(start.X, end.X);
        var top = Math.Min(start.Y, end.Y);
        var width = Math.Abs(end.X - start.X);
        var height = Math.Abs(end.Y - start.Y);
        var border = new XamlRectangle
        {
            Width = width,
            Height = height,
            Fill = new SolidColorBrush(Color.FromArgb(24, 0, 144, 255)),
            Stroke = CreateBrush("#FFFFFF"),
            StrokeDashArray = new DoubleCollection { 4, 2 },
            StrokeThickness = ScaleForDisplay(2)
        };
        Canvas.SetLeft(border, left);
        Canvas.SetTop(border, top);
        CropHandleCanvas.Children.Add(border);

        var centerX = left + (width / 2);
        var centerY = top + (height / 2);
        AddCropHandle(left, top);
        AddCropHandle(centerX, top);
        AddCropHandle(left + width, top);
        AddCropHandle(left + width, centerY);
        AddCropHandle(left + width, top + height);
        AddCropHandle(centerX, top + height);
        AddCropHandle(left, top + height);
        AddCropHandle(left, centerY);
    }

    private void AddCropHandle(double x, double y)
    {
        var handleSize = ScaleForDisplay(CropHandleSize);
        var handle = new XamlRectangle
        {
            Width = handleSize,
            Height = handleSize,
            Fill = CreateBrush("#FFFFFF"),
            Stroke = CreateBrush("#202020"),
            StrokeThickness = ScaleForDisplay(1)
        };
        Canvas.SetLeft(handle, x - (handleSize / 2));
        Canvas.SetTop(handle, y - (handleSize / 2));
        CropHandleCanvas.Children.Add(handle);
    }

    private void UpdateCropPreviewImage(ImageEditRect rect)
    {
        if (_currentTool != ImageEditTool.Crop)
        {
            return;
        }

        CropPreviewImage.Visibility = Visibility.Visible;
        CropPreviewImage.Source = RenderedEditPreviewImage.Source ?? SourceImage.Source;
        var start = MapImageToSurfacePoint(new ImageEditPoint(rect.X, rect.Y));
        var end = MapImageToSurfacePoint(new ImageEditPoint(rect.X + rect.Width, rect.Y + rect.Height));
        var left = Math.Min(start.X, end.X);
        var top = Math.Min(start.Y, end.Y);
        CropPreviewImage.Clip = new RectangleGeometry
        {
            Rect = new Rect(left, top, Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y))
        };
    }

    private PointCollection CreatePointCollection(IEnumerable<ImageEditPoint> points)
    {
        var collection = new PointCollection();
        foreach (var point in points)
        {
            collection.Add(MapImageToSurfacePoint(point));
        }

        return collection;
    }

    private static SolidColorBrush CreateBrush(string htmlColor, byte alpha = 255)
    {
        var color = ParseColor(htmlColor);
        color.A = alpha;
        return new SolidColorBrush(color);
    }

    private static Color ParseColor(string htmlColor)
    {
        var value = htmlColor.TrimStart('#');
        if (value.Length != 6)
        {
            return Color.FromArgb(255, 255, 0, 0);
        }

        return Color.FromArgb(
            255,
            Convert.ToByte(value[..2], 16),
            Convert.ToByte(value.Substring(2, 2), 16),
            Convert.ToByte(value.Substring(4, 2), 16));
    }

    private async void UndoButton_Click(object sender, RoutedEventArgs e)
    {
        await UndoAsync();
    }

    private async void RedoButton_Click(object sender, RoutedEventArgs e)
    {
        await RedoAsync();
    }

    private async void ResetEditButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_hasSourceItem || _sourceItem is null)
        {
            return;
        }

        _workingPngBytes = _sourceItem.PngBytes.ToArray();
        var resetLoadVersion = ++_imageLoadVersion;
        var resetSourceItemId = _sourceItem.Id;
        _document = new ImageEditDocument();
        InvalidateRenderedEditPreview();
        ClearWorkingImageHistory();
        _activePoints.Clear();
        _editingCropRect = null;
        _inlineTextPoint = null;
        InlineTextBox.Visibility = Visibility.Collapsed;
        InlineTextBox.Text = string.Empty;
        if (!await LoadWorkingImageAsync(_workingPngBytes, resetLoadVersion, resetSourceItemId))
        {
            return;
        }

        SelectTool(DefaultEditTool);
        EditorStatusText.Text = "편집 내용을 초기화했습니다.";
    }

    private async Task UndoAsync()
    {
        if (_document.CanUndo)
        {
            _document.Undo();
            InvalidateRenderedEditPreview();
            _editingCropRect = _currentTool == ImageEditTool.Crop
                ? _document.CropRect ?? CreateDefaultCropRect()
                : null;
            RedrawOperations();
            return;
        }

        if (_workingImageUndoStack.Count > 0)
        {
            _workingImageRedoStack.Push(CaptureWorkingImageSnapshot());
            await RestoreWorkingImageSnapshotAsync(_workingImageUndoStack.Pop());
        }
    }

    private async Task RedoAsync()
    {
        if (_document.CanRedo)
        {
            _document.Redo();
            InvalidateRenderedEditPreview();
            _editingCropRect = _currentTool == ImageEditTool.Crop
                ? _document.CropRect ?? CreateDefaultCropRect()
                : null;
            RedrawOperations();
            return;
        }

        if (_workingImageRedoStack.Count > 0)
        {
            _workingImageUndoStack.Push(CaptureWorkingImageSnapshot());
            await RestoreWorkingImageSnapshotAsync(_workingImageRedoStack.Pop());
        }
    }

    private async Task RestoreWorkingImageSnapshotAsync(WorkingImageSnapshot snapshot)
    {
        _workingPngBytes = snapshot.PngBytes.ToArray();
        _document = snapshot.Document.CloneWithHistory();
        InvalidateRenderedEditPreview();
        _activePoints.Clear();
        _editingCropRect = null;
        _inlineTextPoint = null;
        _isDrawing = false;
        _isScrollPanning = false;
        _isStrokeErasing = false;
        _isCropDragging = false;
        _hasUncommittedCropEdit = false;
        ImageSurface.ReleasePointerCaptures();
        InlineTextBox.Visibility = Visibility.Collapsed;
        InlineTextBox.Text = string.Empty;
        var restoreLoadVersion = ++_imageLoadVersion;
        var restoreSourceItemId = _sourceItem?.Id;
        if (!await LoadWorkingImageAsync(_workingPngBytes, restoreLoadVersion, restoreSourceItemId))
        {
            return;
        }

        SelectTool(DefaultEditTool);
    }

    private async void CopyEditButton_Click(object sender, RoutedEventArgs e)
    {
        await CopyCurrentEditAsync();
    }

    private async Task CopyCurrentEditAsync()
    {
        if (!TryBeginOutputAction())
        {
            return;
        }

        try
        {
            CommitInlineTextEdit();
            var copied = await AppServices.Clipboard.CopyPngAsync(RenderCurrentPng());
            EditorStatusText.Text = copied
                ? "편집본을 클립보드에 복사했습니다."
                : "클립보드 복사에 실패했습니다.";
        }
        catch (Exception ex)
        {
            EditorStatusText.Text = $"클립보드 복사에 실패했습니다. {ex.Message}";
        }
        finally
        {
            EndOutputAction();
        }
    }

    private async void SaveEditButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveCurrentEditAsync();
    }

    private async void SaveAllHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveAllHistoryAsync();
    }

    private async void DeleteAllHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        var items = AppServices.History.Items.ToArray();
        if (items.Length == 0)
        {
            return;
        }

        await DeleteHistoryItemsAsync(items);
    }

    private async Task SaveCurrentEditAsync()
    {
        if (!TryBeginOutputAction())
        {
            return;
        }

        try
        {
            CommitInlineTextEdit();
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                SuggestedFileName = $"EzShot_Edit_{DateTimeOffset.Now:yyyyMMdd_HHmmss}"
            };
            picker.FileTypeChoices.Add("PNG 이미지", new List<string> { ".png" });
            InitializeWithWindow.Initialize(picker, _hwnd);

            StorageFile? file;
            using (SuspendTopmostForModalDialog())
            {
                file = await picker.PickSaveFileAsync();
            }

            if (file is null)
            {
                EditorStatusText.Text = "저장이 취소되었습니다.";
                return;
            }

            await FileIO.WriteBytesAsync(file, RenderCurrentPng());
            EditorStatusText.Text = $"{file.Name} 저장이 완료되었습니다.";
            OpenSavedFolder(file.Path);
        }
        catch (Exception ex)
        {
            EditorStatusText.Text = $"저장에 실패했습니다. {ex.Message}";
        }
        finally
        {
            EndOutputAction();
        }
    }

    private async Task SaveFromKeyboardShortcutAsync()
    {
        var selectedItems = GetSelectedHistoryItems();
        if (selectedItems.Length > 1)
        {
            await SaveSelectedHistoryAsync(selectedItems);
            return;
        }

        await SaveCurrentEditAsync();
    }

    private void OpenSavedFolder(string outputPath)
    {
        var directory = Path.GetDirectoryName(outputPath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return;
        }

        OpenFolder(directory);
    }

    private void OpenFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = folderPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            EditorStatusText.Text = $"저장은 완료됐지만 저장 폴더를 열 수 없습니다. {ex.Message}";
        }
    }

    private byte[] RenderCurrentPng()
    {
        if (!_hasSourceItem || _sourceItem is null)
        {
            throw new InvalidOperationException("선택된 캡처가 없습니다.");
        }

        CommitPendingEditInteractions();
        return _renderService.RenderPng(_workingPngBytes, _document);
    }

    private void CloseEditButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void EditorWindowRoot_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (IsInlineTextInputEvent(e))
        {
            return;
        }

        if (e.Key == VirtualKey.Escape && TryCloseOpenEditorSelectionPopup(e))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Enter && _currentTool == ImageEditTool.Crop)
        {
            e.Handled = true;
            FocusEditorRootForKeyboardShortcuts();
            await ApplyCropEditFromKeyboardAsync();
            return;
        }

        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            if (_inlineTextPoint is not null)
            {
                CancelInlineTextEdit(commit: false);
                return;
            }

            if (IsCropEditActive())
            {
                CancelCropEditFromKeyboard();
                return;
            }

            if (_currentTool == ImageEditTool.Text)
            {
                CancelTextToolFromKeyboard();
                return;
            }

            if (TryCancelActiveToolModeFromKeyboard())
            {
                return;
            }

            Close();
            return;
        }

        if (e.Key == VirtualKey.Delete && _inlineTextPoint is null)
        {
            e.Handled = true;
            await DeleteSelectedHistoryItemsAsync();
            return;
        }

        if (IsControlPressed() && e.Key == VirtualKey.Z)
        {
            e.Handled = true;
            await UndoAsync();
            return;
        }

        if (IsControlPressed() && e.Key == VirtualKey.Y)
        {
            e.Handled = true;
            await RedoAsync();
            return;
        }

        if (IsControlPressed() && e.Key == VirtualKey.C)
        {
            e.Handled = true;
            await CopyCurrentEditAsync();
            return;
        }

        if (IsControlPressed() && e.Key == VirtualKey.S)
        {
            e.Handled = true;
            await SaveFromKeyboardShortcutAsync();
        }
    }

    private bool IsInlineTextInputEvent(KeyRoutedEventArgs e)
    {
        if (IsEventSourceWithinInlineTextBox(e.OriginalSource))
        {
            return true;
        }

        if (_inlineTextPoint is null || InlineTextBox.Visibility != Visibility.Visible)
        {
            return false;
        }

        return InlineTextBox.FocusState != FocusState.Unfocused;
    }

    private bool TryCloseOpenEditorSelectionPopup(KeyRoutedEventArgs e)
    {
        _isClosingEditorSelectionPopupFromRoot = true;
        try
        {
            if (TryCloseOpenComboBox(DrawToolSelector)
                || TryCloseOpenComboBox(ShapeToolSelector)
                || TryCloseOpenComboBox(EraserToolSelector)
                || TryCloseOpenComboBox(ColorSelector)
                || TryCloseOpenComboBox(ThicknessComboBox)
                || TryCloseOpenComboBox(TextSizeComboBox))
            {
                _suppressNextEscapeCloseFromEditorSelectionPopup = false;
                _isEditorSelectionPopupOpenOrClosing = false;
                FocusEditorRootForKeyboardShortcuts();
                return true;
            }
        }
        finally
        {
            _isClosingEditorSelectionPopupFromRoot = false;
        }

        if (e.Handled && _suppressNextEscapeCloseFromEditorSelectionPopup)
        {
            _suppressNextEscapeCloseFromEditorSelectionPopup = false;
            _isEditorSelectionPopupOpenOrClosing = false;
            FocusEditorRootForKeyboardShortcuts();
            return true;
        }

        if (_isEditorSelectionPopupOpenOrClosing)
        {
            _suppressNextEscapeCloseFromEditorSelectionPopup = false;
            _isEditorSelectionPopupOpenOrClosing = false;
            FocusEditorRootForKeyboardShortcuts();
            return true;
        }

        if (IsEventSourceWithinEditorSelectionComboBox(e.OriginalSource))
        {
            _suppressNextEscapeCloseFromEditorSelectionPopup = false;
            _isEditorSelectionPopupOpenOrClosing = false;
            FocusEditorRootForKeyboardShortcuts();
            return true;
        }

        return false;
    }

    private static bool TryCloseOpenComboBox(ComboBox comboBox)
    {
        if (!comboBox.IsDropDownOpen)
        {
            return false;
        }

        comboBox.IsDropDownOpen = false;
        return true;
    }

    private void RegisterEditorSelectionComboBoxes()
    {
        RegisterEditorSelectionComboBox(DrawToolSelector);
        RegisterEditorSelectionComboBox(ShapeToolSelector);
        RegisterEditorSelectionComboBox(EraserToolSelector);
        RegisterEditorSelectionComboBox(ColorSelector);
        RegisterEditorSelectionComboBox(ThicknessComboBox);
        RegisterEditorSelectionComboBox(TextSizeComboBox);
    }

    private void RegisterEditorSelectionComboBox(ComboBox comboBox)
    {
        comboBox.DropDownOpened += EditorSelectionComboBox_DropDownOpened;
        comboBox.DropDownClosed += EditorSelectionComboBox_DropDownClosed;
        comboBox.SelectionChanged += EditorSelectionComboBox_SelectionChanged;
    }

    private void EditorSelectionComboBox_DropDownOpened(object? sender, object e)
    {
        _suppressNextEscapeCloseFromEditorSelectionPopup = false;
        _isEditorSelectionPopupOpenOrClosing = true;
    }

    private void EditorSelectionComboBox_DropDownClosed(object? sender, object e)
    {
        if (!_isClosingEditorSelectionPopupFromRoot && IsEscapePressed())
        {
            _suppressNextEscapeCloseFromEditorSelectionPopup = true;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsAnyEditorSelectionComboBoxOpen())
            {
                return;
            }

            _isEditorSelectionPopupOpenOrClosing = false;
            if (!IsEscapePressed())
            {
                _suppressNextEscapeCloseFromEditorSelectionPopup = false;
            }
        });
    }

    private void EditorSelectionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isWindowInitialized || _isToolSelectorUpdateInternal)
        {
            return;
        }

        FocusEditorRootForKeyboardShortcuts();
    }

    private bool IsAnyEditorSelectionComboBoxOpen()
    {
        return DrawToolSelector.IsDropDownOpen
            || ShapeToolSelector.IsDropDownOpen
            || EraserToolSelector.IsDropDownOpen
            || ColorSelector.IsDropDownOpen
            || ThicknessComboBox.IsDropDownOpen
            || TextSizeComboBox.IsDropDownOpen;
    }

    private bool IsEventSourceWithinInlineTextBox(object? source)
    {
        return IsEventSourceWithinElement(source, InlineTextBox);
    }

    private bool IsEventSourceWithinEditorSelectionComboBox(object? source)
    {
        return IsEventSourceWithinElement(source, DrawToolSelector)
            || IsEventSourceWithinElement(source, ShapeToolSelector)
            || IsEventSourceWithinElement(source, EraserToolSelector)
            || IsEventSourceWithinElement(source, ColorSelector)
            || IsEventSourceWithinElement(source, ThicknessComboBox)
            || IsEventSourceWithinElement(source, TextSizeComboBox);
    }

    private static bool IsEventSourceWithinElement(object? source, DependencyObject target)
    {
        if (ReferenceEquals(source, target))
        {
            return true;
        }

        if (source is not DependencyObject current)
        {
            return false;
        }

        while (current is not null)
        {
            if (ReferenceEquals(current, target))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private static bool IsControlPressed()
    {
        return (GetAsyncKeyState(VirtualKeyControl) & KeyStatePressed) != 0;
    }

    private static bool IsEscapePressed()
    {
        return (GetAsyncKeyState(VirtualKeyEscape) & KeyStatePressed) != 0;
    }

    private void BringWindowAboveHistory()
    {
        TrySetWindowPosition(HwndTopmost, SwpNoMove | SwpNoSize | SwpShowWindow);
        SetForegroundWindow(_hwnd);
    }

    private void KeepWindowTopmost()
    {
        TrySetWindowPosition(HwndTopmost, SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    private void ClearWindowTopmost()
    {
        TrySetWindowPosition(HwndNotopmost, SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    private void TrySetWindowPosition(nint insertAfter, uint flags)
    {
        if (SetWindowPos(
            _hwnd,
            insertAfter,
            0,
            0,
            0,
            0,
            flags))
        {
            return;
        }

        var error = Marshal.GetLastWin32Error();
        throw new InvalidOperationException($"편집 창 topmost 상태를 변경하지 못했습니다. Win32 오류: {error}.");
    }

    private void RestoreTopmostAfterModalDialog()
    {
        if (!_isClosed)
        {
            KeepWindowTopmost();
        }
    }

    private sealed record WorkingImageSnapshot(byte[] PngBytes, ImageEditDocument Document);

    private sealed class RecentCaptureEntry
    {
        public RecentCaptureEntry(ScreenshotHistoryItem item)
        {
            Item = item;
            _ = LoadThumbnailAsync(item, Thumbnail);
        }

        public ScreenshotHistoryItem Item { get; }

        public BitmapImage Thumbnail { get; } = new();

        public string Title => Item.CaptureMode;

        public string CapturedAtText => Item.CapturedAt.ToString("yyyy-MM-dd HH:mm:ss");

        private static async Task LoadThumbnailAsync(ScreenshotHistoryItem item, BitmapImage thumbnail)
        {
            try
            {
                using var stream = new InMemoryRandomAccessStream();
                using var writer = new DataWriter(stream);
                writer.WriteBytes(item.PngBytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
                stream.Seek(0);

                await thumbnail.SetSourceAsync(stream);
            }
            catch
            {
                // 썸네일 로드 실패는 목록 표시만 비워두고 원본 캡처 데이터는 유지합니다.
            }
        }
    }

    private sealed class EmptyTopmostScope : IDisposable
    {
        public static readonly EmptyTopmostScope Instance = new();

        private EmptyTopmostScope()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class TopmostRestoreScope : IDisposable
    {
        private ImageEditorWindow? _window;

        public TopmostRestoreScope(ImageEditorWindow window)
        {
            _window = window;
        }

        public void Dispose()
        {
            _window?.RestoreTopmostAfterModalDialog();
            _window = null;
        }
    }

    private enum CropDragMode
    {
        None,
        Move,
        TopLeft,
        Top,
        TopRight,
        Right,
        BottomRight,
        Bottom,
        BottomLeft,
        Left
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        nint hwnd,
        nint hwndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);
}
