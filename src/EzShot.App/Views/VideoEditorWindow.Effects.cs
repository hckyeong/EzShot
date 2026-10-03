using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private Guid? _selectedEffectId;
    private VideoEffectKind? _effectTool;
    private VideoEffectStyle _effectStyle = new();
    private readonly Dictionary<VideoEffectKind, Button> _effectToolButtons = [];
    private readonly DropDownButton _drawingToolButton = new() { Content = "그리기" };
    private readonly Flyout _drawingToolFlyout = new();

    // 그리기·영역 효과를 탭 옆에 묶고 선택 효과의 속성 입력을 준비합니다.
    private void InitializeEffects()
    {
        var drawing = new StackPanel { Spacing = 4 };
        _drawingToolFlyout.Content = new ScrollViewer { Content = drawing, MaxHeight = 164,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _drawingToolButton.Flyout = _drawingToolFlyout;
        EffectToolbar.Children.Add(_drawingToolButton);
        foreach (var kind in Enum.GetValues<VideoEffectKind>())
        {
            var button = new Button { Content = EffectName(kind), Tag = kind };
            if (kind is VideoEffectKind.Mosaic or VideoEffectKind.Blur)
            { button.Click += EffectTool_Click; EffectToolbar.Children.Add(button); }
            else
            { button.MinWidth = 132; button.Click += DrawingTool_Click; drawing.Children.Add(button); }
            _effectToolButtons.Add(kind, button);
        }
        InitializeEffectProperties();
    }

    // 스크롤 목록에서 도구를 전환하고 같은 도구를 다시 고르면 선택 모드로 돌아갑니다.
    private void DrawingTool_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: VideoEffectKind kind }) return;
        _drawingToolFlyout.Hide();
        SelectEffectTool(_effectTool == kind ? null : kind);
    }

    // 내부 도구 종류를 짧은 한국어 이름으로 표시합니다.
    private static string EffectName(VideoEffectKind kind) => kind switch
    {
        VideoEffectKind.Rectangle => "사각형", VideoEffectKind.Ellipse => "원",
        VideoEffectKind.Line => "직선", VideoEffectKind.Arrow => "화살표",
        VideoEffectKind.Text => "텍스트", VideoEffectKind.Mosaic => "모자이크", _ => "흐림"
    };

    // 캔버스와 속성 패널이 같은 선택 효과를 참조하도록 조회합니다.
    private VideoEffect? SelectedEffect() => _editor.Project.Effects.FirstOrDefault(e => e.Id == _selectedEffectId);

    // 상단 설정 바가 줄바꿈하거나 접힐 때 캔버스와 타임라인의 최소 영역을 다시 배분합니다.
    private void EffectOptions_SizeChanged(object sender, SizeChangedEventArgs args) => UpdateVideoLayout();

    // 도구 버튼을 다시 누르면 선택 모드로 돌아갑니다.
    private void EffectTool_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: VideoEffectKind kind }) SelectEffectTool(_effectTool == kind ? null : kind);
    }

    // 삽입 도구 진입 시 영상 선택과 자르기를 해제하고 재생을 멈춥니다.
    private void SelectEffectTool(VideoEffectKind? kind)
    {
        if (!_ready || _closed || _workspaceBusy || _dialogOpen) return;
        CancelEffectInteraction();
        CancelPlacementInteraction();
        _effectTool = kind;
        if (kind is not null)
        {
            _player.Pause(); PlayButton.Content = "재생";
            _selectedEffectId = null;
            ClearPlacementSelection();
            if (_cropMode) SetCropMode(false);
            Timeline.RazorMode = false; RazorToolButton.IsChecked = false;
            if (_showingSource) _ = RebuildProgramAsync();
            if (!_editor.Project.HasContent) FitEmptyEffectCanvas();
            StatusText.Text = $"{EffectName(kind.Value)}: 캔버스에 드래그 · Shift: 비율·각도 고정 · Alt: 중심 기준 · Esc: 취소";
        }
        SelectToolButton.IsChecked = kind is null && !Timeline.RazorMode;
        RefreshEditor();
    }

    // 비어 있는 편집본에서도 기본 출력 캔버스를 화면 중앙에 표시합니다.
    private void FitEmptyEffectCanvas()
    {
        var settings = _editor.Project.Settings;
        var width = Math.Max(1, CompositionViewport.ActualWidth - 32);
        var height = Math.Max(1, CompositionViewport.ActualHeight - 32);
        var zoom = Math.Clamp(Math.Min(width / settings.Width, height / settings.Height), 0.01, 16);
        _editor.SetCompositionView(new(zoom, (CompositionViewport.ActualWidth - settings.Width * zoom) / 2,
            (CompositionViewport.ActualHeight - settings.Height * zoom) / 2));
    }

    // 활성 도구를 테마 강조색으로 표시하고 타임라인 선택 및 속성 상태를 동기화합니다.
    private void RefreshEffects()
    {
        if (_selectedEffectId is not null && SelectedEffect() is null) _selectedEffectId = null;
        Timeline.SetSelectedEffectId(_selectedEffectId);
        foreach (var (kind, button) in _effectToolButtons)
        {
            if (_effectTool == kind) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            else button.ClearValue(FrameworkElement.StyleProperty);
            button.IsEnabled = _ready && !_workspaceBusy && !_showingSource;
        }
        _drawingToolButton.IsEnabled = _ready && !_workspaceBusy && !_showingSource;
        if (_effectTool is { } drawing && drawing is not (VideoEffectKind.Mosaic or VideoEffectKind.Blur))
        {
            _drawingToolButton.Content = "그리기 · " + EffectName(drawing);
            _drawingToolButton.Style = ActiveDrawingToolStyle;
        }
        else
        {
            _drawingToolButton.Content = "그리기";
            _drawingToolButton.ClearValue(FrameworkElement.StyleProperty);
        }
        RefreshEffectProperties();
        if (!_editor.Project.HasContent && !_showingSource && !PreviewBusy.IsActive)
            PreviewNoticePanel.Visibility = _effectTool is null ? Visibility.Visible : Visibility.Collapsed;
    }

    // 현재 시각을 유지한 채 효과만 선택하고 원본 보기라면 보존된 편집 시각으로 돌아옵니다.
    private async Task SelectEffectAsync(Guid id)
    {
        if (_editor.Project.Effects.FirstOrDefault(e => e.Id == id) is not { } effect) return;
        CancelEffectInteraction();
        _timelineSelectionFocus = false;
        _effectTool = null; _selectedEffectId = id; _effectStyle = effect.Style;
        ClearPlacementSelection();
        if (_cropMode) SetCropMode(false);
        _player.Pause(); PlayButton.Content = "재생";
        RefreshEditor();
        if (_showingSource) await RebuildProgramAsync();
    }

    // 텍스트 막대의 재편집은 인라인 입력으로 연결하고 나머지 명령은 효과 모델에 전달합니다.
    private async Task HandleEffectTimelineRequestAsync(VideoTimelineRequest request)
    {
        if (request.Action == "effect-edit-text") { await EditTimelineEffectTextAsync(request.Id); return; }
        if (request.Action == "effect-select") { await SelectEffectAsync(request.Id); return; }
        var effect = _editor.Project.Effects.FirstOrDefault(e => e.Id == request.Id);
        var changed = request.Action switch
        {
            "effect-move" when request.LayerIndex is { } layer => _editor.MoveEffectToNewLayer(request.Id, request.Time, layer, request.PreserveTime),
            "effect-move" => _editor.MoveEffect(request.Id, request.Time, request.TargetTrackId, request.TrackIndex, request.PreserveTime),
            "effect-trim-start" when effect is not null => _editor.TrimEffect(effect.Id, request.Time, effect.End, request.PreserveTime),
            "effect-trim-end" when effect is not null => _editor.TrimEffect(effect.Id, effect.Start, request.Time, request.PreserveTime),
            "effect-split" => _editor.SplitEffect(request.Id, request.Time, request.PreserveTime),
            "effect-delete" => _editor.RemoveEffect(request.Id),
            "effect-reorder-track" when request.TrackIndex is { } index => _editor.ReorderEffectTrack(request.Id, index),
            "effect-visible" when request.IsVisible is { } visible => _editor.SetEffectTrackVisible(request.Id, visible),
            _ => false
        };
        await CommitChangeAsync(changed);
    }

    // 고정된 현재 시각의 한 출력 프레임 앞에서 시작하고 기존 기본 끝 시각은 유지합니다.
    private VideoEffect CreateEffect(VideoEffectKind kind, double x, double y)
    {
        var settings = _editor.Project.Settings;
        var frame = TimeSpan.TicksPerSecond * (decimal)settings.FrameRateDenominator / settings.FrameRateNumerator;
        var anchor = VideoEffectTiming.Quantize(_editor.Project.Playhead, settings.FrameRateNumerator, settings.FrameRateDenominator);
        var previousFrame = Math.Max(0, VideoEffectTiming.GetSampleFrame(anchor, settings.FrameRateNumerator, settings.FrameRateDenominator) - 1);
        var start = TimeSpan.FromTicks(checked((long)decimal.Round(previousFrame * frame, 0, MidpointRounding.AwayFromZero)));
        var remaining = _editor.Duration - anchor;
        var duration = remaining > TimeSpan.Zero && remaining < TimeSpan.FromSeconds(3) ? remaining : TimeSpan.FromSeconds(3);
        var count = Math.Max(1, decimal.Floor(duration.Ticks / frame));
        var end = TimeSpan.FromTicks(checked(anchor.Ticks + (long)decimal.Round(count * frame)));
        return new(Guid.NewGuid(), Guid.NewGuid(), kind, start, end, x, y, 1, 1, _effectStyle with { Text = "" });
    }

    // 임시 렌더에 필요한 전체 프로젝트 속성을 빠짐없이 복사합니다.
    private VideoTimelineProject CreateEffectPreviewProject(VideoEffect? effect = null, IReadOnlyList<VideoPlacement>? placements = null)
    {
        var project = _editor.Project;
        var effects = project.Effects.ToArray();
        var tracks = project.EffectTracks.ToArray();
        if (effect is not null)
        {
            effects = effects.Any(e => e.Id == effect.Id) ? effects.Select(e => e.Id == effect.Id ? effect : e).ToArray() : [.. effects, effect];
            if (!tracks.Any(t => t.Id == effect.TrackId)) tracks = [.. tracks, new(effect.TrackId, EffectName(effect.Kind))];
        }
        return new(project.ProjectId, project.SchemaVersion, project.Settings, project.Clips, project.Playhead, project.PixelsPerSecond,
            project.Tracks, placements ?? project.Placements, project.CompositionView, effects, tracks, project.BackgroundColor, project.RetainedCanvasBounds,
            project.LayerOrder.Concat(tracks.Select(t => t.Id).Where(id => !project.LayerOrder.Contains(id))).ToArray());
    }
}
