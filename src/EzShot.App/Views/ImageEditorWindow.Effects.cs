using EzShot.ImageEditing.ShareX;
using ShareX.ImageEditor.Core.ImageEffects.Parameters;
using SkiaSharp;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    private ShareXEffectDefinition? _selectedEffect;
    private readonly Dictionary<string, object?> _effectValues = new();
    private CancellationTokenSource? _effectCancellation;
    private long _effectPreviewVersion;
    private bool _isEffectApplying;
    private Task<bool> _effectApplyTask = Task.FromResult(true);

    // 이전 미리보기와 적용 계산을 취소하고 결과 버전을 무효화합니다.
    private void CancelEffectPreview()
    {
        _effectPreviewVersion++;
        _effectCancellation?.Cancel();
        _effectCancellation?.Dispose();
        _effectCancellation = null;
    }

    // 효과 설정에 숫자 드래그와 색상 스포이드를 연결하고 이전 색상 입력기를 무효화합니다.
    private void ConfigureEffect(ShareXEffectDefinition effect)
    {
        if (_isEffectApplying) return;
        InvalidateColorEditors();
        CancelEffectPreview();
        _selectedEffect = effect;
        EffectApplyButton.IsEnabled = _session is not null;
        _effectValues.Clear();
        EffectPanelTitle.Text = effect.Name;
        EffectPropertiesPanel.Children.Clear();
        foreach (var parameter in effect.Parameters)
        {
            var label = ShareXEffectCatalog.Localize(parameter.Label);
            EffectPropertiesPanel.Children.Add(new TextBlock { Text = label });
            FrameworkElement control;
            switch (parameter)
            {
                case SliderEffectParameter slider:
                    var sliderInput = new Slider { Minimum = slider.Minimum, Maximum = slider.Maximum, Value = slider.DefaultValue, StepFrequency = Math.Max(0.001, slider.TickFrequency) };
                    sliderInput.ValueChanged += (_, e) => UpdateEffectValue(parameter.Key, e.NewValue);
                    control = sliderInput;
                    break;
                case NumericEffectParameter number:
                    var numberInput = new NumberBox { Minimum = (double)number.Minimum, Maximum = (double)number.Maximum, Value = (double)number.DefaultValue, SmallChange = (double)number.Increment };
                    NumberBoxDragBehavior.Attach(numberInput);
                    numberInput.ValueChanged += (_, e) => { if (double.IsFinite(e.NewValue)) UpdateEffectValue(parameter.Key, e.NewValue); };
                    control = numberInput;
                    break;
                case CheckboxEffectParameter checkbox:
                    var checkInput = new CheckBox { IsChecked = checkbox.DefaultValue, Content = label };
                    checkInput.Checked += (_, _) => UpdateEffectValue(parameter.Key, true);
                    checkInput.Unchecked += (_, _) => UpdateEffectValue(parameter.Key, false);
                    control = checkInput;
                    break;
                case EnumEffectParameter choice:
                    var choiceInput = new ComboBox { ItemsSource = choice.Options.Select(option => ShareXEffectCatalog.Localize(option.Label)).ToArray(), SelectedIndex = choice.DefaultIndex };
                    choiceInput.SelectionChanged += (_, _) => { if (choiceInput.SelectedIndex >= 0) UpdateEffectValue(parameter.Key, choice.Options[choiceInput.SelectedIndex].Value); };
                    RegisterEditorSelectionComboBox(choiceInput);
                    _dynamicUiComboBoxes.Add(choiceInput);
                    control = choiceInput;
                    break;
                case ColorEffectParameter color:
                    var colorInput = new ColorPicker { Color = Windows.UI.Color.FromArgb(color.DefaultValue.Alpha, color.DefaultValue.Red, color.DefaultValue.Green, color.DefaultValue.Blue), IsAlphaEnabled = true, IsColorSpectrumVisible = false, IsColorSliderVisible = true };
                    colorInput.ColorChanged += (_, e) => UpdateEffectValue(parameter.Key, new SKColor(e.NewColor.R, e.NewColor.G, e.NewColor.B, e.NewColor.A));
                    control = CreateEyedropperPickerContent(colorInput, label);
                    break;
                case TextEffectParameter text:
                    var textInput = new TextBox { Text = text.DefaultValue };
                    textInput.TextChanged += (_, _) => UpdateEffectValue(parameter.Key, textInput.Text);
                    control = textInput;
                    break;
                case FilePathEffectParameter file:
                    var fileInput = new TextBox { Text = file.DefaultValue, PlaceholderText = "파일 경로" };
                    fileInput.TextChanged += (_, _) => UpdateEffectValue(parameter.Key, fileInput.Text);
                    var filePanel = new StackPanel { Spacing = 4 };
                    var browse = new Button { Content = parameter.Key == "image_folder" ? "폴더 선택" : "파일 선택" };
                    browse.Click += async (_, _) =>
                    {
                        var session = _session;
                        var version = _imageLoadVersion;
                        try
                        {
                            var path = await PickEffectResourceAsync(parameter.Key == "image_folder");
                            if (path is not null && !_isClosed && ReferenceEquals(session, _session) && version == _imageLoadVersion && ReferenceEquals(effect, _selectedEffect) && !_isEffectApplying) fileInput.Text = path;
                        }
                        catch (Exception ex)
                        {
                            if (!_isClosed && ReferenceEquals(session, _session) && version == _imageLoadVersion) EditorStatusText.Text = $"효과 파일을 선택할 수 없습니다. {ex.Message}";
                        }
                    };
                    filePanel.Children.Add(fileInput);
                    filePanel.Children.Add(browse);
                    control = filePanel;
                    break;
                default: throw new NotSupportedException($"지원하지 않는 효과 설정: {label}");
            }
            AutomationProperties.SetName(control, label);
            EffectPropertiesPanel.Children.Add(control);
        }
        _ = UpdateEffectPreviewAsync();
    }

    // 개별 매개변수 변경 후 최신 효과 미리보기만 계산합니다.
    private void UpdateEffectValue(string key, object value)
    {
        if (_isEffectApplying) return;
        _effectValues[key] = value;
        _ = UpdateEffectPreviewAsync();
    }

    // 기록·효과·편집 버전이 같은 결과만 화면에 표시합니다.
    private async Task UpdateEffectPreviewAsync()
    {
        if (_isEffectApplying) return;
        CancelEffectPreview();
        if (_session is not { } session || EditorEffectPanel.Visibility != Visibility.Visible) return;
        var effect = _selectedEffect;
        if (effect is null && _selectedUiToolId == "Effects") return;
        var cancellation = _effectCancellation = new CancellationTokenSource();
        var version = _effectPreviewVersion;
        var revision = session.Revision;
        try
        {
            using var result = effect is null
                ? await session.PreviewCommandAsync(_selectedUiToolId, cancellation.Token)
                : await session.PreviewEffectAsync(effect.Create(_effectValues), cancellation.Token);
            if (result is null || cancellation.IsCancellationRequested || version != _effectPreviewVersion || !ReferenceEquals(session, _session) || revision != session.Revision || EditorEffectPanel.Visibility != Visibility.Visible) return;
            PresentBitmap(result);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (version == _effectPreviewVersion) EditorStatusText.Text = $"효과 미리보기를 만들 수 없습니다. {ex.Message}"; }
    }

    // 적용 버튼과 기록 전환이 동일한 효과 확정 경로를 사용합니다.
    private async void EffectApplyButton_Click(object sender, RoutedEventArgs e)
    {
        await ApplySelectedEffectAsync();
    }

    // 진행 중인 적용은 기다리고 새 적용 요청은 한 번만 실행합니다.
    private Task<bool> ApplySelectedEffectAsync() => _isEffectApplying
        ? _effectApplyTask : _effectApplyTask = ApplySelectedEffectCoreAsync();

    // 색상 추출을 종료한 뒤 효과 확정 결과를 반환하여 실패한 편집을 보존합니다.
    private async Task<bool> ApplySelectedEffectCoreAsync()
    {
        if (_session is not { } session) return false;
        InvalidateColorEditors();
        CancelEffectPreview();
        _isEffectApplying = true;
        UpdateEffectInteractionState();
        var cancellation = _effectCancellation = new CancellationTokenSource();
        try
        {
            var applied = _selectedEffect is { } effect
                ? await session.ApplyEffectAsync(effect.Create(_effectValues), cancellation.Token)
                : session.Execute(_selectedUiToolId);
            if (!ReferenceEquals(session, _session) || !applied) return false;
            CloseEditorEffectPanel();
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) { if (!_isClosed && ReferenceEquals(session, _session)) EditorStatusText.Text = $"효과를 적용할 수 없습니다. {ex.Message}"; return false; }
        finally
        {
            _isEffectApplying = false;
            if (!_isClosed) UpdateEffectInteractionState();
        }
    }

    // 효과 적용 동안 중복 명령을 차단하고 취소와 닫기만 허용합니다.
    private void UpdateEffectInteractionState()
    {
        EffectApplyButton.IsEnabled = !_isEffectApplying && _session is not null && (_selectedEffect is not null || _selectedUiToolId != "Effects");
        EffectListView.IsEnabled = EffectSearchBox.IsEnabled = !_isEffectApplying;
        SetEffectParameterInputsEnabled(EffectPropertiesPanel, !_isEffectApplying);
        ToolSelectionPanel.IsEnabled = ToolPropertiesPanel.IsEnabled = !_isEffectApplying && _session is not null && OriginalViewButton.IsChecked != true;
        RecentCaptureListView.IsEnabled = !_isEffectApplying;
        OriginalViewButton.IsEnabled = !_isEffectApplying && _session is not null;
        UpdateOutputActionButtons();
        UpdateEditorUiImageState();
    }

    // 설정 패널 안의 실제 입력 컨트롤을 재귀적으로 활성화하거나 비활성화합니다.
    private static void SetEffectParameterInputsEnabled(StackPanel panel, bool enabled)
    {
        foreach (var child in panel.Children)
        {
            if (child is Control control) control.IsEnabled = enabled;
            else if (child is StackPanel nested) SetEffectParameterInputsEnabled(nested, enabled);
        }
    }

    // 효과 자원 종류에 따라 이미지 파일 또는 폴더 선택기를 표시합니다.
    private async Task<string?> PickEffectResourceAsync(bool folder)
    {
        using var scope = SuspendTopmostForModalDialog();
        if (folder)
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, _hwnd);
            return (await picker.PickSingleFolderAsync())?.Path;
        }
        var filePicker = new FileOpenPicker();
        foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".webp" }) filePicker.FileTypeFilter.Add(extension);
        InitializeWithWindow.Initialize(filePicker, _hwnd);
        return (await filePicker.PickSingleFileAsync())?.Path;
    }

    // 선택 이미지 파일을 현재 기록의 주석으로 삽입합니다.
    private async Task InsertImageFileAsync()
    {
        if (_session is not { } session) return;
        var version = _imageLoadVersion;
        try
        {
            var picker = new FileOpenPicker();
            foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".webp" }) picker.FileTypeFilter.Add(extension);
            InitializeWithWindow.Initialize(picker, _hwnd);
            StorageFile? file;
            using (SuspendTopmostForModalDialog()) file = await picker.PickSingleFileAsync();
            if (file is null) return;
            var bytes = await File.ReadAllBytesAsync(file.Path);
            if (!_isClosed && ReferenceEquals(session, _session) && version == _imageLoadVersion) session.InsertImage(bytes);
        }
        catch (Exception ex)
        {
            if (!_isClosed && ReferenceEquals(session, _session) && version == _imageLoadVersion) EditorStatusText.Text = $"이미지를 삽입할 수 없습니다. {ex.Message}";
        }
    }
}
