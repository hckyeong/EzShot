using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private EffectGesture? _effectGesture;
    private TextBox? _effectTextBox;
    private VideoEffect? _textEffect;
    private bool _textEffectIsNew;
    private sealed record EffectGesture(VideoEffect Original, Point Start, int Handle, bool IsNew)
    {
        public VideoEffect Current { get; set; } = Original;
    }

    // 새 효과의 시각을 먼저 고정하며 텍스트 도구에서도 기존 글자는 선택·이동·재편집을 우선합니다.
    private bool BeginEffectGesture(Point point)
    {
        if (_showingSource || _effectTextBox is not null || _effectGesture is not null) return false;
        var world = ScreenToWorld(point);
        var textHit = _effectTool == VideoEffectKind.Text ? HitEffect(world) : null;
        if (textHit is not { Kind: VideoEffectKind.Text } || IsVideoAboveEffectAt(textHit, world)) textHit = null;
        var isNew = _effectTool is not null && textHit is null;
        var handle = textHit is not null && textHit.Id != _selectedEffectId ? -1 : HitEffectHandle(point);
        if (isNew) BeginCanvasInteraction();
        var effect = isNew ? CreateEffect(_effectTool!.Value, world.X, world.Y) : textHit ?? (handle >= 0 ? SelectedEffect() : HitEffect(world));
        if (!isNew && handle < 0 && effect is not null && IsVideoAboveEffectAt(effect, world)) effect = null;
        if (effect is null) { _selectedEffectId = null; RefreshEffects(); RefreshEffectGuides(); return false; }
        if (!isNew) BeginCanvasInteraction();
        ClearPlacementSelection();
        _selectedEffectId = isNew ? null : effect.Id;
        _effectStyle = effect.Style;
        _effectGesture = new(effect, point, handle, isNew);
        QueueEffectDraft(CreateEffectPreviewProject(effect.Kind == VideoEffectKind.Text && isNew ? null : effect));
        RefreshEditor();
        return true;
    }

    // 효과보다 위 영상의 실제 콘텐츠가 덮는 위치만 영상 선택 경로로 넘깁니다.
    private bool IsVideoAboveEffectAt(VideoEffect effect, Point point)
    {
        var project = _editor.Project;
        var above = project.LayerOrder.SkipWhile(id => id != effect.TrackId).Skip(1).ToHashSet();
        return VideoTimelineLayout.GetActiveClips(project, project.Playhead).Any(clip =>
        {
            if (!above.Contains(clip.TrackId)) return false;
            var bounds = CropContentBounds(project.Placements.First(p => p.Id == clip.PlacementId));
            return point.X >= bounds.X && point.Y >= bounds.Y && point.X <= bounds.X + bounds.Width && point.Y <= bounds.Y + bounds.Height;
        });
    }

    // 상단에 합성되는 효과부터 역순으로 몸통을 판정합니다.
    private VideoEffect? HitEffect(Point world)
    {
        var tolerance = 7 / _editor.Project.CompositionView.Zoom;
        return VideoTimelineLayout.GetActiveEffects(_editor.Project, _editor.Project.Playhead).Reverse().FirstOrDefault(e =>
        {
            if (e.Kind is VideoEffectKind.Line or VideoEffectKind.Arrow)
            {
                var x1 = e.X + (e.FlipX ? e.Width : 0); var y1 = e.Y + (e.FlipY ? e.Height : 0);
                var dx = (e.FlipX ? -1 : 1) * e.Width; var dy = (e.FlipY ? -1 : 1) * e.Height;
                var t = Math.Clamp(((world.X - x1) * dx + (world.Y - y1) * dy) / (dx * dx + dy * dy), 0, 1);
                return Math.Pow(world.X - x1 - t * dx, 2) + Math.Pow(world.Y - y1 - t * dy, 2) <= Math.Pow(tolerance + e.Style.StrokeWidth / 2, 2);
            }
            return world.X >= e.X - tolerance && world.X <= e.X + e.Width + tolerance &&
                world.Y >= e.Y - tolerance && world.Y <= e.Y + e.Height + tolerance;
        });
    }

    // 가까운 손잡이를 우선하여 작은 효과도 안정적으로 크기를 조절합니다.
    private int HitEffectHandle(Point point)
    {
        if (SelectedEffect() is not { } effect || !VideoTimelineLayout.GetActiveEffects(_editor.Project, _editor.Project.Playhead).Any(e => e.Id == effect.Id)) return -1;
        if (effect.Kind is VideoEffectKind.Line or VideoEffectKind.Arrow)
        {
            for (var end = 0; end < 2; end++)
            {
                var endpoint = EffectEndpoint(effect, end == 1);
                var screen = WorldToScreen(endpoint.X, endpoint.Y);
                if (Math.Abs(screen.X - point.X) <= 9 && Math.Abs(screen.Y - point.Y) <= 9) return 100 + end;
            }
            return -1;
        }
        var placement = EffectPlacement(effect);
        var nearest = double.MaxValue; var hit = -1;
        for (var index = 0; index < VideoPlacementResize.HandleCount; index++)
        {
            var (x, y) = VideoPlacementResize.GetHandlePosition(placement, index);
            var screen = WorldToScreen(x, y);
            var dx = Math.Abs(screen.X - point.X); var dy = Math.Abs(screen.Y - point.Y);
            var distance = dx * dx + dy * dy;
            if (dx <= 9 && dy <= 9 && distance < nearest) { nearest = distance; hit = index; }
        }
        return hit;
    }

    // 효과 영역을 공용 여덟 손잡이 계산에서 사용하는 배치로 변환합니다.
    private static VideoPlacement EffectPlacement(VideoEffect effect) => new(effect.Id, effect.X, effect.Y, effect.Width, effect.Height, false);

    // 저장된 방향을 반영해 직선과 화살표의 실제 시작점 또는 끝점을 구합니다.
    private static Point EffectEndpoint(VideoEffect effect, bool end) => new(
        effect.X + (end != effect.FlipX ? effect.Width : 0),
        effect.Y + (end != effect.FlipY ? effect.Height : 0));

    // 선택한 끝점으로 방향과 길이를 바꾸며 Shift 각도 고정과 Alt 중심 조절을 적용합니다.
    private static VideoEffect MoveEffectEndpoint(VideoEffect original, int handle, double dx, double dy, bool shift, bool centered)
    {
        var start = EffectEndpoint(original, false);
        var end = EffectEndpoint(original, true);
        var movingStart = handle == 100;
        var moving = movingStart ? start : end;
        var anchor = centered ? new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2) : movingStart ? end : start;
        var vx = moving.X + dx - anchor.X;
        var vy = moving.Y + dy - anchor.Y;
        if (shift)
        {
            var angle = Math.Round(Math.Atan2(vy, vx) / (Math.PI / 4)) * Math.PI / 4;
            var length = Math.Sqrt(vx * vx + vy * vy);
            vx = Math.Cos(angle) * length; vy = Math.Sin(angle) * length;
        }
        moving = new(anchor.X + vx, anchor.Y + vy);
        var other = centered ? new Point(anchor.X - vx, anchor.Y - vy) : anchor;
        start = movingStart ? moving : other; end = movingStart ? other : moving;
        return original with { X = Math.Min(start.X, end.X), Y = Math.Min(start.Y, end.Y),
            Width = Math.Max(1, Math.Abs(end.X - start.X)), Height = Math.Max(1, Math.Abs(end.Y - start.Y)),
            FlipX = end.X < start.X, FlipY = end.Y < start.Y };
    }

    // 원래 좌표에서 새 영역을 계산하고 한 번에 하나의 최신 합성만 요청합니다.
    private void UpdateEffectGesture(Point point, bool shift, bool centered)
    {
        if (_effectGesture is not { } gesture) return;
        var zoom = _editor.Project.CompositionView.Zoom;
        var dx = (point.X - gesture.Start.X) / zoom; var dy = (point.Y - gesture.Start.Y) / zoom;
        var original = gesture.Original;
        if (gesture.IsNew)
        {
            if (shift)
            {
                if (original.Kind is VideoEffectKind.Line or VideoEffectKind.Arrow)
                {
                    var angle = Math.Round(Math.Atan2(dy, dx) / (Math.PI / 4)) * (Math.PI / 4);
                    var length = Math.Sqrt(dx * dx + dy * dy); dx = Math.Cos(angle) * length; dy = Math.Sin(angle) * length;
                }
                else { var size = Math.Max(Math.Abs(dx), Math.Abs(dy)); dx = Math.CopySign(size, dx); dy = Math.CopySign(size, dy); }
            }
            var x = original.X + Math.Min(0, dx); var y = original.Y + Math.Min(0, dy);
            var width = Math.Max(1, Math.Abs(dx)); var height = Math.Max(1, Math.Abs(dy));
            if (centered) { x = original.X - width; y = original.Y - height; width *= 2; height *= 2; }
            gesture.Current = original with { X = x, Y = y, Width = width, Height = height, FlipX = dx < 0, FlipY = dy < 0 };
        }
        else if (gesture.Handle >= 100)
            gesture.Current = MoveEffectEndpoint(original, gesture.Handle, dx, dy, shift, centered);
        else
        {
            var next = TransformPlacement(EffectPlacement(original), gesture.Handle, dx, dy, shift, centered);
            gesture.Current = original with { X = next.X, Y = next.Y, Width = next.Width, Height = next.Height };
        }
        RefreshEffectGuides();
        if (gesture.Current.Kind != VideoEffectKind.Text || !gesture.IsNew)
            QueueEffectDraft(CreateEffectPreviewProject(gesture.Current));
    }

    // 도구와 마지막 조작 프레임을 유지한 채 확정하고 새 재생본이 준비된 뒤 공급을 재개합니다.
    private async Task CompleteEffectGestureAsync()
    {
        if (_effectGesture is not { } gesture) return;
        if (_canvasInteraction is { } finishing) finishing.Committing = true;
        _effectGesture = null;
        CompositionViewport.ReleasePointerCaptures();
        var effect = gesture.Current;
        if (gesture.IsNew && effect.Kind == VideoEffectKind.Text)
        {
            if (effect.Width < 10 && effect.Height < 10) effect = effect with { Width = 320, Height = effect.Style.FontSize * 1.5 };
            BeginEffectTextEdit(effect, true); return;
        }
        if (gesture.IsNew && effect.Width <= 1 && effect.Height <= 1) { CancelEffectInteraction(); return; }
        try
        {
            _selectedEffectId = effect.Id;
            await CommitCanvasInteractionAsync(() => CommitChangeAsync(gesture.IsNew ? _editor.AddEffect(effect, EffectName(effect.Kind)) : _editor.UpdateEffect(effect)));
        }
        catch (Exception error) { ShowOperationError(error); }
        finally { RefreshEditor(); }
    }

    // 임시 효과와 텍스트 입력을 버리고 확정된 프로젝트 화면으로 복귀합니다.
    private void CancelEffectInteraction()
    {
        _effectGesture = null;
        if (_effectTextBox is { } text) { text.PreviewKeyDown -= EffectText_PreviewKeyDown; text.TextChanged -= EffectText_TextChanged; }
        _effectTextBox = null; _textEffect = null; EffectTextLayer.Children.Clear();
        ClearEffectDraft();
        CompositionViewport.ReleasePointerCaptures();
        RefreshEffectGuides();
    }

    // 새 도형은 자체 모습만 보여주고 확정한 객체에는 다시 수정할 수 있는 선택 손잡이를 표시합니다.
    private void RefreshEffectGuides()
    {
        BeginGuideUpdate(EffectGuides); _effectHandleIndex = 0;
        try
        {
        if (_closed || _showingSource || (!HasActiveCanvasInteraction && _stillTargetFrame >= 0 && _stoppedPlaybackPause is not null &&
            _frameCoordinator is { } coordinator && !IsLatestStillPresented(coordinator))) return;
        var effect = _effectGesture?.Current ?? _textEffect ?? SelectedEffect();
        if (effect is not null && HasActiveCanvasInteraction)
            effect = (_interactionPresentedProject ?? _editor.Project).Effects.FirstOrDefault(item => item.Id == effect.Id);
        if (effect is null || (_effectGesture is null && _textEffect is null && !VideoTimelineLayout.GetActiveEffects(_editor.Project, _editor.Project.Playhead).Any(e => e.Id == effect.Id))) return;
        if (_effectGesture is { IsNew: true } && effect.Kind is VideoEffectKind.Rectangle or VideoEffectKind.Ellipse or VideoEffectKind.Line or VideoEffectKind.Arrow)
        {
            return;
        }
        var outline = GuideShape<Rectangle>(EffectGuides, "outline");
        GuideStroke(outline, Microsoft.UI.Colors.DeepSkyBlue); outline.StrokeThickness = 1.5; outline.Tag = "EffectOutline";
        PositionVisual(outline, effect.X, effect.Y, effect.Width, effect.Height);
        if (_effectTextBox is not null) { PositionEffectTextBox(); return; }
        if (effect.Kind is VideoEffectKind.Line or VideoEffectKind.Arrow)
        {
            for (var end = 0; end < 2; end++)
            {
                var endpoint = EffectEndpoint(effect, end == 1);
                AddEffectHandle(WorldToScreen(endpoint.X, endpoint.Y));
            }
            return;
        }
        var placement = EffectPlacement(effect);
        for (var index = 0; index < VideoPlacementResize.HandleCount; index++)
        {
            var (x, y) = VideoPlacementResize.GetHandlePosition(placement, index);
            var screen = WorldToScreen(x, y);
            AddEffectHandle(screen);
        }
        }
        finally { EndGuideUpdate(EffectGuides); }
    }

    // 재선택한 객체의 손잡이를 같은 화면 크기로 표시합니다.
    private void AddEffectHandle(Point point)
    {
        var handle = GuideShape<Rectangle>(EffectGuides, "handle:" + _effectHandleIndex++);
        handle.Width = 8; handle.Height = 8; handle.Fill ??= new SolidColorBrush(Microsoft.UI.Colors.White);
        GuideStroke(handle, Microsoft.UI.Colors.DeepSkyBlue); handle.StrokeThickness = 1; handle.Tag = "EffectHandle";
        Canvas.SetLeft(handle, point.X - 4); Canvas.SetTop(handle, point.Y - 4);
    }

    // 캔버스의 텍스트를 두 번 누르면 기존 내용을 인라인 입력기로 엽니다.
    private void Composition_DoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (TryBeginEffectTextEditAt(args.GetPosition(CompositionViewport))) args.Handled = true;
    }

    // 현재 화면의 최상위 텍스트만 재편집하고 입력 중인 텍스트의 단어 선택은 가로채지 않습니다.
    private bool TryBeginEffectTextEditAt(Point point)
    {
        if (!_ready || _closed || _closing || _workspaceBusy || _dialogOpen || _showingSource ||
            _effectTextBox is not null || _effectEyedropper is not null ||
            _effectTool is not (null or VideoEffectKind.Text)) return false;
        var world = ScreenToWorld(point);
        if (HitEffect(world) is not { Kind: VideoEffectKind.Text } effect || IsVideoAboveEffectAt(effect, world)) return false;
        CancelPlacementInteraction();
        ClearPlacementSelection();
        if (_cropMode) SetCropMode(false);
        Timeline.RazorMode = false; RazorToolButton.IsChecked = false;
        SelectToolButton.IsChecked = _effectTool is null;
        _canvasSelectionFocus = true;
        _selectedEffectId = effect.Id; _effectStyle = effect.Style;
        RefreshEditor();
        BeginEffectTextEdit(effect);
        return true;
    }

    // 재생 위치를 옮기지 않고 타임라인에서 선택한 텍스트의 기존 내용을 수정합니다.
    private async Task EditTimelineEffectTextAsync(Guid id)
    {
        if (!_ready || _closed || _closing || _workspaceBusy || _dialogOpen ||
            _editor.Project.Effects.FirstOrDefault(effect => effect.Id == id)?.Kind != VideoEffectKind.Text) return;
        CancelPlacementInteraction();
        SetRazor(false);
        await SelectEffectAsync(id);
        if (_closed || _closing || _workspaceBusy || _dialogOpen || _showingSource || _selectedEffectId != id ||
            _effectTool is not null || SelectedEffect() is not { Kind: VideoEffectKind.Text } effect) return;
        _canvasSelectionFocus = true;
        BeginEffectTextEdit(effect);
    }

    // 텍스트는 이미지 위에서 직접 입력하고 확정 전에는 프로젝트를 바꾸지 않습니다.
    private void BeginEffectTextEdit(VideoEffect effect, bool isNew = false)
    {
        CancelEffectInteraction(); BeginCanvasInteraction();
        _textEffect = effect; _textEffectIsNew = isNew;
        _effectTextBox = new TextBox { Text = effect.Style.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Noto Sans KR"), FontWeight = Microsoft.UI.Text.FontWeights.Normal,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(225, 32, 32, 32)),
            Padding = new Thickness(3), MinWidth = 40, MinHeight = 30 };
        _effectTextBox.PreviewKeyDown += EffectText_PreviewKeyDown;
        _effectTextBox.TextChanged += EffectText_TextChanged;
        EffectTextLayer.Children.Add(_effectTextBox);
        PositionEffectTextBox();
        _effectTextBox.Focus(FocusState.Programmatic); _effectTextBox.SelectAll();
        StatusText.Text = "텍스트 입력 · Enter: 확정 · Shift+Enter: 줄바꿈 · Esc: 취소";
    }

    // 확대 배율에 맞춰 인라인 입력 위치와 글자 크기를 갱신합니다.
    private void PositionEffectTextBox()
    {
        if (_effectTextBox is not { } text || _textEffect is not { } effect) return;
        var point = WorldToScreen(effect.X, effect.Y);
        Canvas.SetLeft(text, point.X); Canvas.SetTop(text, point.Y);
        text.Width = Math.Max(80, effect.Width * _editor.Project.CompositionView.Zoom);
        text.FontSize = Math.Clamp(effect.Style.FontSize * _editor.Project.CompositionView.Zoom, 8, 256);
    }

    // 입력 중 줄 수에 맞춰 편집 상자 높이를 자동으로 늘립니다.
    private void EffectText_TextChanged(object sender, TextChangedEventArgs args)
    {
        if (_effectTextBox is { } text) text.Height = double.NaN;
    }

    // Enter 확정과 Shift+Enter 줄바꿈을 일반 편집 단축키보다 먼저 처리합니다.
    private async void EffectText_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape) { args.Handled = true; await CompleteEffectTextAsync(false); }
        else if (args.Key == VirtualKey.Enter && !IsModifierDown(VirtualKey.Shift))
        { args.Handled = true; await CompleteEffectTextAsync(true); }
    }

    // 확정 후 도구를 유지하고 다음 내용을 비우며, 입력 취소 시에는 선택 모드로 돌아갑니다.
    private async Task CompleteEffectTextAsync(bool commit)
    {
        if (_textEffect is not { } effect || _effectTextBox is not { } input) return;
        var isNew = _textEffectIsNew; var content = input.Text;
        CancelEffectInteraction();
        if (!commit) { SelectEffectTool(null); return; }
        if (string.IsNullOrWhiteSpace(content)) { RefreshEditor(); return; }
        effect = EzShot.ImageEditing.ShareX.Rendering.ShareXSceneRenderer.FitVideoEffectText(effect with { Style = effect.Style with { Text = content } });
        _effectStyle = effect.Style with { Text = "" }; _selectedEffectId = effect.Id;
        await RunEditAsync(() => isNew ? _editor.AddEffect(effect, "텍스트") : _editor.UpdateEffect(effect));
        EditorRoot.Focus(FocusState.Programmatic);
    }
}
