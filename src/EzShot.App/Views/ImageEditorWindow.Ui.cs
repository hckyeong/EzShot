using SkiaSharp;
using EzShot.App.Services;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace EzShot.App.Views;

// 편집 도구의 화면 설정과 ShareX 편집 세션을 연결합니다.
public sealed partial class ImageEditorWindow
{
    private const string DefaultUiToolId = "Select";
    private readonly Dictionary<string, object> _uiPropertyValues = new(StringComparer.Ordinal);
    private readonly List<ComboBox> _dynamicUiComboBoxes = [];
    private readonly List<UIElement> _dynamicToolProperties = [];
    private string _selectedUiToolId = DefaultUiToolId;
    private string _propertyToolId = DefaultUiToolId;
    private MenuFlyout? _openUiToolMenu;
    private bool _isEditorUiInitialized;

    // 공통 숫자 입력의 드래그와 실제 효과 목록·기본 선택 도구를 초기화합니다.
    private void InitializeEditorUi()
    {
        RestoreImagePreferences();
        NumberBoxDragBehavior.Attach(ThicknessNumberBox);
        NumberBoxDragBehavior.Attach(TextSizeNumberBox);
        AttachAnnotationOptionInput(ThicknessNumberBox);
        AttachAnnotationOptionInput(TextSizeNumberBox);
        AttachAnnotationOptionInput(ColorSelector);
        EffectListView.Items.Clear();
        EffectListView.ItemsSource = ShareXEffectCatalog.All;
        _isEditorUiInitialized = true;
        SelectEditorUiTool(DefaultUiToolId);
        UpdateEditorUiImageState();
    }

    // 선택 버튼과 분류 메뉴에서 엔진의 활성 도구를 전환합니다.
    private void EditorUiTool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            SelectEditorUiTool(id);
            FocusEditorRootForKeyboardShortcuts();
        }
    }

    // 분류 메뉴를 열 때 현재 도구를 유지하고 기존 Escape 팝업 보호를 사용합니다.
    private void EditorToolMenu_Opening(object sender, object e)
    {
        if (sender is MenuFlyout menu)
        {
            _openUiToolMenu = menu;
            EditorSelectionComboBox_DropDownOpened(sender, e);
            UpdateEditorUiToolStates();
        }
    }

    // 분류 메뉴가 닫힌 Escape 입력이 도구 취소까지 이어지지 않도록 보호합니다.
    private void EditorToolMenu_Closed(object sender, object e)
    {
        if (ReferenceEquals(_openUiToolMenu, sender))
        {
            _openUiToolMenu = null;
        }
        EditorSelectionComboBox_DropDownClosed(sender, e);
    }

    // 열린 분류 목록만 닫고 선택한 도구와 속성은 유지합니다.
    private bool TryCloseOpenEditorToolMenu()
    {
        if (_openUiToolMenu is not { } menu)
        {
            return false;
        }
        menu.Hide();
        return true;
    }

    // 픽셀 변형을 확정하고 선택·영역·채우기 도구 사이에서는 선택 경계를 유지합니다.
    private void SelectEditorUiTool(string id)
    {
        if (_isEffectApplying) return;
        CompleteInlineTextEdit();
        var definition = ImageEditorUiCatalog.FindTool(id);
        if (definition is null)
        {
            return;
        }

        try { CommitPixelTransform(); }
        catch (Exception ex) { EditorStatusText.Text = $"픽셀 변형을 먼저 확정하거나 취소하세요. {ex.Message}"; return; }
        var pixelSelection = id is "Select" or "MarqueeSelection" or "LassoSelection" or "BucketFill" ? _pixelSelection : null;
        CancelPointerInteraction();
        _pixelSelection = pixelSelection;
        UpdatePixelSelectionActions();
        _selectedUiToolId = definition.Id;
        _propertyToolId = definition.Id;
        _session?.SelectTool(id);
        CloseEditorEffectPanel();
        UpdateEditorUiToolStates();
        UpdateEditorUiProperties(definition);
        UpdateCanvasResizeVisibility();
        if (ImageEditorUiCatalog.IsEffectTool(id))
        {
            OpenEditorEffectPanel(definition);
        }
    }

    // 현재 도구가 속한 분류와 해당 메뉴 항목 하나에 선택 상태를 표시합니다.
    private void UpdateEditorUiToolStates()
    {
        if (!_isEditorUiInitialized)
        {
            return;
        }

        SelectToolButton.IsChecked = _selectedUiToolId == DefaultUiToolId;
        var selectedTool = ImageEditorUiCatalog.FindTool(_selectedUiToolId);
        foreach (var button in new[] { PixelSelectionGroupButton, DrawGroupButton, AnnotationGroupButton, EmphasisGroupButton, TransformGroupButton, EffectsGroupButton })
        {
            var isSelected = selectedTool is { IsPinned: false } && Equals(button.Tag, selectedTool.GroupId);
            button.Background = CreateBrush(isSelected ? "#075985" : "#303030");
            button.BorderBrush = CreateBrush(isSelected ? "#38BDF8" : "#484848");
        }

        foreach (var menu in GetEditorToolMenus())
        {
            foreach (var item in menu.Items.OfType<ToggleMenuFlyoutItem>())
            {
                item.IsChecked = item.Tag is string id && id == _selectedUiToolId;
                if (item.Tag is string toolId && ImageEditorUiCatalog.FindTool(toolId) is { } tool)
                {
                    ToolTipService.SetToolTip(item, tool.Description);
                }
            }
        }
    }

    // 시각 트리 밖에 있는 영역 선택과 기존 도구 분류 메뉴를 반환합니다.
    private IReadOnlyList<MenuFlyout> GetEditorToolMenus() =>
        [PixelSelectionToolMenu, DrawingToolMenu, AnnotationToolMenu, EmphasisToolMenu, TransformToolMenu, EffectsToolMenu];

    // 이전 색상 추출을 취소하고 일반 도구는 상단, 배경·효과는 오른쪽에 입력을 구성합니다.
    private void UpdateEditorUiProperties(ImageEditorUiToolDefinition definition)
    {
        InvalidateColorEditors();
        _propertyToolId = definition.Id;
        CurrentToolText.Text = definition.Title;
        ToolDescriptionText.Text = definition.Description + (definition.Id switch
        {
            "Rectangle" or "Ellipse" => " · Shift 정비율 · Alt 중심 · Shift+Alt 중심 정비율",
            "Line" or "Arrow" => " · Shift 45° 제한 · Alt 중심 기준",
            "Select" => " · Shift 비율/방향 제한 · Alt 중심 크기 · 방향키 1px · Shift+방향키 10px",
            _ => ""
        });
        ColorPropertyPanel.Visibility = ToUiVisibility(definition.ShowColor);
        ThicknessPropertyPanel.Visibility = ToUiVisibility(definition.ShowThickness);
        TextSizePropertyPanel.Visibility = ToUiVisibility(definition.ShowFontSize);
        CropActionPanel.Visibility = ToUiVisibility(definition.Id == "Crop");
        foreach (var property in _dynamicToolProperties) ToolPropertiesRow.Children.Remove(property);
        _dynamicToolProperties.Clear();
        _dynamicUiComboBoxes.Clear();
        EffectPropertiesPanel.Children.Clear();
        ToolPropertiesPanel.Visibility = ToUiVisibility(!ImageEditorUiCatalog.IsEffectTool(definition.Id));

        switch (definition.Id)
        {
            case "Select":
                break;
            case "Rectangle":
            case "Ellipse":
                AddUiChoice("fill", "채우기", ["없음", "단색"]);
                break;
            case "Arrow":
                AddUiChoice("arrowhead", "화살촉", ["끝에 표시", "양쪽에 표시"]);
                break;
            case "Text":
            case "SpeechBalloon":
                AddUiChoice("alignment", "정렬", ["왼쪽", "가운데", "오른쪽"]);
                AddUiText("fontFamily", "글꼴", "Noto Sans KR");
                break;
            case "Step":
                AddUiNumber("number", "시작 번호", 1, 1, 999);
                break;
            case "Image":
                AddEditorUiAction("이미지 파일 선택");
                break;
            case "Emoji":
                AddUiChoice("emoji", "이모지", ["미소", "확인", "주의", "별"]);
                AddUiNumber("size", "크기", 48, 8, 256);
                break;
            case "Cursor":
                AddUiChoice("cursor", "모양", ["화살표", "손 모양", "텍스트 커서"]);
                AddUiNumber("size", "크기", 48, 8, 256);
                break;
            case "Highlight":
                AddUiNumber("opacity", "불투명도 (%)", 35, 1, 100);
                break;
            case "SmartEraser":
                ToolDescriptionText.Text = "지울 사각 영역을 드래그하면 주변 픽셀로 채웁니다.";
                break;
            case "Blur":
                AddUiNumber("strength", "흐림 강도", 10, 1, 100);
                break;
            case "Pixelate":
                AddUiNumber("blockSize", "모자이크 크기 (px)", 12, 2, 100);
                break;
            case "Magnify":
                AddUiNumber("scale", "확대 배율", 2, 1, 10);
                break;
            case "Spotlight":
                AddUiNumber("darkness", "주변 어둡기 (%)", 60, 0, 100);
                break;
            case "Crop":
                AddUiChoice("ratio", "비율", ["자유", "원본", "1:1", "16:9", "4:3"]);
                break;
            case "CutOut":
                AddUiChoice("direction", "제거 방향", ["가로 구간", "세로 구간"]);
                AddEditorUiAction("구간 제거");
                break;
            case "Rotate":
                AddUiChoice("angle", "각도", ["오른쪽 90°", "왼쪽 90°", "180°"]);
                AddEditorUiAction("회전 적용");
                break;
            case "Flip":
                AddUiChoice("direction", "방향", ["좌우", "상하"]);
                AddEditorUiAction("뒤집기 적용");
                break;
            case "Resize":
            case "CanvasSize":
                AddUiNumber("width", "너비 (px)", Math.Max(1, _session?.Width ?? 0), 1, 32768);
                AddUiNumber("height", "높이 (px)", Math.Max(1, _session?.Height ?? 0), 1, 32768);
                if (definition.Id == "Resize") AddUiChoice("ratio", "비율", ["원본 비율 유지", "자유"]);
                else ToolDescriptionText.Text = "픽셀값 입력 후 적용하거나, 네 변·모서리 손잡이를 바깥으로 드래그하여 확장하세요.";
                AddEditorUiAction("크기 적용");
                break;
            case "AutoCrop":
                AddUiNumber("tolerance", "색상 허용 범위", 10, 0, 100);
                AddEditorUiAction("자동 자르기 적용");
                break;
            case "Background":
                AddUiChoice("background", "배경", ["단색", "그라데이션", "투명"]);
                AddUiColor("color", "배경색", "#FFFFFFFF");
                AddUiColor("color2", "보조 색상", "#FFFFFFFF");
                break;
            case "BucketFill":
                AddUiColor("color", "채우기 색", "#FFFFFFFF");
                AddUiNumber("tolerance", "색상 허용 범위", 32, 0, 255);
                AddUiNumber("opacity", "불투명도 (%)", 100, 0, 100);
                AddUiChoice("region", "범위", ["인접 영역", "같은 색 전체"]);
                break;
            case "Padding":
                AddUiNumber("padding", "여백 (px)", 24, 0, 512);
                break;
            case "RoundedCorners":
                AddUiNumber("radius", "반경 (px)", 16, 0, 256);
                break;
            case "Shadow":
                AddUiNumber("blur", "그림자 흐림", 24, 0, 100);
                AddUiNumber("opacity", "불투명도 (%)", 40, 0, 100);
                break;
            case "Effects":
                break;
        }
        if (_session?.ToolId == "Select") AddSelectionActions();
    }

    // 텍스트 선택에는 복제·삭제만 표시하고 다른 주석에는 겹침 순서 명령도 제공합니다.
    private void AddSelectionActions()
    {
        var actions = new (string Label, Action Run)[]
        {
            ("복제", () => { CancelPointerInteraction(); _session?.DuplicateSelected(); }),
            ("삭제", () => { CancelPointerInteraction(); _session?.DeleteSelected(); }),
            ("앞으로", () => _session?.MoveSelectedForward()),
            ("뒤로", () => _session?.MoveSelectedBackward()),
            ("맨 앞으로", () => _session?.MoveSelectedToFront()),
            ("맨 뒤로", () => _session?.MoveSelectedToBack())
        };
        if (_propertyToolId is "Text" or "SpeechBalloon") actions = actions[..2];
        foreach (var action in actions)
        {
            var button = new Button { Content = action.Label, IsEnabled = _session?.Core.SelectedAnnotation is not null };
            button.Click += (_, _) =>
            {
                if (_isEffectApplying) return;
                CompleteInlineTextEdit();
                action.Run();
                FocusEditorRootForKeyboardShortcuts();
            };
            AutomationProperties.SetName(button, action.Label);
            AddToolPropertyElement(button);
        }
    }

    // 직접 입력과 드래그로 조절한 숫자를 도구별로 보관하고 현재 주석과 새 주석에 반영합니다.
    private void AddUiNumber(string id, string label, double initialValue, double minimum, double maximum)
    {
        var key = _propertyToolId + "." + id;
        if (_synchronizingSelection && _session?.GetOption(key) is { } selectedValue) _uiPropertyValues[key] = selectedValue;
        var input = new NumberBox
        {
            Width = 112,
            Minimum = minimum,
            Maximum = maximum,
            SmallChange = 1,
            Value = _uiPropertyValues.TryGetValue(key, out var saved) && saved is double number ? number : initialValue,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden
        };
        NumberBoxDragBehavior.Attach(input);
        AutomationProperties.SetName(input, label);
        input.ValueChanged += (_, args) =>
        {
            if (double.IsFinite(args.NewValue))
            {
                BeginAnnotationOptionInput(input);
                SetUserEditorOption(key, args.NewValue);
            }
        };
        SetEditorOption(key, input.Value);
        AddUiPropertyControl(label, input);
    }

    // 텍스트 입력기가 한글을 조합하며 내용 변경을 엔진 설정에 반영합니다.
    private void AddUiText(string id, string label, string initialValue)
    {
        var key = _propertyToolId + "." + id;
        if (_synchronizingSelection && _session?.GetOption(key) is { } selectedValue) _uiPropertyValues[key] = selectedValue;
        var input = new TextBox
        {
            Width = 220,
            PlaceholderText = "텍스트 입력",
            Text = _uiPropertyValues.TryGetValue(key, out var saved) && saved is string text ? text : initialValue
        };
        AutomationProperties.SetName(input, label);
        input.TextChanged += (_, _) => SetUserEditorOption(key, input.Text);
        SetEditorOption(key, input.Text);
        AddUiPropertyControl(label, input);
    }

    // 선택형 속성은 도구 전환 후에도 값을 유지하며 Escape 팝업 처리에 등록합니다.
    private void AddUiChoice(string id, string label, IReadOnlyList<string> options)
    {
        var key = _propertyToolId + "." + id;
        if (_synchronizingSelection && _session?.GetOption(key) is { } selectedValue) _uiPropertyValues[key] = selectedValue;
        var input = new ComboBox { MinWidth = 120, ItemsSource = options };
        var saved = _uiPropertyValues.TryGetValue(key, out var value) ? value as string : null;
        input.SelectedItem = options.Contains(saved ?? string.Empty) ? saved : options[0];
        AutomationProperties.SetName(input, label);
        input.SelectionChanged += (_, _) =>
        {
            if (input.SelectedItem is string selected)
            {
                BeginAnnotationOptionInput(input);
                SetUserEditorOption(key, selected);
            }
        };
        RegisterEditorSelectionComboBox(input);
        _dynamicUiComboBoxes.Add(input);
        SetEditorOption(key, input.SelectedItem!);
        AddUiPropertyControl(label, input);
    }

    // 배경과 그라데이션 색상 선택창에 이미지 스포이드를 함께 제공합니다.
    private void AddUiColor(string id, string label, string defaultColor)
    {
        var key = _propertyToolId + "." + id;
        var value = _uiPropertyValues.TryGetValue(key, out var saved) ? Convert.ToString(saved) ?? defaultColor : defaultColor;
        var color = SkiaSharp.SKColor.Parse(value);
        var picker = new ColorPicker { Color = Windows.UI.Color.FromArgb(color.Alpha, color.Red, color.Green, color.Blue), IsAlphaEnabled = true };
        var button = new Button { Content = "색상 선택", Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(picker.Color), MinWidth = 76 };
        AutomationProperties.SetName(button, label);
        var flyout = new Flyout();
        flyout.Content = CreateEyedropperPickerContent(picker, label, flyout);
        button.Flyout = flyout;
        flyout.Closed += (_, _) => EndAnnotationOptionInput(button);
        picker.ColorChanged += (_, args) =>
        {
            BeginAnnotationOptionInput(button);
            var changed = args.NewColor;
            var html = $"#{changed.A:X2}{changed.R:X2}{changed.G:X2}{changed.B:X2}";
            SetUserEditorOption(key, html);
            button.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(changed);
        };
        SetEditorOption(key, value);
        AddUiPropertyControl(label, button);
    }

    // 효과 옵션은 이름 아래 입력칸을 배치하고 일반 옵션은 기존 가로 묶음을 유지합니다.
    private void AddUiPropertyControl(string label, Control input)
    {
        var isEffect = ImageEditorUiCatalog.IsEffectTool(_propertyToolId);
        if (!isEffect && input is not TextBox) AttachAnnotationOptionInput(input);
        var panel = new StackPanel { Orientation = isEffect ? Orientation.Vertical : Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            TextWrapping = isEffect ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = CreateBrush("#C8C8C8")
        });
        panel.Children.Add(input);
        if (isEffect)
        {
            input.Width = double.NaN;
            input.HorizontalAlignment = HorizontalAlignment.Stretch;
            EffectPropertiesPanel.Children.Add(panel);
            return;
        }
        AddToolPropertyElement(panel);
    }

    // 동적 옵션을 설명 앞에 직접 추가하여 추가 옵션도 개별 묶음마다 줄바꿈할 수 있게 합니다.
    private void AddToolPropertyElement(UIElement element)
    {
        ToolPropertiesRow.Children.Insert(ToolPropertiesRow.Children.IndexOf(ToolDescriptionText), element);
        _dynamicToolProperties.Add(element);
    }

    // 이미지 명령 버튼을 줄바꿈 가능한 옵션에 추가하고 기존 엔진 동작에 연결합니다.
    private void AddEditorUiAction(string title)
    {
        var id = _propertyToolId;
        var button = new Button { Content = title, IsEnabled = _session is not null };
        button.Click += async (_, _) =>
        {
            try
            {
                if (id == "Image") await InsertImageFileAsync();
                else _session?.Execute(id);
            }
            catch (Exception ex) { EditorStatusText.Text = $"적용하지 못했습니다. {ex.Message}"; }
        };
        AddToolPropertyElement(button);
    }

    // 미확정 이동과 표시 캐시를 정리하고 배경·효과 옵션 및 목록 패널을 표시합니다.
    private void OpenEditorEffectPanel(ImageEditorUiToolDefinition definition)
    {
        CancelImageDrop();
        ClearImageMoveDisplayCache();
        var isEffectList = definition.Id == "Effects";
        EffectPanelTitle.Text = definition.Title;
        EffectDescriptionText.Text = definition.Description;
        EffectSearchBox.Visibility = ToUiVisibility(isEffectList);
        EffectListView.Visibility = ToUiVisibility(isEffectList);
        EffectListRow.Height = isEffectList ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        EffectSearchBox.Text = string.Empty;
        EffectListView.SelectedItem = null;
        EffectPropertiesScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
        _selectedEffect = null;
        EffectApplyButton.IsEnabled = _session is not null && definition.Id != "Effects";
        EditorEffectPanel.Visibility = Visibility.Visible;
        _ = UpdateEffectPreviewAsync();
    }

    // 설정 창을 닫으면 색상 추출을 취소하고 이미지와 편집 이력은 유지합니다.
    private void CloseEditorEffectPanel()
    {
        InvalidateColorEditors();
        CancelEffectPreview();
        EditorEffectPanel.Visibility = Visibility.Collapsed;
        RenderSession();
    }

    // 취소와 닫기 버튼으로 효과 설정 화면을 닫습니다.
    private void EffectPanelCloseButton_Click(object sender, RoutedEventArgs e)
    {
        CloseEditorEffectPanel();
        FocusEditorRootForKeyboardShortcuts();
    }

    // 실제 효과 목록에서 검색어에 맞는 이름과 분류를 표시합니다.
    private void EffectSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isEditorUiInitialized)
        {
            return;
        }

        var query = EffectSearchBox.Text.Trim();
        EffectListView.ItemsSource = ShareXEffectCatalog.All.Where(effect => effect.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || effect.Category.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
    }

    // 선택 효과의 실제 매개변수와 미리보기를 준비합니다.
    private void EffectListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isEditorUiInitialized && EffectListView.SelectedItem is ShareXEffectDefinition effect) ConfigureEffect(effect);
    }

    // 선택한 자르기 영역을 엔진의 이미지 변형으로 확정합니다.
    private void CropApplyButton_Click(object sender, RoutedEventArgs e)
    {
        _session?.Execute("Crop");
    }

    // 자르기 설정에서 취소하면 기본 선택 도구로 돌아갑니다.
    private void CropCancelButton_Click(object sender, RoutedEventArgs e)
    {
        CancelPointerInteraction();
        SelectEditorUiTool(DefaultUiToolId);
        FocusEditorRootForKeyboardShortcuts();
    }

    // 채우기·Alt 스포이드·픽셀 선택을 우선 전달하고 일반 객체와 가운데 버튼 이동을 처리합니다.
    private async void ImageSurface_UiPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (IsEventSourceWithinElement(e.OriginalSource, CanvasResizeLayer)) return;
        if (IsEventSourceWithinElement(e.OriginalSource, InlineTextEditor) || _isEffectApplying || EditorEffectPanel.Visibility == Visibility.Visible) return;
        CompleteInlineTextEdit();
        var point = e.GetCurrentPoint(ImageSurface);
        if (point.Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed)
        {
            BeginScrollPan(e);
        }
        else if (point.Properties.IsLeftButtonPressed)
        {
            FocusEditorRootForKeyboardShortcuts();
            if (_session is not null && OriginalViewButton.IsChecked != true)
            {
                _lastPointerPoint = MapPointerToImagePoint(point.Position);
                if (_selectedUiToolId == "BucketFill" && _pixelTransform is null)
                {
                    e.Handled = true;
                    if ((GetAsyncKeyState(0x12) & KeyStatePressed) != 0) SampleBucketFillColor(point.Position);
                    else await ApplyBucketFillAsync(_lastPointerPoint);
                    return;
                }
                if (TryBeginPixelPointer(_lastPointerPoint))
                {
                    if (_pixelSelecting || _pixelTransformDragging) ImageSurface.CapturePointer(e.Pointer);
                    e.Handled = true;
                    return;
                }
                if (ShouldBeginInlineTextEdit(_lastPointerPoint))
                {
                    BeginInlineTextEdit(_lastPointerPoint);
                    e.Handled = true;
                    return;
                }
                if (TryBeginImageMove(e, _lastPointerPoint)) { e.Handled = true; return; }
                _pointerActive = true;
                ImageSurface.CapturePointer(e.Pointer);
                SyncDrawingModifiers();
                _session.PointerPressed(_lastPointerPoint);
                if (!QueueDrawingDisplay()) QueueAnnotationDisplay();
            }
        }

        e.Handled = true;
    }

    // 원본 보기 진입은 미확정 픽셀 변형·이동을 취소하고 원본 바이트로 비교합니다.
    private void OriginalViewButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isEffectApplying) return;
        if (OriginalViewButton.IsChecked == true)
        {
            CancelPixelSelection();
            CancelImageDrop();
            ClearImageMoveDisplayCache();
            CancelPointerInteraction();
        }
        CompleteInlineTextEdit();
        var showOriginal = OriginalViewButton.IsChecked == true && SourceImage.Source is not null;
        OriginalPreviewImage.Source = showOriginal ? _originalImage : null;
        if (showOriginal && _originalImage is { } original)
        {
            _sourcePixelWidth = original.PixelWidth;
            _sourcePixelHeight = original.PixelHeight;
            ApplyImageSurfaceZoom(_imageZoom);
        }
        OriginalPreviewImage.Visibility = ToUiVisibility(showOriginal);
        SourceImage.Visibility = ToUiVisibility(!showOriginal);
        SelectionHandlesCanvas.Visibility = ToUiVisibility(!showOriginal);
        ToolSelectionPanel.IsEnabled = !showOriginal;
        ToolPropertiesPanel.IsEnabled = !showOriginal;
        CloseEditorEffectPanel();
        RenderSession();
        FocusEditorRootForKeyboardShortcuts();
    }

    // 확대 버튼으로 실제 이미지 표시 배율만 높입니다.
    private void ZoomInButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyImageSurfaceZoom(_imageZoom * ImageZoomStep);
    }

    // 축소 버튼으로 실제 이미지 표시 배율만 낮춥니다.
    private void ZoomOutButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyImageSurfaceZoom(_imageZoom / ImageZoomStep);
    }

    // 이미지 표시 크기를 현재 작업 영역에 맞춥니다.
    private void FitImageButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyInitialFitZoom();
    }

    // 기록·배율·미확정 픽셀 변형에 맞춰 정보와 보기·이력 버튼 상태를 갱신합니다.
    private void UpdateEditorUiImageState()
    {
        if (!_isEditorUiInitialized)
        {
            return;
        }

        var hasImage = _hasSourceItem && _sourcePixelWidth > 0 && _sourcePixelHeight > 0;
        UpdateCanvasResizeVisibility();
        CurrentImageInfoText.Text = hasImage ? $"{_sourcePixelWidth} × {_sourcePixelHeight} px" : "선택된 이미지 없음";
        ImageZoomText.Text = hasImage ? $"{_imageZoom:P0}" : "—";
        ZoomInButton.IsEnabled = hasImage && _imageZoom < MaximumImageZoom;
        ZoomOutButton.IsEnabled = hasImage && _imageZoom > MinimumImageZoom;
        FitImageButton.IsEnabled = hasImage;
        OriginalViewButton.IsEnabled = hasImage && !_isEffectApplying;
        ResetEditButton.IsEnabled = !_isEffectApplying && _session?.HasChanges == true;
        UndoButton.IsEnabled = !_isEffectApplying && (_pixelTransform is not null || _session?.CanUndo == true);
        RedoButton.IsEnabled = !_isEffectApplying && _pixelTransform is null && _session?.CanRedo == true;
        CropApplyButton.IsEnabled = !_isEffectApplying && _session is not null;
        OriginalPreviewImage.Width = ImageSurface.Width;
        OriginalPreviewImage.Height = ImageSurface.Height;
    }

    // 캡처 전환에서 원본 보기와 설정 패널을 정리하고 새 이미지 크기 속성을 다시 준비합니다.
    private void ResetEditorUiImageState()
    {
        if (!_isEditorUiInitialized)
        {
            return;
        }

        OriginalViewButton.IsChecked = false;
        OriginalPreviewImage.Source = null;
        OriginalPreviewImage.Visibility = Visibility.Collapsed;
        SourceImage.Visibility = Visibility.Visible;
        SelectionHandlesCanvas.Visibility = Visibility.Visible;
        ToolSelectionPanel.IsEnabled = _session is not null;
        ToolPropertiesPanel.IsEnabled = _session is not null;
        foreach (var key in new[] { "Resize.width", "Resize.height", "CanvasSize.width", "CanvasSize.height" })
        {
            _uiPropertyValues.Remove(key);
        }
        CloseEditorEffectPanel();
        UpdateEditorUiImageState();
    }

    // 외부 열기 알림 중 편집 단축키를 막고 입력·팝업·영역 편집과 기존 Esc 종료를 처리합니다.
    private async void EditorUiRoot_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_historyNativeDragActive || _externalFileOpening) return;
        if (HandleEyedropperKey(e)) return;
        EditorModifierKeyChanged(sender, e);
        if (e.Handled && e.Key is VirtualKey.Shift or VirtualKey.Menu or VirtualKey.LeftShift or VirtualKey.RightShift or VirtualKey.LeftMenu or VirtualKey.RightMenu) return;
        if ((_dropActive || _captureDragOwner is not null) && e.Key == VirtualKey.Escape) { CancelImageDrop(); e.Handled = true; return; }
        if (IsEventSourceWithinElement(e.OriginalSource, InlineTextEditor) || _inlineTextSession is not null) return;
        if (_isEffectApplying && e.Key != VirtualKey.Escape) return;
        if (_isEffectApplying && _selectedUiToolId == "BucketFill" && e.Key == VirtualKey.Escape)
        {
            _effectCancellation?.Cancel(); e.Handled = true; return;
        }
        if (e.Key == VirtualKey.Escape && TryCloseOpenEditorSelectionPopup(e))
        {
            e.Handled = true;
            return;
        }

        if (e.Handled)
        {
            return;
        }

        if (e.Key == VirtualKey.Escape && EditorEffectPanel.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            CloseEditorEffectPanel();
            FocusEditorRootForKeyboardShortcuts();
            return;
        }

        if (!IsUiPropertyInput(e.OriginalSource) && !IsEventSourceWithinElement(e.OriginalSource, RecentCaptureListView) &&
            HandlePixelSelectionKey(e.Key, IsControlPressed(), (GetAsyncKeyState(0x10) & KeyStatePressed) != 0))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            if (e.KeyStatus.WasKeyDown) return;
            var wasPointerInteractionActive = _pointerActive || _isScrollPanning || _pendingImageMove is not null;
            CancelPointerInteraction();
            if (EditorEffectPanel.Visibility == Visibility.Visible)
            {
                CloseEditorEffectPanel();
                FocusEditorRootForKeyboardShortcuts();
            }
            else if (_selectedUiToolId != DefaultUiToolId)
            {
                SelectEditorUiTool(DefaultUiToolId);
            }
            else if (!wasPointerInteractionActive)
            {
                Close();
            }
            return;
        }

        if (IsUiPropertyInput(e.OriginalSource))
        {
            return;
        }

        if (IsControlPressed() && e.Key == VirtualKey.C && IsEventSourceWithinElement(e.OriginalSource, RecentCaptureListView))
        {
            e.Handled = true;
            await CopySelectedCapturesToAsync(CaptureTransferData.CopyAsync);
        }
        else if (IsControlPressed() && e.Key == VirtualKey.A && IsEventSourceWithinElement(e.OriginalSource, RecentCaptureListView))
        {
            e.Handled = true;
            _isHistorySelectionInternal = true;
            try { RecentCaptureListView.SelectAll(); }
            finally { _isHistorySelectionInternal = false; }
            UpdateHistorySelectionActions();
        }
        else if (e.Key == VirtualKey.Delete && IsEventSourceWithinElement(e.OriginalSource, RecentCaptureListView))
        {
            e.Handled = true;
            await DeleteSelectedHistoryItemsAsync();
        }
        else if (IsControlPressed() && e.Key == VirtualKey.S)
        {
            e.Handled = true;
            await SaveFromKeyboardShortcutAsync();
        }
        else if (IsControlPressed() && e.Key == VirtualKey.C)
        {
            e.Handled = true;
            bool entireImage = (GetAsyncKeyState(0x10) & KeyStatePressed) != 0 || IsEventSourceWithinElement(e.OriginalSource, RecentCaptureListView);
            await CopyImageFromShortcutToAsync(entireImage, AppServices.Clipboard.CopyPngAsync);
        }
        else if (IsControlPressed() && e.Key is VirtualKey.Z or VirtualKey.Y)
        {
            e.Handled = true;
            CancelPointerInteraction();
            if (e.Key == VirtualKey.Z) _session?.Undo(); else _session?.Redo();
        }
        else if (IsControlPressed() && e.Key == VirtualKey.D) { e.Handled = true; CancelPointerInteraction(); _session?.DuplicateSelected(); }
        else if (IsControlPressed() && e.Key == VirtualKey.V) { e.Handled = true; await PasteImagesFromAsync(AppServices.Clipboard.ReadImagesAsync); }
        else if (e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down && !_pointerActive && !_dropActive && !IsEventSourceWithinElement(e.OriginalSource, RecentCaptureListView) && _session?.Core.SelectedAnnotation is not null)
        {
            var step = (GetAsyncKeyState(0x10) & KeyStatePressed) != 0 ? 10 : 1;
            var delta = e.Key switch { VirtualKey.Left => new SKPoint(-step, 0), VirtualKey.Right => new SKPoint(step, 0), VirtualKey.Up => new SKPoint(0, -step), _ => new SKPoint(0, step) };
            try { _session.NudgeSelected(delta); } catch (Exception ex) { EditorStatusText.Text = $"객체를 이동하지 못했습니다. {ex.Message}"; }
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Delete) { e.Handled = true; CancelPointerInteraction(); _session?.DeleteSelected(); }
        else if (e.Key == VirtualKey.Enter && _selectedUiToolId is "Crop" or "CutOut") { e.Handled = true; _session?.Execute(_selectedUiToolId); }
    }

    // 속성 입력기에 포커스가 있으면 문자·복사·삭제·한글 조합을 해당 입력기에 맡깁니다.
    private bool IsUiPropertyInput(object? source)
    {
        var focused = FocusManager.GetFocusedElement(IntegratedResultRoot.XamlRoot);
        return IsEventSourceWithinElement(source, ToolPropertiesPanel)
            || IsEventSourceWithinElement(source, EffectSearchBox)
            || IsEventSourceWithinElement(source, EffectPropertiesPanel)
            || IsEventSourceWithinElement(focused, ToolPropertiesPanel)
            || IsEventSourceWithinElement(focused, EffectSearchBox)
            || IsEventSourceWithinElement(focused, EffectPropertiesPanel)
            || IsEventSourceWithinElement(source, InlineTextEditor)
            || IsEventSourceWithinElement(focused, InlineTextEditor);
    }

    // 표시 여부를 XAML 가시성 값으로 변환합니다.
    private static Visibility ToUiVisibility(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

}


