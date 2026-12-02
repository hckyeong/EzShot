using EzShot.App.Services;
using EzShot.Core.Settings;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    // 허용된 기본 옵션만 새 편집창에 적용하고 선택 객체와 텍스트 내용은 복원하지 않는다.
    private void RestoreImagePreferences()
    {
        if (!AppServices.SettingsLoaded) return;
        ApplyImagePreferences(AppServices.Preferences);
    }

    // 검증된 기본값을 컨트롤과 도구 사전에 적용한다.
    private void ApplyImagePreferences(EditorPreferences preferences)
    {
        foreach (var pair in preferences.ImageNumbers) _uiPropertyValues[pair.Key] = pair.Value;
        foreach (var pair in preferences.ImageChoices) _uiPropertyValues[pair.Key] = pair.Value;
        foreach (var pair in preferences.ImageColors) _uiPropertyValues[pair.Key] = pair.Value;
        ThicknessNumberBox.Value = preferences.ImageNumbers.GetValueOrDefault("thickness", ThicknessNumberBox.Value);
        TextSizeNumberBox.Value = preferences.ImageNumbers.GetValueOrDefault("fontSize", TextSizeNumberBox.Value);
        if (preferences.ImageColors.TryGetValue("color", out var color))
        {
            var item = ColorSelector.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, color));
            if (item is null) { item = new ComboBoxItem { Content = "최근 색상", Tag = color }; ColorSelector.Items.Add(item); }
            ColorSelector.SelectedItem = item;
            _currentColor = color;
        }
    }

    // 직접 변경한 속성만 저장 대상으로 표시하고 기존 엔진 옵션 경로를 유지한다.
    private void SetUserEditorOption(string key, object value)
    {
        RememberImageOption(key, value);
        SetEditorOption(key, value);
    }

    // 명시적인 사용자 옵션 변경만 타입별 허용 목록을 거쳐 다음 작업의 기본값으로 저장한다.
    private void RememberImageOption(string key, object value)
    {
        if (!_isEditorUiInitialized || _synchronizingSelection || _isEffectApplying) return;
        AppServices.ChangePreferences(p =>
        {
            if (value is double number && EditorPreferences.NumberRanges.ContainsKey(key))
                return p with { ImageNumbers = new(p.ImageNumbers) { [key] = number } };
            if (value is string text && EditorPreferences.Choices.ContainsKey(key))
                return p with { ImageChoices = new(p.ImageChoices) { [key] = text } };
            if (value is string color && key is "color" or "Background.color" or "Background.color2" or "BucketFill.color")
                return p with { ImageColors = new(p.ImageColors) { [key] = color } };
            return p;
        });
    }
}
