using EzShot.App.Services;
using EzShot.Core.History;
using Microsoft.UI.Xaml;
using SkiaSharp;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    // 기존 작업을 보존한 뒤 바로 그릴 수 있는 기본 빈 캔버스를 엽니다.
    private async void BlankCanvasButton_Click(object sender, RoutedEventArgs e) => await CreateBlankCanvasAsync();

    // 4:3 비율의 2000×1500 투명 캔버스를 만들고 편집 전 첫 붙여넣기는 자동 맞춤을 허용합니다.
    private async Task<bool> CreateBlankCanvasAsync()
    {
        if (_isClosed || _isSwitchingHistoryItem || _pointerActive || _dropActive || _pixelSelecting ||
            _pixelTransformDragging || _canvasResizeSession is not null || !TryBeginOutputAction()) return false;
        try
        {
            CommitPixelTransform();
            if (!await CommitCurrentHistoryEditAsync() || _isClosed) return false;
            ClearCurrentSourceItem();
            SetHistorySelection(null);
            SelectEditorUiTool("Select");
            if (!await InitializeBlankCanvasAsync(2000, 1500)) return false;
            FocusEditorRootForKeyboardShortcuts();
            EditorStatusText.Text = "빈 캔버스 2000 × 1500 px · 편집 전 첫 붙여넣기는 이미지 크기에 맞추고, 편집 후에는 이미지를 추가합니다.";
            return true;
        }
        catch (Exception ex)
        {
            if (!_isClosed) EditorStatusText.Text = $"빈 캔버스를 만들지 못했습니다. {ex.Message}";
            return false;
        }
        finally { EndOutputAction(); }
    }

    // 투명 원본과 독립 기록을 만들고 첫 이미지 자동 맞춤 여부를 편집 이력과 함께 관리합니다.
    private async Task<bool> InitializeBlankCanvasAsync(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        bitmap.Erase(SKColors.Transparent);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var item = ScreenshotHistoryItem.Create("빈 캔버스", data.ToArray(), false, DateTimeOffset.Now) with
        {
            OriginalIsEmptyCanvas = true
        };
        AppServices.History.Add(item);
        SetSourceItem(item);
        await _sourceImageLoadTask;
        return !_isClosed && _sourceItem?.Id == item.Id && _session is not null;
    }
}
