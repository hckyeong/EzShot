using System.Globalization;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private readonly List<NumberBox> _effectPropertyNumbers = new();
    private readonly List<Action<VideoEffectStyle>> _effectPropertyRefreshers = new();
    private readonly List<Flyout> _effectPropertyFlyouts = new();
    private bool _refreshingEffectProperties;
    private bool _effectPropertiesBuilt;
    private bool _effectPropertiesDisposed;
    private Guid? _effectPropertiesSelection;
    private VideoEffectKind? _effectPropertiesKind;

    // 배경색 편집 버튼과 효과 속성 패널의 초기 상태를 구성한다.
    private void InitializeEffectProperties()
    {
        EffectToolbar.Children.Add(CreateEffectColorButton("배경색", "background", false));
        RefreshEffectProperties();
    }

    // 선택한 효과의 이름과 스타일을 캔버스 상단 설정 바에 동기화하고 선택이 없으면 접는다.
    private void RefreshEffectProperties()
    {
        if (_effectPropertiesDisposed) return;
        var selected = SelectedEffect();
        var kind = selected?.Kind ?? _effectTool;
        _refreshingEffectProperties = true;
        try
        {
            if (!_effectPropertiesBuilt || _effectPropertiesSelection != _selectedEffectId || _effectPropertiesKind != kind)
            {
                foreach (var flyout in _effectPropertyFlyouts) flyout.Hide();
                if (_effectPropertyFlyouts.Count > 1) _effectPropertyFlyouts.RemoveRange(1, _effectPropertyFlyouts.Count - 1);
                foreach (var number in _effectPropertyNumbers) NumberBoxDragBehavior.Detach(number);
                _effectPropertyNumbers.Clear();
                _effectPropertyRefreshers.Clear();
                EffectOptions.Children.Clear();
                _effectPropertiesBuilt = true;
                _effectPropertiesSelection = _selectedEffectId;
                _effectPropertiesKind = kind;
                BuildEffectPropertyControls(kind, selected);
            }
            var style = selected?.Style ?? _effectStyle;
            foreach (var refresh in _effectPropertyRefreshers) refresh(style);
            EffectOptions.Visibility = kind.HasValue ? Visibility.Visible : Visibility.Collapsed;
            EffectOptionsHost.Visibility = EffectOptions.Visibility;
            EffectOptionsTitle.Text = kind is { } value ? EffectName(value) : "";
        }
        finally { _refreshingEffectProperties = false; }
    }

    // 도형과 필터의 스타일 옵션을 배치하고 선택한 텍스트의 내용 편집을 제공한다.
    private void BuildEffectPropertyControls(VideoEffectKind? kind, VideoEffect? selected)
    {
        if (kind is null) return;
        if (kind is not (VideoEffectKind.Mosaic or VideoEffectKind.Blur))
        {
            EffectOptions.Children.Add(CreateEffectColorButton("선색", "stroke", true));
            if (kind is VideoEffectKind.Rectangle or VideoEffectKind.Ellipse)
                EffectOptions.Children.Add(CreateEffectColorButton("채움색", "fill", true));
            if (kind != VideoEffectKind.Text)
                AddEffectNumber("선 굵기", 0, 1000, 1, s => s.StrokeWidth, (s, n) => s with { StrokeWidth = n });
        }
        AddEffectNumber("불투명도 %", 0, 100, 1, s => s.Opacity * 100, (s, n) => s with { Opacity = n / 100 });
        if (kind == VideoEffectKind.Text)
        {
            AddEffectNumber("글자 크기", 1, 1000, 1, s => s.FontSize, (s, n) => s with { FontSize = n });
            EffectOptions.Children.Add(new TextBlock { Text = "Noto Sans KR · 일반", VerticalAlignment = VerticalAlignment.Center });
            var alignment = new ComboBox { Width = 110, ItemsSource = new[] { "왼쪽 정렬", "가운데 정렬", "오른쪽 정렬" } };
            alignment.SelectionChanged += async (_, _) =>
            {
                if (_refreshingEffectProperties || alignment.SelectedIndex < 0) return;
                var value = new[] { "Left", "Center", "Right" }[alignment.SelectedIndex];
                await ApplyEffectStyleAsync(_effectPropertiesSelection, _effectPropertiesKind, s => s with { TextAlignment = value });
            };
            _effectPropertyRefreshers.Add(s => alignment.SelectedIndex = s.TextAlignment == "Center" ? 1 : s.TextAlignment == "Right" ? 2 : 0);
            EffectOptions.Children.Add(alignment);
            if (selected is not null)
            {
                var edit = new Button { Content = "내용 편집" };
                edit.Click += (_, _) => { if (SelectedEffect() is { Kind: VideoEffectKind.Text } effect) BeginEffectTextEdit(effect); };
                EffectOptions.Children.Add(edit);
            }
        }
        if (kind is VideoEffectKind.Mosaic or VideoEffectKind.Blur)
        {
            AddEffectNumber("강도", 1, 256, 1, s => s.Strength, (s, n) => s with { Strength = n });
        }
        if (kind == VideoEffectKind.Arrow)
        {
            AddEffectToggle("시작 화살표", s => s.ArrowAtStart, (s, enabled) => s with { ArrowAtStart = enabled });
            AddEffectToggle("끝 화살표", s => s.ArrowAtEnd, (s, enabled) => s with { ArrowAtEnd = enabled });
        }
    }

    // 숫자 입력은 드래그 종료와 입력 확정에만 하나의 편집 이력을 남긴다.
    private void AddEffectNumber(string label, double minimum, double maximum, double step,
        Func<VideoEffectStyle, double> read, Func<VideoEffectStyle, double, VideoEffectStyle> write)
    {
        var input = new NumberBox { Width = 84, Minimum = minimum, Maximum = maximum, SmallChange = step,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
        var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        group.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        group.Children.Add(input);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(input, label);
        NumberBoxDragBehavior.Attach(input);
        _effectPropertyNumbers.Add(input);
        var id = _effectPropertiesSelection;
        var kind = _effectPropertiesKind;
        var pending = false;
        var cancelled = false;
        input.ValueChanged += (_, _) =>
        {
            if (_refreshingEffectProperties || !double.IsFinite(input.Value)) return;
            pending = true;
            if (id != _selectedEffectId || SelectedEffect() is not { } effect || effect.Id != id) return;
            BeginCanvasInteraction();
            var next = effect with { Style = write(effect.Style, input.Value) };
            QueueEffectDraft(CreateEffectPreviewProject(next));
        };
        // 내부 NumberBox가 값을 확정한 다음 현재 선택과 일치하는 변경만 반영한다.
        void CommitNumber()
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                if (!pending || cancelled || _refreshingEffectProperties || !double.IsFinite(input.Value)) return;
                pending = false;
                await ApplyEffectStyleAsync(id, kind, s => write(s, input.Value));
            });
        }
        input.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => cancelled = false), true);
        input.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => CommitNumber()), true);
        input.LostFocus += (_, _) => CommitNumber();
        input.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key == VirtualKey.Escape) { cancelled = true; pending = false; ClearEffectDraft(); RefreshEffectProperties(); e.Handled = true; }
            else if (e.Key == VirtualKey.Enter) { cancelled = false; CommitNumber(); }
            else cancelled = false;
        }), true);
        _effectPropertyRefreshers.Add(s => { if (!pending || cancelled) input.Value = read(s); });
        EffectOptions.Children.Add(group);
    }

    // 참거짓 스타일 옵션을 선택 대상의 단일 편집으로 반영한다.
    private void AddEffectToggle(string label, Func<VideoEffectStyle, bool> read, Func<VideoEffectStyle, bool, VideoEffectStyle> write)
    {
        var input = new ToggleButton { Content = label };
        var id = _effectPropertiesSelection;
        var kind = _effectPropertiesKind;
        input.Click += async (_, _) =>
        {
            if (!_refreshingEffectProperties) await ApplyEffectStyleAsync(id, kind, s => write(s, input.IsChecked == true));
        };
        _effectPropertyRefreshers.Add(s => input.IsChecked = read(s));
        EffectOptions.Children.Add(input);
    }

    // 선택 변경으로 지연된 입력이 다른 효과에 적용되지 않도록 검사한다.
    private async Task ApplyEffectStyleAsync(Guid? id, VideoEffectKind? kind, Func<VideoEffectStyle, VideoEffectStyle> change)
    {
        if (_effectPropertiesDisposed || _refreshingEffectProperties || id != _selectedEffectId || kind != (SelectedEffect()?.Kind ?? _effectTool)) return;
        if (id.HasValue)
        {
            if (SelectedEffect() is not { } effect) return;
            var next = effect with { Style = change(effect.Style) };
            if (effect.Kind == VideoEffectKind.Text && (next.Style.FontSize != effect.Style.FontSize || next.Style.FontFamily != effect.Style.FontFamily))
                next = EzShot.ImageEditing.ShareX.Rendering.ShareXSceneRenderer.FitVideoEffectText(next);
            if (HasActiveCanvasInteraction)
                await CommitCanvasInteractionAsync(() => RunEditAsync(() => _editor.UpdateEffect(next)));
            else await RunEditAsync(() => _editor.UpdateEffect(next));
        }
        else
        {
            _effectStyle = change(_effectStyle);
            var style = _effectStyle with { Text = "" };
            if (_rememberPreferences) EzShot.App.Services.AppServices.ChangePreferences(p => p with { VideoStyle = style });
            RefreshEffectProperties();
        }
    }

    // 색상 팝업은 명시적 확정 때만 색상과 편집 이력을 갱신한다.
    private Button CreateEffectColorButton(string label, string property, bool alpha)
    {
        var button = new Button { Content = label };
        var picker = new ColorPicker { IsAlphaEnabled = alpha, IsAlphaSliderVisible = alpha, IsAlphaTextInputVisible = alpha,
            IsColorChannelTextInputVisible = true, IsHexInputVisible = true, Width = 280 };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(picker);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var confirm = new Button { Content = "확정" };
        var cancel = new Button { Content = "취소" };
        var eyedropper = new Button { Content = "스포이드" };
        actions.Children.Add(eyedropper); actions.Children.Add(confirm); actions.Children.Add(cancel);
        panel.Children.Add(actions);
        var flyout = new Flyout { Content = panel };
        _effectPropertyFlyouts.Add(flyout);
        button.Flyout = flyout;
        Guid? id = null;
        VideoEffectKind? kind = null;
        flyout.Opening += (_, _) =>
        {
            id = _selectedEffectId;
            kind = SelectedEffect()?.Kind ?? _effectTool;
            var style = SelectedEffect()?.Style ?? _effectStyle;
            picker.Color = ParseEffectColor(property == "background" ? _editor.Project.BackgroundColor : property == "stroke" ? style.StrokeColor : style.FillColor);
        };
        confirm.Click += async (_, _) =>
        {
            var color = picker.Color;
            if (!alpha) color.A = 255;
            var value = FormatEffectColor(color);
            flyout.Hide();
            if (property == "background") await RunEditAsync(() => _editor.SetBackgroundColor(value));
            else await ApplyEffectStyleAsync(id, kind, s => property == "stroke" ? s with { StrokeColor = value } : s with { FillColor = value });
        };
        cancel.Click += (_, _) => flyout.Hide();
        panel.KeyDown += (_, e) => { if (e.Key == VirtualKey.Escape) { flyout.Hide(); e.Handled = true; } };
        eyedropper.Click += (_, _) =>
        {
            flyout.Hide();
            BeginEffectEyedropper(color =>
            {
                if (property != "background" && (id != _selectedEffectId || kind != (SelectedEffect()?.Kind ?? _effectTool))) return;
                flyout.ShowAt(button);
                if (!alpha) color.A = 255;
                picker.Color = color;
            });
        };
        return button;
    }

    // 저장된 색상을 알파가 포함된 바이트 값으로 변환한다.
    private static Color ParseEffectColor(string value) => Color.FromArgb(
        byte.Parse(value.AsSpan(1, 2), NumberStyles.HexNumber), byte.Parse(value.AsSpan(3, 2), NumberStyles.HexNumber),
        byte.Parse(value.AsSpan(5, 2), NumberStyles.HexNumber), byte.Parse(value.AsSpan(7, 2), NumberStyles.HexNumber));

    // 선택한 색을 프로젝트의 알파 포함 십육진수 형식으로 변환한다.
    private static string FormatEffectColor(Color color) => $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    // 창 종료 시 숫자 드래그 이벤트와 열린 색상 팝업을 정리한다.
    private void DisposeEffectProperties()
    {
        _effectPropertiesDisposed = true;
        foreach (var flyout in _effectPropertyFlyouts) flyout.Hide();
        foreach (var input in _effectPropertyNumbers) NumberBoxDragBehavior.Detach(input);
        _effectPropertyFlyouts.Clear();
        _effectPropertyNumbers.Clear();
        _effectPropertyRefreshers.Clear();
    }
}


