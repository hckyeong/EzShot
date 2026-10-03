using EzShot.Core.Recording;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private Guid[]? _clipSpeedTarget;
    private bool _updatingClipSpeed;
    private bool _clipSpeedPointerDown;
    private bool _clipSpeedPointerChanged;

    // 기존 숫자 드래그를 연결하고 값 변경과 최종 확정을 분리합니다.
    private void InitializeClipSpeed()
    {
        InitializeClipDuration();
        ClipSpeedInput.Minimum = 0;
        ClipSpeedInput.Maximum = double.MaxValue;
        NumberBoxDragBehavior.Attach(ClipSpeedInput);
        ClipSpeedInput.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(ClipSpeed_PointerPressed), true);
        ClipSpeedInput.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(ClipSpeed_PointerReleased), true);
        ClipSpeedInput.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(ClipSpeed_PointerCanceled), true);
    }

    // 선택한 클립의 확정 배속을 표시하고 배속·원본 크기 입력의 사용 여부를 반영합니다.
    private void RefreshClipSpeed()
    {
        RefreshClipDuration();
        var ids = ClipPropertySelectionIds();
        var clips = _editor.Project.Clips.Where(c => ids.Contains(c.Id)).ToArray();
        var clip = clips.FirstOrDefault();
        var enabled = _ready && clip is not null;
        ClipSpeedInput.IsEnabled = enabled;
        PlacementResetButton.IsEnabled = !HasMultiplePlacementSelection;
        if (_clipSpeedTarget is not null && enabled) return;
        _clipSpeedTarget = null;
        _updatingClipSpeed = true;
        try
        {
            var values = clips.Select(c => c.PlaybackSpeed).Distinct().ToArray();
            ClipSpeedInput.PlaceholderText = values.Length > 1 ? "여러 값" : "";
            ClipSpeedInput.Value = values.Length > 1 ? double.NaN : values.FirstOrDefault();
        }
        finally { _updatingClipSpeed = false; }
        UpdateClipSpeedTooltip(clip, clip?.PlaybackSpeed ?? 1);
    }

    // 입력을 시작한 조각 집합을 고정해 선택 변경 시 다른 조각의 배속이 바뀌지 않게 합니다.
    private void ClipSpeedInput_GotFocus(object sender, RoutedEventArgs args)
    {
        if (_clipSpeedTarget is null && ClipSpeedInput.IsEnabled) _clipSpeedTarget = ClipPropertySelectionIds();
    }

    // 직접 입력의 포커스 이탈은 마지막 값 한 번만 확정합니다.
    private async void ClipSpeedInput_LostFocus(object sender, RoutedEventArgs args) => await ApplyClipSpeedAsync();

    // 숫자 조절 중에는 입력 도움말만 갱신하고 미디어 생성은 하지 않습니다.
    private void ClipSpeedInput_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_updatingClipSpeed || !_ready) return;
        if (_clipSpeedPointerDown) _clipSpeedPointerChanged = true;
        var clip = _editor.Project.Clips.FirstOrDefault(c => c.Id == (_clipSpeedTarget?.FirstOrDefault() ?? _selectedClip));
        UpdateClipSpeedTooltip(clip, args.NewValue);
    }

    // 선택 배속의 예정 길이와 직접 입력·드래그 사용법을 도움말로 안내합니다.
    private void UpdateClipSpeedTooltip(VideoTimelineClip? clip, double speed)
    {
        if (clip is null) { ToolTipService.SetToolTip(ClipSpeedInput, "영상 조각을 선택하세요"); return; }
        if (!double.IsFinite(speed) || speed <= 0) { ToolTipService.SetToolTip(ClipSpeedInput, "0보다 큰 배속을 입력하세요"); return; }
        try
        {
            var duration = VideoTimelineLayout.GetClipDuration(_editor.Project, clip with { PlaybackSpeed = speed });
            ToolTipService.SetToolTip(ClipSpeedInput, $"선택 영상 {ClipPropertySelectionIds().Length}개 · 효과 {(UsesTimelineSelection ? Timeline.Selection.SelectedEffectIds.Count : 0)}개 배속 제외\n원본 대비 {speed * _editor.Project.Settings.PlaybackSpeed:0.###}배 · 길이 {VideoTimelineControl.FormatTime(duration.TotalSeconds)}\n같은 트랙의 뒤쪽 클립 자동 이동\n드래그: 오른쪽·위로 증가, 왼쪽·아래로 감소\n1을 입력하면 기본 배속으로 복원");
        }
        catch (ArgumentException) { ToolTipService.SetToolTip(ClipSpeedInput, "표현 가능한 배속을 입력하세요"); }
    }

    // Enter는 배속을 확정하고 Esc는 입력만 취소해 편집창 닫기로 전파하지 않습니다.
    private async void ClipSpeedInput_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            CancelClipSpeedInput();
        }
        else if (args.Key == VirtualKey.Enter)
        {
            args.Handled = true;
            await ApplyClipSpeedAsync();
        }
    }

    // 포인터 조절이 시작한 클립과 변경 여부를 보관합니다.
    private void ClipSpeed_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!args.GetCurrentPoint(ClipSpeedInput).Properties.IsLeftButtonPressed) return;
        _clipSpeedTarget = ClipPropertySelectionIds();
        _clipSpeedPointerDown = true;
        _clipSpeedPointerChanged = false;
    }

    // 드래그를 놓을 때만 편집 명령 한 건을 확정합니다.
    private async void ClipSpeed_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        var changed = _clipSpeedPointerDown && _clipSpeedPointerChanged;
        _clipSpeedPointerDown = _clipSpeedPointerChanged = false;
        if (changed) await ApplyClipSpeedAsync();
    }

    // 시스템에서 포인터를 취소하면 미확정 숫자를 원래 배속으로 복원합니다.
    private void ClipSpeed_PointerCanceled(object sender, PointerRoutedEventArgs args) => CancelClipSpeedInput();

    // 입력 대상과 드래그 상태를 지운 뒤 현재 프로젝트 값을 복원합니다.
    private void CancelClipSpeedInput()
    {
        _clipSpeedTarget = null;
        _clipSpeedPointerDown = _clipSpeedPointerChanged = false;
        RefreshClipSpeed();
    }

    // 고정한 선택 집합의 배속과 같은 트랙 후속 이동을 한 번 저장하고 미리보기에 반영합니다.
    private async Task ApplyClipSpeedAsync()
    {
        if (_updatingClipSpeed || _clipSpeedTarget is not { } ids) return;
        _clipSpeedTarget = null;
        _clipSpeedPointerDown = _clipSpeedPointerChanged = false;
        if (!_ready || ids.Length == 0 || ids.Any(id => !_editor.Project.Clips.Any(c => c.Id == id))) { RefreshClipSpeed(); return; }
        var focused = FocusManager.GetFocusedElement(EditorRoot.XamlRoot) as DependencyObject;
        var text = focused is TextBox input && IsInside(focused, ClipSpeedInput) ? input.Text : ClipSpeedInput.Text;
        if (string.IsNullOrWhiteSpace(text)) { RefreshClipSpeed(); return; }
        await RunEditAsync(() => _editor.SetClipsPlaybackSpeed(ids, RecordingPlaybackSpeedPolicy.Parse(text)));
        RefreshClipSpeed();
    }

}
