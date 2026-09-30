using System.Globalization;
using EzShot.App.Services;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private int _previewFrameRateLimit;
    private int _qualityOriginalFrameRateLimit;
    private bool _updatingPreviewFrameRate;

    // 상단 FPS 선택지를 구성하고 검사 창에서는 실제 사용자 설정을 읽고 쓰지 않습니다.
    private void InitializePreviewFrameRate(bool persist)
    {
        _previewFrameRateLimit = persist ? VideoPreviewFrameRate.Normalize(AppServices.CurrentSettings.VideoPreviewFrameRateLimit) : 0;
        PreviewFrameRateInput.ItemsSource = new[] { "원본", "60", "30", "24", "15", "10" };
        RefreshPreviewFrameRateInput();
    }

    // 미리보기 전용 복사본으로 디코더와 캐시 및 재생기에 동일 프레임률을 전달합니다.
    private VideoTimelineProject CreateFrameRatePreviewProject(VideoTimelineProject project)
    {
        var preview = VideoPreviewFrameRate.CreateProject(project, _previewFrameRateLimit);
        var settings = preview.Settings;
        ToolTipService.SetToolTip(PreviewFrameRateInput,
            $"실제 미리보기 {(double)settings.FrameRateNumerator / settings.FrameRateDenominator:0.###} FPS · 저장 FPS 유지");
        return preview;
    }

    // 목록에 없는 직접 입력도 이벤트 재진입 없이 현재 설정으로 표시합니다.
    private void RefreshPreviewFrameRateInput()
    {
        _updatingPreviewFrameRate = true;
        try
        {
            var text = _previewFrameRateLimit == 0 ? "원본" : _previewFrameRateLimit.ToString(CultureInfo.InvariantCulture);
            PreviewFrameRateInput.SelectedItem = PreviewFrameRateInput.Items.Contains(text) ? text : null;
            PreviewFrameRateInput.Text = text;
        }
        finally { _updatingPreviewFrameRate = false; }
    }

    // 기본 목록의 선택도 직접 입력과 동일한 미리보기 재구성 경로로 처리합니다.
    private async void PreviewFrameRateInput_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_updatingPreviewFrameRate || PreviewFrameRateInput.SelectedItem is not string text) return;
        await ApplyPreviewFrameRateTextAsync(text);
    }

    // 원본 또는 정수 FPS 입력을 직접 처리하여 잘못된 항목의 자동 추가를 막습니다.
    private async void PreviewFrameRateInput_TextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
    {
        args.Handled = true;
        if (!_updatingPreviewFrameRate) await ApplyPreviewFrameRateTextAsync(args.Text);
    }

    // 입력을 검증하고 준비 실패 시 현재 정상 설정과 상태 안내를 복원합니다.
    private async Task ApplyPreviewFrameRateTextAsync(string text)
    {
        if (!_ready || _closed || _closing || _workspaceBusy || _dialogOpen) { RefreshPreviewFrameRateInput(); return; }
        try
        {
            var trimmed = text.Trim();
            var limit = trimmed == "원본" ? 0 : int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                && parsed is >= 1 and <= VideoPreviewFrameRate.MaximumLimit ? parsed
                : throw new ArgumentException("미리보기 FPS는 원본 또는 1~120 사이의 정수를 입력하세요.");
            await ChangePreviewFrameRateAsync(limit);
        }
        catch (Exception error) { ShowOperationError(error); }
        finally { if (!_closed) RefreshPreviewFrameRateInput(); }
    }

    // 화질과 FPS의 빠른 연속 변경을 하나의 세대와 복원 규칙으로 처리합니다.
    private Task ChangePreviewFrameRateAsync(int limit) => ChangePreviewSettingsAsync(_previewQualityDivisor, limit);
}
