using System.Globalization;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private Guid[]? _clipDurationTarget;
    private bool _updatingClipDuration;
    private bool _clipDurationPointerDown;
    private bool _clipDurationPointerChanged;

    // 기존 숫자 드래그를 연결하고 값 변경과 최종 확정을 분리합니다.
    private void InitializeClipDuration()
    {
        ClipDurationInput.Minimum = 0;
        ClipDurationInput.Maximum = double.MaxValue;
        NumberBoxDragBehavior.Attach(ClipDurationInput);
        ClipDurationInput.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(ClipDuration_PointerPressed), true);
        ClipDurationInput.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(ClipDuration_PointerReleased), true);
        ClipDurationInput.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(ClipDuration_PointerCanceled), true);
    }

    // 선택한 클립의 확정 길이를 표시하고 선택된 영상 조각의 입력을 활성화합니다.
    private void RefreshClipDuration()
    {
        var ids = ClipPropertySelectionIds();
        var clips = _editor.Project.Clips.Where(c => ids.Contains(c.Id)).ToArray();
        var clip = clips.FirstOrDefault();
        var enabled = _ready && clip is not null;
        ClipDurationInput.IsEnabled = enabled;
        if (_clipDurationTarget is not null && enabled) return;
        _clipDurationTarget = null;
        _updatingClipDuration = true;
        try
        {
            var values = clips.Select(c => VideoTimelineLayout.GetClipDuration(_editor.Project, c).TotalSeconds).Distinct().ToArray();
            ClipDurationInput.PlaceholderText = values.Length > 1 ? "여러 값" : "";
            ClipDurationInput.Value = values.Length > 1 ? double.NaN : values.FirstOrDefault();
        }
        finally { _updatingClipDuration = false; }
        UpdateClipDurationTooltip(clip, clip is null ? 0 : VideoTimelineLayout.GetClipDuration(_editor.Project, clip).TotalSeconds);
    }

    // 입력을 시작한 조각 집합을 고정해 선택 변경 시 다른 조각의 길이가 바뀌지 않게 합니다.
    private void ClipDurationInput_GotFocus(object sender, RoutedEventArgs args)
    {
        if (_clipDurationTarget is null && ClipDurationInput.IsEnabled) _clipDurationTarget = ClipPropertySelectionIds();
    }

    // 직접 입력의 포커스 이탈은 마지막 값 한 번만 확정합니다.
    private async void ClipDurationInput_LostFocus(object sender, RoutedEventArgs args) => await ApplyClipDurationAsync();

    // 숫자 조절 중에는 입력 도움말만 갱신하고 미디어 생성은 하지 않습니다.
    private void ClipDurationInput_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_updatingClipDuration || !_ready) return;
        _clipDurationTarget ??= ClipPropertySelectionIds();
        if (_clipDurationPointerDown) _clipDurationPointerChanged = true;
        var clip = _editor.Project.Clips.FirstOrDefault(c => c.Id == (_clipDurationTarget?.FirstOrDefault() ?? _selectedClip));
        UpdateClipDurationTooltip(clip, args.NewValue);
    }

    // 목표 길이는 출력 초 단위이며 확정할 때 같은 트랙의 후속 간격을 유지합니다.
    private void UpdateClipDurationTooltip(VideoTimelineClip? clip, double seconds)
    {
        ToolTipService.SetToolTip(ClipDurationInput, clip is null ? "영상 조각을 선택하세요" :
            $"선택 영상 {ClipPropertySelectionIds().Length}개의 길이를 각각 입력한 초로 맞춥니다. 배속을 자동 계산하고 뒤쪽 클립도 이동합니다. 효과 {(UsesTimelineSelection ? Timeline.Selection.SelectedEffectIds.Count : 0)}개는 제외합니다.");
    }

    // Enter는 목표 길이를 확정하고 Esc는 입력만 취소해 편집창 닫기로 전파하지 않습니다.
    private async void ClipDurationInput_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            CancelClipDurationInput();
        }
        else if (args.Key == VirtualKey.Enter)
        {
            args.Handled = true;
            await ApplyClipDurationAsync();
        }
    }

    // 포인터 조절이 시작한 클립과 변경 여부를 보관합니다.
    private void ClipDuration_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!args.GetCurrentPoint(ClipDurationInput).Properties.IsLeftButtonPressed) return;
        _clipDurationTarget = ClipPropertySelectionIds();
        _clipDurationPointerDown = true;
        _clipDurationPointerChanged = false;
    }

    // 드래그를 놓을 때만 편집 명령 한 건을 확정합니다.
    private async void ClipDuration_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        var changed = _clipDurationPointerDown && _clipDurationPointerChanged;
        _clipDurationPointerDown = _clipDurationPointerChanged = false;
        if (changed) await ApplyClipDurationAsync();
    }

    // 시스템에서 포인터를 취소하면 미확정 숫자를 원래 목표 길이으로 복원합니다.
    private void ClipDuration_PointerCanceled(object sender, PointerRoutedEventArgs args) => CancelClipDurationInput();

    // 입력 대상과 드래그 상태를 지운 뒤 현재 프로젝트 값을 복원합니다.
    private void CancelClipDurationInput()
    {
        _clipDurationTarget = null;
        _clipDurationPointerDown = _clipDurationPointerChanged = false;
        RefreshClipDuration();
    }

    // 원본 구간과 시작 시각을 보존하는 목표 길이 명령을 저장·미리보기 경로에 연결합니다.
    private async Task ApplyClipDurationAsync()
    {
        if (_updatingClipDuration || _clipDurationTarget is not { } ids) return;
        _clipDurationTarget = null;
        _clipDurationPointerDown = _clipDurationPointerChanged = false;
        if (!_ready || ids.Length == 0 || ids.Any(id => !_editor.Project.Clips.Any(c => c.Id == id))) { RefreshClipDuration(); return; }
        var focused = FocusManager.GetFocusedElement(EditorRoot.XamlRoot) as DependencyObject;
        var text = focused is TextBox input && IsInside(focused, ClipDurationInput) ? input.Text : ClipDurationInput.Text;
        if (string.IsNullOrWhiteSpace(text)) { RefreshClipDuration(); return; }
        await RunEditAsync(() => _editor.SetClipsDuration(ids, ParseClipDuration(text)));
        RefreshClipDuration();
    }

    // 초 단위 숫자를 읽고 빈 값이나 유효하지 않은 길이를 사용자에게 알립니다.
    private static double ParseClipDuration(string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var seconds) || !double.IsFinite(seconds) || seconds <= 0)
            throw new ArgumentException("목표 길이는 0보다 큰 초 단위 숫자로 입력하세요.");
        return seconds;
    }

}
