using EzShot.App.Services;
using EzShot.Core.History;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SkiaSharp;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    private const string CaptureDragFormat = "EzShot.CaptureSelection";
    private bool _historyNativeDragActive;
    private bool _isDeletingHistoryItems;
    private string? _historyDragToken;
    private ScreenshotHistoryItem[] _historyDragItems = [];

    // 선택 개수와 전체 삭제 가능 여부를 목록 아래에 즉시 반영합니다.
    private void UpdateHistorySelectionActions()
    {
        if (HistorySelectionText is null) return;
        var count = RecentCaptureListView.SelectedItems.Count;
        HistorySelectionText.Text = $"{count}개 선택 · Ctrl 클릭 / Shift 범위 선택";
        DeleteAllHistoryButton.IsEnabled = _recentCaptures.Count > 0 && !_isOutputActionInProgress && !_historyNativeDragActive && !_isDeletingHistoryItems;
    }

    // 이미 선택한 항목에서 시작한 드래그는 묶음을 유지하고 새 항목에서 시작하면 그것만 선택합니다.
    private void SelectCaptureForDrag(RecentCaptureEntry entry)
    {
        if (!_recentCaptures.Contains(entry) || RecentCaptureListView.SelectedItems.Contains(entry)) return;
        _isHistorySelectionInternal = true;
        try
        {
            RecentCaptureListView.SelectedItems.Clear();
            RecentCaptureListView.SelectedItems.Add(entry);
            _captureSelectionAnchor = _recentCaptures.IndexOf(entry);
        }
        finally { _isHistorySelectionInternal = false; }
        UpdateHistorySelectionActions();
    }

    // 현재 편집을 확정한 뒤 요청 시점에 선택한 기록의 최신 PNG만 반환합니다.
    private async Task<ScreenshotHistoryItem[]> SnapshotHistoryTransferAsync(ScreenshotHistoryItem[] selected)
    {
        if (_isClosed || _isSwitchingHistoryItem || selected.Length == 0) return [];
        if (_pixelTransform is not null) CommitPixelTransform();
        if (!await CommitCurrentHistoryEditAsync() || _isClosed) return [];
        var ids = selected.Select(item => item.Id).ToHashSet();
        var items = AppServices.History.Items.Where(item => ids.Contains(item.Id)).ToArray();
        return items.Length == ids.Count ? items : [];
    }

    // 목록의 사용자 드래그를 운영체제 파일 드래그로 넘겨 앱 밖에서도 놓을 수 있게 합니다.
    private async Task StartCaptureNativeDragAsync(FrameworkElement owner, PointerRoutedEventArgs e, RecentCaptureEntry entry)
    {
        if (_historyNativeDragActive || _isOutputActionInProgress || _isDeletingHistoryItems || _isClosed) return;
        var pointer = e.GetCurrentPoint(owner);
        SelectCaptureForDrag(entry);
        _historyDragItems = GetSelectedHistoryItems();
        _historyDragToken = Guid.NewGuid().ToString("N");
        _historyNativeDragActive = true;
        var hotSpot = _dropHotSpot;
        CancelImageDrop();
        _dropHotSpot = hotSpot;
        UpdateHistorySelectionActions();
        try { await owner.StartDragAsync(pointer); }
        catch (Exception ex)
        {
            if (!_isClosed) EditorStatusText.Text = $"캡처 드래그를 시작하지 못했습니다. {ex.Message}";
        }
        finally
        {
            CancelImageDrop();
            _historyNativeDragActive = false;
            _historyDragItems = [];
            _historyDragToken = null;
            if (!_isClosed) UpdateHistorySelectionActions();
        }
    }

    // 드래그 준비를 비동기로 완료한 뒤 복사 전용 파일과 내부 합성 식별자를 전달합니다.
    private async void CaptureItem_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if (!_historyNativeDragActive || _historyDragToken is null) { args.Cancel = true; return; }
        var deferral = args.GetDeferral();
        try
        {
            _historyDragItems = await SnapshotHistoryTransferAsync(_historyDragItems);
            if (_historyDragItems.Length == 0) { args.Cancel = true; return; }
            await CaptureTransferData.PopulateAsync(args.Data, _historyDragItems, AppServices.CaptureTransfers);
            if (_isClosed) { args.Cancel = true; return; }
            args.Data.Properties[CaptureDragFormat] = _historyDragToken;
            args.AllowedOperations = DataPackageOperation.Copy;
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            if (!_isClosed) EditorStatusText.Text = $"캡처 전달을 준비하지 못했습니다. {ex.Message}";
        }
        finally { deferral.Complete(); }
    }

    // 이 편집창에서 시작한 유효한 캡처 묶음만 내부 합성 대상으로 인정합니다.
    private bool IsOwnCaptureDrag(DataPackageView data) => _historyNativeDragActive && _historyDragItems.Length > 0 &&
        _historyDragToken is not null && data.Properties.TryGetValue(CaptureDragFormat, out var token) &&
        Equals(token, _historyDragToken) && _historyDragItems.All(item => _recentCaptures.Any(entry => entry.Item.Id == item.Id));

    // 기존 이미지 합성 미리보기를 운영체제 드래그 위치에 맞춰 표시합니다.
    private void CaptureCanvas_DragOver(object sender, DragEventArgs e)
    {
        if (!IsOwnCaptureDrag(e.DataView)) return;
        e.Handled = true;
        if (!_dropActive && !BeginImageDrop(_historyDragItems[0], _dropHotSpot)) return;
        UpdateImageDrop(e.GetPosition(EditorScrollViewer));
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = $"{_historyDragItems.Length}개 캡처 배치";
        e.DragUIOverride.IsContentVisible = false;
    }

    // 작업 영역을 벗어나면 합성 미리보기만 지우고 외부 드래그는 계속 유지합니다.
    private void CaptureCanvas_DragLeave(object sender, DragEventArgs e)
    {
        if (!IsOwnCaptureDrag(e.DataView)) return;
        var point = e.GetPosition(EditorScrollViewer);
        if (point.X < 0 || point.Y < 0 || point.X >= EditorScrollViewer.ActualWidth || point.Y >= EditorScrollViewer.ActualHeight)
            CancelImageDrop();
    }

    // 선택한 캡처만 순서대로 놓으며 다음 사진은 화면상 24픽셀씩 어긋나게 배치합니다.
    private async void CaptureCanvas_Drop(object sender, DragEventArgs e)
    {
        if (!IsOwnCaptureDrag(e.DataView)) return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        try
        {
            await PlaceCaptureSelectionAsync(_historyDragItems, e.GetPosition(EditorScrollViewer));
            e.AcceptedOperation = DataPackageOperation.Copy;
        }
        catch (Exception ex)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            if (!_isClosed) EditorStatusText.Text = $"캡처를 배치하지 못했습니다. {ex.Message}";
        }
        finally { CancelImageDrop(); deferral.Complete(); }
    }

    // 내부 드롭에서는 전달용 파일을 다시 읽지 않고 선택한 PNG를 기존 합성 엔진에 전달합니다.
    private async Task PlaceCaptureSelectionAsync(ScreenshotHistoryItem[] items, Point point)
    {
        var hotSpot = _dropHotSpot;
        CancelImageDrop();
        for (var index = 0; index < items.Length && !_isClosed; index++)
        {
            if (!BeginImageDrop(items[index], hotSpot)) break;
            UpdateImageDrop(new Point(Math.Clamp(point.X + index * 24, 0, Math.Max(0, EditorScrollViewer.ActualWidth - 1)),
                Math.Clamp(point.Y + index * 24, 0, Math.Max(0, EditorScrollViewer.ActualHeight - 1))));
            CompleteImageDrop();
            await _sourceImageLoadTask;
        }
    }

    // 목록 복사는 출력 충돌을 막고 준비에 성공한 선택 묶음만 수신자에게 전달합니다.
    private async Task CopySelectedCapturesToAsync(Func<ScreenshotHistoryItem[], Task<bool>> receive)
    {
        var selected = GetSelectedHistoryItems();
        if (selected.Length == 0 || _historyNativeDragActive || !TryBeginOutputAction()) return;
        try
        {
            var items = await SnapshotHistoryTransferAsync(selected);
            if (items.Length == 0) return;
            var copied = await receive(items);
            if (!_isClosed) EditorStatusText.Text = copied
                ? $"{items.Length}개 캡처를 복사했습니다. 바탕화면 또는 파일 첨부를 지원하는 대화창에 붙여넣으세요."
                : "선택 캡처를 복사하지 못했습니다.";
        }
        catch (Exception ex)
        {
            if (!_isClosed) EditorStatusText.Text = $"선택 캡처를 복사하지 못했습니다. {ex.Message}";
        }
        finally { EndOutputAction(); }
    }

}
