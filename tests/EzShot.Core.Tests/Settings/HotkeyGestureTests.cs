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
    public void Empty_Returns_Unassigned_Display_Text()
    {
        Assert.Equal("없음", HotkeyGesture.None.DisplayText);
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
    public void Key_Normalizes_Lowercase_Key_For_Display_And_Storage()
    {
        var gesture = new HotkeyGesture(false, false, false, false, "s");

        Assert.Equal("S", gesture.Key);
        Assert.Equal("S", gesture.DisplayText);
    }

    [Fact]
    public void Key_Trims_And_Normalizes_For_Storage()
    {
        var gesture = new HotkeyGesture(false, false, false, false, " f ");

        Assert.Equal("F", gesture.Key);
        Assert.Equal("F", gesture.DisplayText);
    }

    [Theory]
    [InlineData("PrintScreen")]
    [InlineData("printscreen")]
    [InlineData("Print Screen")]
    [InlineData("PrtSc")]
    [InlineData("Snapshot")]
    [InlineData("PrintScreenshot")]
    public void Key_Normalizes_PrintScreen_Aliases_For_Display_And_Storage(string key)
    {
        var gesture = new HotkeyGesture(true, false, false, false, key);

        Assert.Equal(HotkeyGesture.PrintScreenKey, gesture.Key);
        Assert.Equal("Ctrl + PrintScreen", gesture.DisplayText);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Empty_Or_Null_Key_Is_Unassigned(string? key)
    {
        var gesture = new HotkeyGesture(false, false, false, false, key!);

        Assert.False(gesture.IsAssigned);
        Assert.Equal(string.Empty, gesture.Key);
        Assert.Equal("없음", gesture.DisplayText);
    }

    [Fact]
    public void Key_Throws_When_Normalized_Key_Has_Multiple_Characters()
    {
        Assert.Throws<ArgumentException>(() => new HotkeyGesture(false, false, false, false, "F12"));
    }

    [Fact]
    public void AppSettings_Defaults_To_No_Global_Hotkeys()
    {
        var settings = new AppSettings();

        Assert.Equal(HotkeyGesture.None, settings.DirectCaptureHotkey);
        Assert.Equal(HotkeyGesture.None, settings.RegionCaptureHotkey);
        Assert.Equal(HotkeyGesture.None, settings.FullscreenCaptureHotkey);
        Assert.Equal(HotkeyGesture.None, settings.MonitorCaptureHotkey);
        Assert.Equal(HotkeyGesture.None, settings.UnitRegionCaptureHotkey);
        Assert.Equal(HotkeyGesture.None, settings.AreaRecordingHotkey);
        Assert.Equal(HotkeyGesture.None, settings.UnitRegionRecordingHotkey);
        Assert.Equal(HotkeyGesture.None, settings.MonitorRecordingHotkey);
        Assert.Equal(HotkeyGesture.None, settings.CaptureHistoryHotkey);
        Assert.Equal(HotkeyGesture.None, settings.ShowMainWindowHotkey);
    }

    [Fact]
    public void AppSettings_Defaults_To_Copy_Screenshot_And_Thirty_Fps_Recording()
    {
        var settings = new AppSettings();

        Assert.True(settings.CopyScreenshotToClipboard);
        Assert.Equal(30, settings.RecordingFrameRate);
    }
}
