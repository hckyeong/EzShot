using EzShot.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace EzShot.App.Views;

public sealed partial class HotkeyEditorDialog : ContentDialog
{
    public HotkeyEditorDialog(HotkeyGesture currentGesture)
    {
        InitializeComponent();
        PopulateKeys();
        ApplyGesture(currentGesture ?? HotkeyGesture.None);
    }

    public HotkeyGesture SelectedGesture { get; private set; } = HotkeyGesture.None;

    public bool WasCleared { get; private set; }

    private void HotkeyEditorDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (KeyComboBox.SelectedItem is not string key)
        {
            SelectedGesture = HotkeyGesture.None;
            return;
        }

        SelectedGesture = new HotkeyGesture(
            CtrlCheckBox.IsChecked == true,
            ShiftCheckBox.IsChecked == true,
            AltCheckBox.IsChecked == true,
            WinCheckBox.IsChecked == true,
            key);
    }

    private void ClearHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        WasCleared = true;
        SelectedGesture = HotkeyGesture.None;
        Hide();
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        PrimaryButtonClick -= HotkeyEditorDialog_PrimaryButtonClick;
        PrimaryButtonClick += HotkeyEditorDialog_PrimaryButtonClick;
    }

    private void PopulateKeys()
    {
        foreach (var key in Enumerable.Range('A', 26).Select(value => ((char)value).ToString()))
        {
            KeyComboBox.Items.Add(key);
        }

        foreach (var key in Enumerable.Range('0', 10).Select(value => ((char)value).ToString()))
        {
            KeyComboBox.Items.Add(key);
        }
    }

    private void ApplyGesture(HotkeyGesture gesture)
    {
        CtrlCheckBox.IsChecked = gesture.Ctrl;
        ShiftCheckBox.IsChecked = gesture.Shift;
        AltCheckBox.IsChecked = gesture.Alt;
        WinCheckBox.IsChecked = gesture.Win;
        KeyComboBox.SelectedItem = gesture.IsAssigned ? gesture.Key : null;
        SelectedGesture = gesture;
    }
}
