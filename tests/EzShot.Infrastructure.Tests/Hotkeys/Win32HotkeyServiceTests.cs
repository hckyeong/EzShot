using EzShot.Core.Settings;
using EzShot.Infrastructure.Hotkeys;

namespace EzShot.Infrastructure.Tests.Hotkeys;

public sealed class Win32HotkeyServiceTests
{
    [Fact]
    public void BuildModifiers_Includes_ModNoRepeat_And_Selected_Modifiers()
    {
        var gesture = new HotkeyGesture(ctrl: true, shift: false, alt: true, win: false, key: "s");

        var modifiers = Win32HotkeyService.BuildModifiers(gesture);

        Assert.Equal(0x4000u | 0x0002u | 0x0001u, modifiers);
    }

    [Fact]
    public void BuildModifiers_Includes_All_Modifiers()
    {
        var gesture = new HotkeyGesture(ctrl: true, shift: true, alt: true, win: true, key: "s");

        var modifiers = Win32HotkeyService.BuildModifiers(gesture);

        Assert.Equal(0x4000u | 0x0002u | 0x0004u | 0x0001u | 0x0008u, modifiers);
    }

    [Fact]
    public void BuildVirtualKey_Returns_Normalized_Key_Code()
    {
        var gesture = new HotkeyGesture(ctrl: true, shift: false, alt: false, win: false, key: "s");

        var virtualKey = Win32HotkeyService.BuildVirtualKey(gesture);

        Assert.Equal((uint)'S', virtualKey);
    }

    [Fact]
    public void BuildVirtualKey_Throws_For_Unassigned_Gesture()
    {
        Assert.Throws<ArgumentException>(() => Win32HotkeyService.BuildVirtualKey(HotkeyGesture.None));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("-")]
    [InlineData("=")]
    public void BuildVirtualKey_Throws_For_Unsupported_Punctuation(string key)
    {
        var gesture = new HotkeyGesture(ctrl: true, shift: false, alt: false, win: false, key: key);

        Assert.Throws<ArgumentException>(() => Win32HotkeyService.BuildVirtualKey(gesture));
    }

    [Fact]
    public void BuildVirtualKey_Supports_Digit_Keys()
    {
        var gesture = new HotkeyGesture(ctrl: true, shift: false, alt: false, win: false, key: "1");

        var virtualKey = Win32HotkeyService.BuildVirtualKey(gesture);

        Assert.Equal((uint)'1', virtualKey);
    }

    [Fact]
    public void BuildVirtualKey_Supports_PrintScreen_Key()
    {
        var gesture = new HotkeyGesture(ctrl: false, shift: false, alt: false, win: false, key: "PrintScreen");

        var virtualKey = Win32HotkeyService.BuildVirtualKey(gesture);

        Assert.Equal(0x2Cu, virtualKey);
    }

    [Fact]
    public void Register_Returns_False_For_Unassigned_Gesture()
    {
        var service = new Win32HotkeyService();

        var registered = service.Register(nint.Zero, id: 1, HotkeyGesture.None);

        Assert.False(registered);
    }
}
