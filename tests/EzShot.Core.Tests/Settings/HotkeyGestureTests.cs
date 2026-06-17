using EzShot.Core.Recording;
using EzShot.Core.Settings;

namespace EzShot.Core.Tests.Settings;

public sealed class HotkeyGestureTests
{
    [Fact]
    public void Empty_Returns_No_Assigned_Hotkey()
    {
        Assert.False(HotkeyGesture.None.IsAssigned);
    }

    [Fact]
    public void DisplayText_Formats_Modifiers_And_Key()
    {
        var gesture = new HotkeyGesture(true, true, false, false, "S");

        Assert.Equal("Ctrl + Shift + S", gesture.DisplayText);
    }

    [Fact]
    public void DisplayText_Normalizes_Key_To_Uppercase()
    {
        var gesture = new HotkeyGesture(false, false, true, false, "s");

        Assert.Equal("Alt + S", gesture.DisplayText);
    }

    [Fact]
    public void AppSettings_Defaults_To_No_Global_Hotkeys()
    {
        var settings = new AppSettings();

        Assert.Equal(HotkeyGesture.None, settings.AreaCaptureHotkey);
        Assert.Equal(HotkeyGesture.None, settings.FullscreenCaptureHotkey);
        Assert.Equal(HotkeyGesture.None, settings.AreaRecordingHotkey);
        Assert.Equal(HotkeyGesture.None, settings.FullscreenRecordingHotkey);
    }

    [Fact]
    public void AppSettings_Defaults_To_Copy_Screenshot_And_Balanced_Recording()
    {
        var settings = new AppSettings();

        Assert.True(settings.CopyScreenshotToClipboard);
        Assert.Equal(RecordingPreset.Balanced, settings.RecordingPreset);
    }
}
