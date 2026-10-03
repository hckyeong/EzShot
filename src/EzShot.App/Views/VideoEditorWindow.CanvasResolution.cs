using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    // 캔버스 표시를 눌러 전체 구성의 출력 해상도를 편집하고 적용할 때만 재렌더합니다.
    private async void CanvasResolution_Click(object sender, RoutedEventArgs args)
    {
        if (!_ready || _closed || _closing || _workspaceBusy || _dialogOpen || !_editor.Project.HasContent || _placementReleasePending) return;
        _dialogOpen = true;
        try
        {
            _player.Pause(); PlayButton.Content = "재생";
            if (_effectTextBox is not null) await CompleteEffectTextAsync(true);
            if (_closed || _closing) return;
            var dialog = new VideoCanvasResolutionDialog(_editor.Project.CanvasBounds) { XamlRoot = EditorRoot.XamlRoot };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed || _closing) return;
            await ApplyCanvasResolutionAsync(dialog.Resolution.Width, dialog.Resolution.Height);
        }
        catch (Exception error) { ShowOperationError(error); }
        finally { _dialogOpen = false; }
    }

    // 출력 가능한 해상도로 일괄 변환한 뒤 화면 맞춤·저장·미리보기 갱신을 한 번 수행합니다.
    private async Task ApplyCanvasResolutionAsync(int width, int height)
    {
        VideoTimelineMediaService.ValidateCanvasSize(width, height);
        var changed = _editor.ResizeCanvas(width, height);
        if (!changed) return;
        FitComposition();
        await CommitChangeAsync(true);
    }
}
