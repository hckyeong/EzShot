using EzShot.Core.VideoEditing;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace EzShot.App.Views;

internal sealed class VideoCanvasResolutionDialog : ContentDialog
{
    private readonly NumberBox _width;
    private readonly NumberBox _height;
    private readonly CheckBox _lock = new() { Content = "비율 고정", IsChecked = true };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 153, 153)) };
    private double _aspect;
    private bool _updating;
    internal VideoCanvasResolution Resolution { get; private set; }

    // 현재 해상도에서 시작하는 직접 입력·비율 고정·긴 변 프리셋 창을 구성합니다.
    internal VideoCanvasResolutionDialog(VideoCanvasBounds bounds)
    {
        Title = "캔버스 해상도"; RequestedTheme = ElementTheme.Dark;
        PrimaryButtonText = "적용"; CloseButtonText = "취소";
        DefaultButton = ContentDialogButton.Primary;
        _aspect = (double)bounds.Width / bounds.Height;
        _width = CreateInput("너비 (px)", bounds.Width);
        _height = CreateInput("높이 (px)", bounds.Height);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(_width); row.Children.Add(_height);
        var presets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var (name, edge) in new[] { ("2K", 1920), ("3K", 2880), ("4K", 3840) })
        {
            var button = new Button { Content = name, Tag = edge, MinWidth = 86 };
            ToolTipService.SetToolTip(button, $"현재 비율을 유지하며 긴 변을 {edge}px로 설정");
            button.Click += Preset_Click; presets.Children.Add(button);
        }
        var panel = new StackPanel { Spacing = 14, MaxWidth = 380 };
        panel.Children.Add(row); panel.Children.Add(_lock); panel.Children.Add(presets);
        panel.Children.Add(_summary); panel.Children.Add(_error);
        panel.Children.Add(new TextBlock { Text = "영상과 효과 전체를 함께 확대·축소합니다.\n프리셋은 긴 변을 1920 · 2880 · 3840px로 맞춥니다.\n영상 출력에 맞춰 짝수 픽셀로 조정됩니다.",
            FontSize = 12, Opacity = .75, TextWrapping = TextWrapping.Wrap });
        Content = panel;
        _width.ValueChanged += Dimension_ValueChanged; _height.ValueChanged += Dimension_ValueChanged;
        _lock.Checked += Lock_Checked;
        PrimaryButtonClick += Apply_Click;
        Closed += Dialog_Closed;
        ValidateResolution();
    }

    // 기존 수치 입력과 동일하게 드래그를 지원하며 증감 버튼을 숨깁니다.
    private static NumberBox CreateInput(string header, int value)
    {
        var input = new NumberBox { Header = header, Value = value, Width = 160, SmallChange = 2,
            Minimum = 2, Maximum = 8192, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            ValidationMode = NumberBoxValidationMode.Disabled };
        NumberBoxDragBehavior.Attach(input);
        return input;
    }

    // 잠금 시점의 입력 비율을 이후 너비·높이 변경의 기준으로 사용합니다.
    private void Lock_Checked(object sender, RoutedEventArgs args)
    {
        if (double.IsFinite(_width.Value) && double.IsFinite(_height.Value) && _width.Value > 0 && _height.Value > 0)
            _aspect = _width.Value / _height.Value;
    }

    // 비율 잠금 상태에서만 반대 변을 갱신하고 유효하지 않은 입력은 창 안에 표시합니다.
    private void Dimension_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_updating) return;
        try
        {
            if (_lock.IsChecked == true)
            {
                var size = VideoCanvasResolution.FromDimension(sender.Value, sender == _width, _aspect);
                _updating = true;
                if (sender == _width) _height.Value = size.Height; else _width.Value = size.Width;
            }
            ValidateResolution();
        }
        catch (ArgumentException error) { ShowError(error.Message); }
        finally { _updating = false; }
    }

    // 프리셋은 비율 잠금 해제 상태에서도 현재 입력의 종횡비를 유지합니다.
    private void Preset_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            var size = VideoCanvasResolution.FromPreset(_width.Value, _height.Value, (int)((Button)sender).Tag);
            _updating = true;
            _width.Value = size.Width; _height.Value = size.Height;
            _aspect = (double)size.Width / size.Height;
            ValidateResolution();
        }
        catch (ArgumentException error) { ShowError(error.Message); }
        finally { _updating = false; }
    }

    // 실제 출력 제한을 넘는 입력은 적용을 막고 정확한 적용 해상도를 표시합니다.
    private bool ValidateResolution()
    {
        try
        {
            var size = new VideoCanvasResolution(VideoCanvasResolution.EvenPixels(_width.Value), VideoCanvasResolution.EvenPixels(_height.Value));
            VideoTimelineMediaService.ValidateCanvasSize(size.Width, size.Height);
            Resolution = size; _summary.Text = $"적용 크기  {size.Width} × {size.Height} px";
            _error.Visibility = Visibility.Collapsed; IsPrimaryButtonEnabled = true;
            return true;
        }
        catch (ArgumentException error) { ShowError(error.Message); return false; }
    }

    // 잘못된 해상도는 상태를 변경하지 않고 같은 창에서 수정하도록 안내합니다.
    private void ShowError(string message)
    {
        _error.Text = message; _error.Visibility = Visibility.Visible;
        _summary.Text = "입력값을 확인하세요."; IsPrimaryButtonEnabled = false;
    }

    // 키보드로 입력 중인 마지막 값까지 확정한 뒤 적용 여부를 결정합니다.
    private void Apply_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        _width.Focus(FocusState.Programmatic); _height.Focus(FocusState.Programmatic); _lock.Focus(FocusState.Programmatic);
        args.Cancel = !ValidateResolution();
    }

    // 대화상자를 닫으면 수치 드래그와 이벤트 연결을 해제합니다.
    private void Dialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        NumberBoxDragBehavior.Detach(_width); NumberBoxDragBehavior.Detach(_height);
        _width.ValueChanged -= Dimension_ValueChanged; _height.ValueChanged -= Dimension_ValueChanged;
        _lock.Checked -= Lock_Checked; PrimaryButtonClick -= Apply_Click; Closed -= Dialog_Closed;
    }
}
