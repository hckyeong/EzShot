using EzShot.Core.Settings;
using Microsoft.UI.Xaml.Input;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace EzShot.App.Views;

public sealed partial class HotkeyEditorDialog : ContentDialog
{
    private const int KeyStatePressed = 0x8000;
    private const int VirtualKeyControl = 0x11;
    private const int VirtualKeyShift = 0x10;
    private const int VirtualKeyAlt = 0x12;
    private const int VirtualKeyLeftWin = 0x5B;
    private const int VirtualKeyRightWin = 0x5C;

    public HotkeyEditorDialog(HotkeyGesture currentGesture)
    {
        InitializeComponent();
        ApplyGesture(currentGesture ?? HotkeyGesture.None);
        Loaded += HotkeyEditorDialog_Loaded;
    }

    public HotkeyGesture SelectedGesture { get; private set; } = HotkeyGesture.None;

    public bool WasCleared { get; private set; }

    private void HotkeyEditorDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        SelectedGesture = SelectedGesture.IsAssigned ? SelectedGesture : HotkeyGesture.None;
    }

    private void HotkeyEditorDialog_Loaded(object sender, RoutedEventArgs e)
    {
        HotkeyInputBox.Focus(FocusState.Programmatic);
    }

    private void HotkeyInputBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        e.Handled = true;

        if (e.Key is VirtualKey.Back or VirtualKey.Delete)
        {
            ApplyGesture(HotkeyGesture.None);
            return;
        }

        var key = NormalizeHotkeyKey(e.Key);
        if (key is null)
        {
            return;
        }

        ApplyGesture(new HotkeyGesture(
            IsPressed(VirtualKeyControl),
            IsPressed(VirtualKeyShift),
            IsPressed(VirtualKeyAlt),
            IsPressed(VirtualKeyLeftWin) || IsPressed(VirtualKeyRightWin),
            key));
    }

    private void HotkeyInputBox_KeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Snapshot)
        {
            return;
        }

        HotkeyInputBox_KeyDown(sender, e);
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

    private static string? NormalizeHotkeyKey(VirtualKey key)
    {
        if (key == VirtualKey.Snapshot)
        {
            return HotkeyGesture.PrintScreenKey;
        }

        var keyValue = (int)key;

        if (keyValue is >= 'A' and <= 'Z')
        {
            return ((char)keyValue).ToString();
        }

        if (keyValue is >= '0' and <= '9')
        {
            return ((char)keyValue).ToString();
        }

        return null;
    }

    private void ApplyGesture(HotkeyGesture gesture)
    {
        SelectedGesture = gesture;
        HotkeyInputBox.Text = gesture.DisplayText;
    }

    private static bool IsPressed(int virtualKey)
    {
        return (GetAsyncKeyState(virtualKey) & KeyStatePressed) != 0;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
