using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using EzShot.App.Services;
using EzShot.Core.History;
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

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow : Window
{
    private const int KeyStatePressed = 0x8000;
    private const int VirtualKeyControl = 0x11;
    private const int VirtualKeyEscape = 0x1B;
    private const nint HwndNotopmost = -2;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const double MinimumImageZoom = 0.05d;
    private const double MaximumImageZoom = 8d;
    private const double ImageZoomStep = 1.12d;
    private static readonly Color TitleBarSurfaceColor = Color.FromArgb(255, 32, 32, 32);
    private static readonly Color TitleBarButtonForegroundColor = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color TitleBarButtonHoverBackgroundColor = Color.FromArgb(255, 45, 45, 45);
    private static readonly Color TitleBarButtonPressedBackgroundColor = Color.FromArgb(255, 58, 58, 58);
    private static ImageEditorWindow? _current;
    private static bool _isHiddenForCaptureOrRecording;

    private readonly ObservableCollection<RecentCaptureEntry> _recentCaptures = new();
    private readonly INotifyCollectionChanged _historyChanges = AppServices.History.Items;
    private readonly nint _hwnd;
    private ScreenshotHistoryItem? _sourceItem;
    private bool _isWindowInitialized, _isClosed, _isScrollPanning, _isOutputActionInProgress;
    private bool _isHistorySelectionInternal, _isSwitchingHistoryItem, _hasSourceItem;
    private bool _suppressNextEscapeCloseFromEditorSelectionPopup, _isClosingEditorSelectionPopupFromRoot, _isEditorSelectionPopupOpenOrClosing;
    private Point _scrollPanStartPoint;
    private double _scrollPanStartHorizontalOffset, _scrollPanStartVerticalOffset;
    private double _imageZoom = 1d;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _imageWindowFitTimer;
    private int _imageLoadVersion, _sourcePixelWidth, _sourcePixelHeight;
    private Task _sourceImageLoadTask = Task.CompletedTask;
    private string _currentColor = "#E5484D";

    // 최신 확정 기록을 조회하여 통합 결과창의 이미지와 도구 화면을 초기화합니다.
    private ImageEditorWindow(ScreenshotHistoryItem? sourceItem)
    {
        if (sourceItem is not null)
            sourceItem = AppServices.History.Items.FirstOrDefault(item => item.Id == sourceItem.Id) ?? sourceItem;
        InitializeComponent();
        RegisterEditorSelectionComboBoxes();
        IntegratedResultRoot.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(EditorUiRoot_KeyDown), true);
        IntegratedResultRoot.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler(EditorModifierKeyChanged), true);
        IntegratedResultRoot.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler(Eyedropper_KeyUp), true);
        Activated += EditorModifierActivationChanged;
        _isWindowInitialized = true;
        _sourceItem = sourceItem;
        _hasSourceItem = sourceItem is not null;
        _hwnd = WindowNative.GetWindowHandle(this);
        ApplySelectedColor();
        InitializeEditorUi();
        ApplyIntegratedTitleBar();
        AppWindow.Resize(WindowSizingPolicy.GetImageEditorWindowSize(AppWindow));
        if (AppServices.SettingsLoaded) _ = new WindowStateController(this, "ImageEditor");
        RecentCaptureListView.ItemsSource = _recentCaptures;
        _historyChanges.CollectionChanged += HistoryItems_CollectionChanged;
        Closed += ImageEditorWindow_Closed;
        RefreshHistoryItems();
        if (sourceItem is not null)
        {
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

    // 기존 편집을 자동 확정한 뒤 지정한 결과 이미지의 비동기 로딩 완료를 확인합니다.
    public static async Task<bool> OpenAndConfirmImageAsync(ScreenshotHistoryItem sourceItem)
    {
        await OpenOrActivateAsync(sourceItem);
        var window = _current;
        if (window is null || window._sourceItem?.Id != sourceItem.Id) return false;
        var loadVersion = window._imageLoadVersion;
        await window._sourceImageLoadTask;
        return ReferenceEquals(_current, window) && window._sourceItem?.Id == sourceItem.Id
            && loadVersion == window._imageLoadVersion && window._session is not null;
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

    // 편집 결과 교체는 기존 목록 항목만 갱신하여 다중 선택과 현재 세션을 유지합니다.
    private void HistoryItems_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Replace && e.NewItems is not null)
        {
            foreach (ScreenshotHistoryItem item in e.NewItems)
            {
                _recentCaptures.FirstOrDefault(entry => entry.Item.Id == item.Id)?.UpdateItem(item);
                if (_sourceItem?.Id == item.Id) _sourceItem = item;
            }
            return;
        }
        RefreshHistoryItems();
    }

    // 기록 갱신 중 선택 이벤트를 억제하고 살아 있는 다중 선택을 식별자로 복원합니다.
    private void RefreshHistoryItems()
    {
        var selectedIds = GetSelectedHistoryItems().Select(item => item.Id).ToHashSet();
        var anchorId = _captureSelectionAnchor >= 0 && _captureSelectionAnchor < _recentCaptures.Count
            ? _recentCaptures[_captureSelectionAnchor].Item.Id : (Guid?)null;
        _isHistorySelectionInternal = true;
        try
        {
            _recentCaptures.Clear();
            foreach (var item in AppServices.History.Items)
                _recentCaptures.Add(new RecentCaptureEntry(item));
            foreach (var entry in _recentCaptures.Where(entry => selectedIds.Contains(entry.Item.Id)))
                RecentCaptureListView.SelectedItems.Add(entry);
            _captureSelectionAnchor = _recentCaptures.ToList().FindIndex(entry => entry.Item.Id == anchorId);
        }
        finally { _isHistorySelectionInternal = false; }
        UpdateOutputActionButtons();

        if (_recentCaptures.Count == 0)
        {
            SetHistorySelection(null);
            if (!_hasSourceItem || !HasPendingEdit())
            {
                ClearCurrentSourceItem();
            }

            return;
        }

        if (RecentCaptureListView.SelectedItems.Count == 0 && _sourceItem is not null)
            SetHistorySelection(_recentCaptures.FirstOrDefault(entry => entry.Item.Id == _sourceItem.Id));
    }

    // 조합키 선택은 편집 대상을 유지하고 일반 단일 선택만 현재 편집을 확정해 전환합니다.
    private async void RecentCaptureListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateHistorySelectionActions();
        if (_isHistorySelectionInternal || _isSwitchingHistoryItem)
        {
            return;
        }

        if (RecentCaptureListView.SelectedItems.Count != 1 || _historyNativeDragActive || _isOutputActionInProgress) return;
        if (IsControlPressed() || (GetAsyncKeyState(0x10) & KeyStatePressed) != 0) return;

        if (RecentCaptureListView.SelectedItem is not RecentCaptureEntry entry)
        {
            return;
        }

        _captureSelectionAnchor = _recentCaptures.IndexOf(entry);

        if (!await TrySwitchSourceItemAsync(entry.Item, restoreHistorySelection: false))
        {
            if (_sourceItem is null) SetHistorySelection(null);
            else RestoreHistorySelection(_sourceItem.Id);
        }
    }

    // 목록 선택과 새 캡처 표시 모두 현재 편집을 보존한 뒤 대상 기록으로 전환합니다.
    private async Task<bool> TrySwitchSourceItemAsync(ScreenshotHistoryItem sourceItem, bool restoreHistorySelection = true)
    {
        if (_hasSourceItem && _sourceItem?.Id == sourceItem.Id)
        {
            return true;
        }

        if (_isSwitchingHistoryItem || _isOutputActionInProgress) return false;
        _isSwitchingHistoryItem = true;
        try
        {
            if (!await CommitCurrentHistoryEditAsync() || _isClosed) return false;
            SetSourceItem(sourceItem, restoreHistorySelection);
            return true;
        }
        finally { _isSwitchingHistoryItem = false; }
    }

    // 미완료 텍스트·영역·효과를 확정하고 원본과 별개의 PNG로 현재 기록에 보관합니다.
    private async Task<bool> CommitCurrentHistoryEditAsync()
    {
        try
        {
            await _sourceImageLoadTask;
            if (_isClosed) return false;
            if (_session is not { } session || _sourceItem is not { } item) return true;
            if (_isEffectApplying && !await _effectApplyTask) return false;
            CommitInlineTextEdit();
            if (session.PendingRegion is not null && !session.Execute(session.ToolId))
                throw new InvalidOperationException("선택 영역을 적용할 수 없습니다.");
            if (EditorEffectPanel.Visibility == Visibility.Visible &&
                (_selectedEffect is not null || _selectedUiToolId != "Effects") &&
                !await ApplySelectedEffectAsync()) return false;
            if (_isClosed || !ReferenceEquals(session, _session)) return false;
            if (session.ContentVersion == _committedHistoryContentVersion) return true;
            var editedPng = session.HasChanges ? session.RenderPng() : null;
            var updated = AppServices.History.UpdateEditedImage(item.Id, editedPng);
            if (updated is null)
                throw new InvalidOperationException("편집 결과를 보관할 캡처 기록이 없습니다.");
            _sourceItem = updated;
            _committedHistoryContentVersion = session.ContentVersion;
            return true;
        }
        catch (Exception ex)
        {
            if (!_isClosed) EditorStatusText.Text = $"편집 결과를 보관하지 못해 현재 이미지에 머무릅니다. {ex.Message}";
            return false;
        }
    }

    // 기록 자체를 삭제할 때만 아직 남아 있는 편집을 버릴지 확인합니다.
    private async Task<bool> ConfirmDiscardHistoryItemAsync()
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
            Content = "현재 캡처의 편집 내용도 함께 삭제됩니다. 이 기록을 삭제할까요?",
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

    // 중복 출력을 차단하고 출력 작업을 시작합니다.
    private bool TryBeginOutputAction()
    {
        if (_isOutputActionInProgress || _isDeletingHistoryItems || _historyNativeDragActive || _isEffectApplying || (_hasSourceItem && _session is null))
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

    // 세션 준비와 작업 진행 상태에 맞춰 새 캔버스·저장·복사 버튼을 갱신합니다.
    private void UpdateOutputActionButtons()
    {
        UpdateHistorySelectionActions();
        if (BlankCanvasButton is not null)
            BlankCanvasButton.IsEnabled = !_isClosed && !_isOutputActionInProgress && !_isEffectApplying && !_isSwitchingHistoryItem && !_historyNativeDragActive;
        if (CopyEditButton is not null)
        {
            CopyEditButton.IsEnabled = _session is not null && !_isOutputActionInProgress && !_isEffectApplying;
        }

        if (SaveEditButton is not null)
        {
            SaveEditButton.IsEnabled = _session is not null && !_isOutputActionInProgress && !_isEffectApplying;
        }

        if (SaveAllHistoryButton is not null)
        {
            SaveAllHistoryButton.IsEnabled = _session is not null && _recentCaptures.Count > 0 && !_isOutputActionInProgress && !_isEffectApplying;
        }
    }

    private void RestoreHistorySelection(Guid itemId)
    {
        var entry = _recentCaptures.FirstOrDefault(candidate => candidate.Item.Id == itemId);
        SetHistorySelection(entry);
    }

    // 명시적인 기록 전환은 단일 선택과 Shift 범위의 기준점을 함께 복원합니다.
    private void SetHistorySelection(RecentCaptureEntry? entry)
    {
        _isHistorySelectionInternal = true;
        try
        {
            RecentCaptureListView.SelectedItems.Clear();
            if (entry is not null) RecentCaptureListView.SelectedItems.Add(entry);
            _captureSelectionAnchor = entry is null ? -1 : _recentCaptures.IndexOf(entry);
        }
        finally
        {
            _isHistorySelectionInternal = false;
        }
        UpdateHistorySelectionActions();
    }

    // 선택 묶음만 삭제하며 파일 전달 중인 목록 변경은 차단합니다.
    private async Task DeleteSelectedHistoryItemsAsync()
    {
        if (_isOutputActionInProgress || _historyNativeDragActive || _isSwitchingHistoryItem) return;
        var selectedItems = RecentCaptureListView.SelectedItems
            .OfType<RecentCaptureEntry>()
            .Select(entry => entry.Item)
            .ToArray();

        await DeleteHistoryItemsAsync(selectedItems);
    }

    // 선택 항목을 화면의 목록 순서로 반환합니다.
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

    // 삭제 확인이 중복으로 열리지 않게 잠근 뒤 요청한 기록만 한 번 제거합니다.
    private async Task DeleteHistoryItemsAsync(ScreenshotHistoryItem[] items)
    {
        if (items.Length == 0 || _isDeletingHistoryItems || _isOutputActionInProgress || _historyNativeDragActive) return;
        _isDeletingHistoryItems = true;
        UpdateHistorySelectionActions();
        try
        {
            if (!await ConfirmRemovingCurrentSourceIfNeededAsync(items) || _isClosed) return;
            AppServices.History.RemoveMany(items);
            SelectAvailableHistoryAfterRemoval(items);
            EditorStatusText.Text = items.Length == 1
                ? "선택한 캡처를 삭제했습니다."
                : $"{items.Length}개 캡처를 삭제했습니다.";
        }
        finally
        {
            _isDeletingHistoryItems = false;
            if (!_isClosed) UpdateHistorySelectionActions();
        }
    }

    // 삭제 대상에 현재 편집 기록이 포함된 경우에만 삭제 확인을 요청합니다.
    private async Task<bool> ConfirmRemovingCurrentSourceIfNeededAsync(ScreenshotHistoryItem[] items)
    {
        if (_sourceItem is null
            || !items.Any(item => item.Id == _sourceItem.Id)
            || !HasPendingEdit())
        {
            return true;
        }

        return await ConfirmDiscardHistoryItemAsync();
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

    // 현재 세션은 즉시 합성하고 다른 기록은 마지막 확정 결과를 저장합니다.
    private byte[] GetHistorySavePngBytes(ScreenshotHistoryItem item)
    {
        if (_hasSourceItem && _sourceItem is not null && item.Id == _sourceItem.Id)
        {
            return RenderCurrentPng();
        }

        return (AppServices.History.Items.FirstOrDefault(current => current.Id == item.Id) ?? item).DisplayPngBytes;
    }

    // 기존 이미지 로딩을 시작하고 스크롤 결과 표시 확인용 작업을 보관합니다.
    private void QueueLoadSourceImage(ScreenshotHistoryItem item)
    {
        var loadVersion = ++_imageLoadVersion;
        _sourceImageLoadTask = LoadSourceImageAsync(item, loadVersion);
    }

    // 현재 표시 영역에 이미지 전체가 들어오는 배율로 맞추고 스크롤 위치를 초기화합니다.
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

    // 이미지·텍스트·픽셀 변형의 표시 배율과 엔진의 화면 기준 선택 허용 범위를 갱신합니다.
    private void ApplyImageSurfaceZoom(double zoom)
    {
        if (_sourcePixelWidth <= 0 || _sourcePixelHeight <= 0)
        {
            return;
        }

        _imageZoom = Math.Clamp(zoom, MinimumImageZoom, MaximumImageZoom);
        _session?.SetInteractionScale(_imageZoom);
        ImageSurface.Width = _sourcePixelWidth * _imageZoom;
        ImageSurface.Height = _sourcePixelHeight * _imageZoom;
        SourceImage.Width = ImageSurface.Width;
        SourceImage.Height = ImageSurface.Height;
        UpdateDrawingDisplayTransform();
        UpdateAnnotationDisplayTransform();
        UpdateInlineTextLayout();
        UpdatePixelTransformDisplay();
        UpdateEditorUiImageState();
        DrawSelectionHandles();
    }

    // 창 종료 시 외부 열기를 취소하고 세션 자원과 기록 이벤트를 해제합니다.
    private void ImageEditorWindow_Closed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        _externalImageLifetime.Cancel();
        if (_imageWindowFitTimer is not null)
        {
            _imageWindowFitTimer.Stop();
            _imageWindowFitTimer.Tick -= ImageWindowFitTimer_Tick;
            _imageWindowFitTimer = null;
        }
        DisposeSession();
        Closed -= ImageEditorWindow_Closed;
        _historyChanges.CollectionChanged -= HistoryItems_CollectionChanged;
        if (ReferenceEquals(_current, this))
        {
            _current = null;
            _isHiddenForCaptureOrRecording = false;
        }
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

    private void FocusEditorRootForKeyboardShortcuts()
    {
        IntegratedResultRoot.Focus(FocusState.Programmatic);
    }

    // 선 굵기 입력값을 읽고 비어 있는 입력은 현재 엔진 값 또는 기본값으로 유지합니다.
    private double GetSelectedThickness() => double.IsFinite(ThicknessNumberBox.Value)
        ? ThicknessNumberBox.Value : _session?.GetOption("thickness") is double value ? value : 4;

    // 글자 크기 입력값을 읽고 비어 있는 입력은 현재 엔진 값 또는 기본값으로 유지합니다.
    private double GetSelectedTextSize() => double.IsFinite(TextSizeNumberBox.Value)
        ? TextSizeNumberBox.Value : _session?.GetOption("fontSize") is double value ? value : 24;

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

    private async void CopyEditButton_Click(object sender, RoutedEventArgs e)
    {
        await CopyCurrentEditAsync();
    }

    // 실제 복사 요청을 공통 확정·인코딩 경로와 시스템 클립보드 수신기에 연결합니다.
    private Task CopyCurrentEditAsync() => CopyCurrentEditToAsync(AppServices.Clipboard.CopyPngAsync);

    // 원본 편집 결과를 확정한 뒤 지정한 수신기에 전달하고 출력 작업 상태를 정리합니다.
    private async Task CopyCurrentEditToAsync(Func<byte[], Task<bool>> receivePng)
    {
        ArgumentNullException.ThrowIfNull(receivePng);
        if (!TryBeginOutputAction())
        {
            return;
        }

        try
        {
            CommitInlineTextEdit();
            var copied = await receivePng(RenderCurrentPng());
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

    // 진행 중 입력을 확정하고 동일 ShareX 합성 결과를 PNG로 반환합니다.
    private byte[] RenderCurrentPng()
    {
        if (!_hasSourceItem || _sourceItem is null)
        {
            throw new InvalidOperationException("선택된 캡처가 없습니다.");
        }

        CommitInlineTextEdit();
        return _session?.RenderPng() ?? throw new InvalidOperationException("이미지 로딩 중입니다.");
    }

    private void CloseEditButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    // 실제로 남아 있는 색상·분류·동적 선택창만 Escape로 닫습니다.
    private bool TryCloseOpenEditorSelectionPopup(KeyRoutedEventArgs e)
    {
        _isClosingEditorSelectionPopupFromRoot = true;
        try
        {
            if (TryCloseOpenEditorToolMenu()
                || TryCloseOpenComboBox(ColorSelector)
                || _dynamicUiComboBoxes.Any(TryCloseOpenComboBox))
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

    // 색상 선택창의 포커스와 Escape 처리를 등록합니다.
    private void RegisterEditorSelectionComboBoxes()
    {
        RegisterEditorSelectionComboBox(ColorSelector);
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

    // 색상 선택은 공통 옵션을 반영하고 선택 목록을 닫은 뒤 포커스를 복원합니다.
    private void EditorSelectionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isWindowInitialized || _synchronizingSelection)
        {
            return;
        }

        if (ReferenceEquals(sender, ColorSelector)) ApplyCommonOptions();
        FocusEditorRootForKeyboardShortcuts();
    }

    // 현재 분류 메뉴와 색상·동적 속성 선택창의 열림 상태를 확인합니다.
    private bool IsAnyEditorSelectionComboBoxOpen()
    {
        return _openUiToolMenu is not null
            || ColorSelector.IsDropDownOpen
            || _dynamicUiComboBoxes.Any(comboBox => comboBox.IsDropDownOpen);
    }

    // 키 입력이 색상 또는 동적 선택 목록에서 왔는지 확인합니다.
    private bool IsEventSourceWithinEditorSelectionComboBox(object? source)
    {
        return IsEventSourceWithinElement(source, ColorSelector)
            || _dynamicUiComboBoxes.Any(comboBox => IsEventSourceWithinElement(source, comboBox));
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

    // 편집창을 열 때 앞으로 활성화하되 항상 위 상태로 고정하지 않습니다.
    private void BringWindowAboveHistory()
    {
        TrySetWindowPosition(HwndNotopmost, SwpNoMove | SwpNoSize | SwpShowWindow);
        SetForegroundWindow(_hwnd);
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

    // 대화상자를 닫아도 편집창은 일반 창 순서를 유지합니다.
    private void RestoreTopmostAfterModalDialog()
    {
        if (!_isClosed)
        {
            ClearWindowTopmost();
        }
    }


    private sealed class RecentCaptureEntry : INotifyPropertyChanged
    {
        // 기록 항목과 마지막 확정 이미지를 목록에 표시합니다.
        public RecentCaptureEntry(ScreenshotHistoryItem item)
        {
            Item = item;
            _ = LoadThumbnailAsync(item);
        }

        public ScreenshotHistoryItem Item { get; private set; }

        public BitmapImage Thumbnail { get; private set; } = new();
        public event PropertyChangedEventHandler? PropertyChanged;

        // 목록 객체를 유지한 채 확정 결과를 바꿔 선택 상태를 보존합니다.
        public void UpdateItem(ScreenshotHistoryItem item)
        {
            Item = item;
            _ = LoadThumbnailAsync(item);
        }

        public string Title => Item.CaptureMode;

        public string CapturedAtText => Item.CapturedAt.ToString("yyyy-MM-dd HH:mm:ss");

        // 최신 기록의 썸네일만 적용하여 오래 걸린 이전 로드가 새 결과를 덮지 않게 합니다.
        private async Task LoadThumbnailAsync(ScreenshotHistoryItem item)
        {
            try
            {
                using var stream = new InMemoryRandomAccessStream();
                using var writer = new DataWriter(stream);
                writer.WriteBytes(item.DisplayPngBytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
                stream.Seek(0);

                var thumbnail = new BitmapImage();
                await thumbnail.SetSourceAsync(stream);
                if (!ReferenceEquals(Item, item)) return;
                Thumbnail = thumbnail;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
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
