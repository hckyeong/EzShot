using Microsoft.UI.Xaml;
using SkiaSharp;
using Windows.Foundation;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    // Alt+클릭은 표시 픽셀의 색만 가져오고 선택·이미지·실행 취소 이력은 유지합니다.
    private bool SampleBucketFillColor(Point point)
    {
        if (_session is null || _isEffectApplying || OriginalViewButton.IsChecked == true) return false;
        RenderSession();
        if (SampleDisplayedColor(point) is not { } color) return false;
        SetEditorOption("BucketFill.color", FormatSampleColor(color));
        UpdateEditorUiProperties(ImageEditorUiCatalog.FindTool("BucketFill")!);
        FocusEditorRootForKeyboardShortcuts();
        EditorStatusText.Text = $"채우기 색 {FormatSampleColor(color)} · Alt를 놓고 클릭하면 채웁니다.";
        return true;
    }

    // 연속 클릭과 기록 전환이 같은 비동기 채우기 작업을 기다리게 합니다.
    private Task<bool> ApplyBucketFillAsync(SKPoint point) => _isEffectApplying
        ? _effectApplyTask : _effectApplyTask = ApplyBucketFillCoreAsync(point);

    // 계산 중 입력만 잠그고 Esc·닫기로 취소할 수 있도록 기존 효과 수명 관리에 연결합니다.
    private async Task<bool> ApplyBucketFillCoreAsync(SKPoint point)
    {
        if (_session is not { } session || _pixelTransform is not null || OriginalViewButton.IsChecked == true) return false;
        InvalidateColorEditors(); CancelEffectPreview(); EndAnnotationOptionDisplay();
        _isEffectApplying = true;
        UpdateEffectInteractionState();
        var cancellation = _effectCancellation = new CancellationTokenSource();
        EditorStatusText.Text = "선택한 색으로 채우는 중입니다. Esc로 취소할 수 있습니다.";
        try
        {
            var color = SKColor.Parse(Convert.ToString(session.GetOption("BucketFill.color")) ?? "#FFFFFFFF");
            int tolerance = Convert.ToInt32(session.GetOption("BucketFill.tolerance") ?? 32d);
            double opacity = Convert.ToDouble(session.GetOption("BucketFill.opacity") ?? 100d);
            bool contiguous = Convert.ToString(session.GetOption("BucketFill.region")) != "같은 색 전체";
            bool applied = await session.FillPixelsAsync(point, color, tolerance, opacity, contiguous, _pixelSelection, cancellation.Token);
            if (_isClosed || !ReferenceEquals(session, _session)) return false;
            RenderSession();
            EditorStatusText.Text = applied ? "채우기를 적용했습니다. Ctrl+Z로 실행 취소 · Alt+클릭으로 색상 추출" : "변경할 픽셀이 없습니다. 선택 영역과 색상을 확인하세요.";
            return applied;
        }
        catch (OperationCanceledException)
        {
            if (!_isClosed && ReferenceEquals(session, _session)) EditorStatusText.Text = "채우기를 취소했습니다.";
            return false;
        }
        catch (Exception ex)
        {
            if (!_isClosed && ReferenceEquals(session, _session)) EditorStatusText.Text = $"채우기를 적용하지 못했습니다. {ex.Message}";
            return false;
        }
        finally
        {
            if (ReferenceEquals(_effectCancellation, cancellation)) { _effectCancellation = null; cancellation.Dispose(); }
            _isEffectApplying = false;
            if (!_isClosed) UpdateEffectInteractionState();
        }
    }
}
