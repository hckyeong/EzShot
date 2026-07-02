using System.Xml.Linq;

namespace EzShot.Core.Tests.App;

public sealed class SettingsPageLayoutTests
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void SettingsPage_Removes_Recording_Quality_Preset_And_Shows_Source_Fps()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml"));
        var document = XDocument.Parse(xaml);

        Assert.DoesNotContain("품질 프리셋", xaml);
        Assert.DoesNotContain("녹화 품질", xaml);

        var frameRateComboBox = FindElementByName(document.Root!, "RecordingFrameRateComboBox");
        Assert.Equal("원본 녹화 FPS", (string?)frameRateComboBox.Attribute("Header"));
        Assert.Contains("RecordingFrameRateComboBox_SelectionChanged", xaml);

        var frameRates = frameRateComboBox
            .Elements(Presentation + "ComboBoxItem")
            .Select(element => (string?)element.Attribute("Content"))
            .ToArray();

        Assert.Contains("15", frameRates);
        Assert.Contains("24", frameRates);
        Assert.Contains("30", frameRates);
        Assert.Contains("60", frameRates);
    }

    [Fact]
    public void SettingsPage_Contains_User_Configurable_Hotkey_Buttons()
    {
        var xaml = XDocument.Load(FindAppFilePath("Views", "SettingsPage.xaml"));

        Assert.NotNull(FindElementByName(xaml.Root!, "StartWithWindowsToggleSwitch"));
        Assert.NotNull(FindElementByName(xaml.Root!, "DirectCaptureHotkeyButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "RegionCaptureHotkeyButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "FullscreenCaptureHotkeyButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "MonitorCaptureHotkeyButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "UnitRegionCaptureHotkeyButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "AreaRecordingHotkeyButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "UnitRegionRecordingHotkeyButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "MonitorRecordingHotkeyButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "CaptureHistoryHotkeyButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "ShowMainWindowHotkeyButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "PrintScreenSettingsButton"));
        Assert.NotNull(FindElementByName(xaml.Root!, "SettingsStatusText"));
    }

    [Fact]
    public void SettingsPage_Indents_Setting_Groups_And_Separates_Capture_And_Recording_Hotkeys()
    {
        var xaml = XDocument.Load(FindAppFilePath("Views", "SettingsPage.xaml"));
        var xamlText = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml"));

        Assert.Equal("16,0,0,0", (string?)FindElementByName(xaml.Root!, "RecordingSettingsContentPanel").Attribute("Margin"));
        Assert.Equal("16,0,0,0", (string?)FindElementByName(xaml.Root!, "SystemSettingsContentPanel").Attribute("Margin"));
        Assert.Equal("16,0,0,0", (string?)FindElementByName(xaml.Root!, "HotkeySettingsContentPanel").Attribute("Margin"));
        Assert.NotNull(FindElementByName(xaml.Root!, "ProgramHotkeyGroup"));
        Assert.NotNull(FindElementByName(xaml.Root!, "CaptureHotkeyGroup"));
        Assert.NotNull(FindElementByName(xaml.Root!, "CaptureRecordingHotkeySeparator"));
        Assert.NotNull(FindElementByName(xaml.Root!, "RecordingHotkeyGroup"));
        AssertAppearsBefore(
            xamlText,
            "x:Name=\"CaptureHotkeyGroup\"",
            "x:Name=\"CaptureRecordingHotkeySeparator\"");
        AssertAppearsBefore(
            xamlText,
            "x:Name=\"CaptureRecordingHotkeySeparator\"",
            "x:Name=\"RecordingHotkeyGroup\"");
    }

    [Fact]
    public void SettingsPage_Offers_Windows_PrintScreen_Settings_When_Hotkey_Conflicts()
    {
        var xamlText = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml"));
        var xaml = XDocument.Parse(xamlText);
        var code = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml.cs"));
        var serviceCode = File.ReadAllText(FindAppFilePath("Services", "WindowsPrintScreenShortcutService.cs"));

        var button = FindElementByName(xaml.Root!, "PrintScreenSettingsButton");

        Assert.Equal("Windows PrintScreen 설정 열기", (string?)button.Attribute("Content"));
        Assert.Equal("PrintScreenSettingsButton_Click", (string?)button.Attribute("Click"));
        Assert.Contains("PrintScreen", xamlText);
        Assert.Contains("블루투스 및 장치 > 키보드", xamlText);
        Assert.Contains("Print screen 키를 사용하여 화면 캡처 열기", xamlText);
        Assert.Contains("private readonly WindowsPrintScreenShortcutService _printScreenShortcut", code);
        Assert.Contains("_printScreenShortcut.OpenSettings();", code);
        Assert.Contains("SetHotkeyRegistrationStatus", code);
        Assert.Contains("ms-settings:devices-keyboard", serviceCode);
        Assert.DoesNotContain("ms-settings:keyboard\"", serviceCode);
        Assert.DoesNotContain("ms-settings:easeofaccess-keyboard", serviceCode);
        Assert.Contains("UseShellExecute = true", serviceCode);
    }

    [Fact]
    public void SettingsPage_Contains_System_Audio_Toggle_In_Recording_Section()
    {
        var xamlText = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml"));
        var xaml = XDocument.Parse(xamlText);

        var toggle = FindElementByName(xaml.Root!, "IncludeSystemAudioToggleSwitch");
        Assert.Equal("시스템 소리 녹음", (string?)toggle.Attribute("Header"));
        Assert.Equal("IncludeSystemAudioToggleSwitch_Toggled", (string?)toggle.Attribute("Toggled"));
        Assert.Contains("IncludeSystemAudioToggleSwitch", xamlText);
    }

    [Fact]
    public void HotkeyEditorDialog_Captures_Keyboard_Input_And_Clear_Control()
    {
        var xaml = File.ReadAllText(FindAppFilePath("Views", "HotkeyEditorDialog.xaml"));
        var code = File.ReadAllText(FindAppFilePath("Views", "HotkeyEditorDialog.xaml.cs"));

        Assert.Contains("HotkeyInputBox", xaml);
        Assert.Contains("KeyDown=\"HotkeyInputBox_KeyDown\"", xaml);
        Assert.Contains("KeyUp=\"HotkeyInputBox_KeyUp\"", xaml);
        Assert.Contains("IsReadOnly=\"True\"", xaml);
        Assert.Contains("ClearHotkeyButton", xaml);
        Assert.Contains("없음으로 설정", xaml);
        Assert.DoesNotContain("CtrlCheckBox", xaml);
        Assert.DoesNotContain("KeyComboBox", xaml);
        Assert.Contains("GetAsyncKeyState", code);
        Assert.Contains("ApplyGesture(HotkeyGesture.None);", code);
        Assert.Contains("VirtualKey.Snapshot", code);
        Assert.Contains("HotkeyGesture.PrintScreenKey", code);
    }

    [Fact]
    public void SettingsPage_Code_Saves_Settings_And_Prevents_Duplicate_Hotkeys()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml.cs"));

        Assert.Contains("AppServices.SaveSettingsAsync", code);
        Assert.Contains("HasDuplicateHotkeys", code);
        Assert.Contains("같은 단축키가 이미 설정되어 있습니다.", code);
        Assert.Contains("HotkeyEditorDialog", code);
        Assert.Contains("StartupRegistrationService", code);
        Assert.Contains("StartWithWindowsToggleSwitch_Toggled", code);
        Assert.Contains("ShowMainWindowHotkeyButton.Content = _settings.ShowMainWindowHotkey.DisplayText;", code);
        Assert.Contains("AppCommandKind.ShowMainWindow => _settings.ShowMainWindowHotkey", code);
        Assert.Contains("AppCommandKind.ShowMainWindow => settings with { ShowMainWindowHotkey = gesture }", code);
        Assert.Contains("settings.ShowMainWindowHotkey", code);
    }

    [Fact]
    public void SettingsPage_Code_Loads_And_Saves_System_Audio_Setting()
    {
        var code = File.ReadAllText(FindAppFilePath("Views", "SettingsPage.xaml.cs"));

        Assert.Contains("IncludeSystemAudioToggleSwitch.IsOn = _settings.IncludeSystemAudio;", code);
        Assert.Contains("IncludeSystemAudioToggleSwitch_Toggled", code);
        Assert.Contains("IncludeSystemAudio = includeSystemAudio", code);
    }

    private static XElement FindElementByName(XElement root, string name)
    {
        return root
            .Descendants()
            .Single(element => (string?)element.Attribute(Xaml + "Name") == name);
    }

    private static void AssertAppearsBefore(string text, string first, string second)
    {
        var firstIndex = text.IndexOf(first, StringComparison.Ordinal);
        var secondIndex = text.IndexOf(second, StringComparison.Ordinal);

        Assert.True(firstIndex >= 0, $"{first} was not found.");
        Assert.True(secondIndex >= 0, $"{second} was not found.");
        Assert.True(firstIndex < secondIndex, $"{first} should appear before {second}.");
    }

    private static string FindAppFilePath(params string[] relativePathParts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var parts = new[]
            {
                directory.FullName,
                "src",
                "EzShot.App"
            }.Concat(relativePathParts).ToArray();
            var path = Path.Combine(parts);

            if (File.Exists(path))
            {
                return path;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"{Path.Combine(relativePathParts)} was not found.");
    }
}
