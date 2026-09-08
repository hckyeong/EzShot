using System.Text.Json;
using EzShot.Core.Recording;
using EzShot.Core.Settings;
using EzShot.Infrastructure.Settings;

namespace EzShot.Infrastructure.Tests.Settings;

public sealed class JsonSettingsStoreTests : IDisposable
{
    private readonly string _testDirectory;

    public JsonSettingsStoreTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), "EzShot.Tests", Guid.NewGuid().ToString("N"));
    }

    [Fact]
    public async Task SaveAsync_And_LoadAsync_Preserves_New_AppSettings_Values()
    {
        var settingsPath = Path.Combine(_testDirectory, "nested", "settings.json");
        var store = new JsonSettingsStore(settingsPath);
        var settings = new AppSettings
        {
            DirectCaptureHotkey = new HotkeyGesture(true, false, false, false, "a"),
            RegionCaptureHotkey = new HotkeyGesture(false, true, false, false, "b"),
            FullscreenCaptureHotkey = new HotkeyGesture(false, false, true, false, "c"),
            MonitorCaptureHotkey = new HotkeyGesture(false, false, false, true, "d"),
            UnitRegionCaptureHotkey = new HotkeyGesture(true, true, false, false, "e"),
            AreaRecordingHotkey = new HotkeyGesture(true, false, true, false, "f"),
            UnitRegionRecordingHotkey = new HotkeyGesture(false, true, true, false, "g"),
            MonitorRecordingHotkey = new HotkeyGesture(true, true, true, false, "h"),
            CaptureHistoryHotkey = new HotkeyGesture(false, false, false, false, "i"),
            ShowMainWindowHotkey = new HotkeyGesture(true, false, false, true, "j"),
            RecordingFrameRate = 60,
            CopyScreenshotToClipboard = false,
            IncludeSystemAudio = true,
            StartWithWindows = true
        };

        await store.SaveAsync(settings);
        var loaded = await store.LoadAsync();

        Assert.Equal(settings, loaded);
    }

    [Fact]
    public async Task SaveAsync_And_LoadAsync_Preserves_RecordingQualityProfile()
    {
        var settingsPath = Path.Combine(_testDirectory, "settings.json");
        var store = new JsonSettingsStore(settingsPath);
        var settings = new AppSettings
        {
            RecordingFrameRate = 60,
            RecordingQualityProfile = RecordingQualityProfile.Game
        };

        await store.SaveAsync(settings);
        var loaded = await store.LoadAsync();

        Assert.Equal(RecordingQualityProfile.Game, loaded.RecordingQualityProfile);
    }

    [Fact]
    public async Task LoadAsync_Normalizes_Default_RecordingQualityProfile()
    {
        var settingsPath = Path.Combine(_testDirectory, "settings.json");
        Directory.CreateDirectory(_testDirectory);
        await File.WriteAllTextAsync(settingsPath, """
        {
          "RecordingFrameRate": 30
        }
        """);
        var store = new JsonSettingsStore(settingsPath);

        var settings = await store.LoadAsync();

        Assert.Equal(RecordingQualityProfile.Standard, settings.RecordingQualityProfile);
    }

    [Fact]
    public async Task SaveAsync_Does_Not_Write_Removed_RecordingPreset()
    {
        var settingsPath = Path.Combine(_testDirectory, "settings.json");
        var store = new JsonSettingsStore(settingsPath);
        var settings = new AppSettings
        {
            DirectCaptureHotkey = new HotkeyGesture(true, true, false, false, "s"),
            RecordingFrameRate = 60
        };

        await store.SaveAsync(settings);
        var json = await File.ReadAllTextAsync(settingsPath);

        Assert.Contains(Environment.NewLine, json);
        Assert.Contains("\"RecordingFrameRate\": 60", json);
        Assert.DoesNotContain("RecordingPreset", json);
        Assert.DoesNotContain(nameof(HotkeyGesture.IsAssigned), json);
        Assert.DoesNotContain(nameof(HotkeyGesture.DisplayText), json);
    }

    [Fact]
    public async Task LoadAsync_Ignores_Legacy_RecordingPreset()
    {
        var settingsPath = Path.Combine(_testDirectory, "settings.json");
        Directory.CreateDirectory(_testDirectory);
        await File.WriteAllTextAsync(settingsPath, """
        {
          "RecordingPreset": "HighQuality",
          "RecordingFrameRate": 24,
          "DirectCaptureHotkey": {
            "Ctrl": true,
            "Shift": false,
            "Alt": false,
            "Win": false,
            "Key": "d"
          }
        }
        """);
        var store = new JsonSettingsStore(settingsPath);

        var settings = await store.LoadAsync();

        Assert.Equal(24, settings.RecordingFrameRate);
        Assert.Equal("Ctrl + D", settings.DirectCaptureHotkey.DisplayText);
    }

    [Fact]
    public async Task LoadAsync_Returns_Default_Settings_When_File_Does_Not_Exist()
    {
        var store = new JsonSettingsStore(Path.Combine(_testDirectory, "missing.json"));

        var settings = await store.LoadAsync();

        Assert.Equal(new AppSettings(), settings);
    }

    [Fact]
    public async Task LoadAsync_Returns_Default_Settings_When_Json_Result_Is_Null()
    {
        var settingsPath = Path.Combine(_testDirectory, "settings.json");
        Directory.CreateDirectory(_testDirectory);
        await File.WriteAllTextAsync(settingsPath, "null");
        var store = new JsonSettingsStore(settingsPath);

        var settings = await store.LoadAsync();

        Assert.Equal(new AppSettings(), settings);
    }

    [Fact]
    public async Task LoadAsync_Normalizes_Null_Hotkeys_To_None_For_All_New_Slots()
    {
        var settingsPath = Path.Combine(_testDirectory, "settings.json");
        Directory.CreateDirectory(_testDirectory);
        var json = JsonSerializer.Serialize(new
        {
            DirectCaptureHotkey = (object?)null,
            RegionCaptureHotkey = (object?)null,
            FullscreenCaptureHotkey = (object?)null,
            MonitorCaptureHotkey = (object?)null,
            UnitRegionCaptureHotkey = (object?)null,
            AreaRecordingHotkey = (object?)null,
            UnitRegionRecordingHotkey = (object?)null,
            MonitorRecordingHotkey = (object?)null,
            CaptureHistoryHotkey = (object?)null,
            ShowMainWindowHotkey = (object?)null,
            RecordingFrameRate = 0,
            CopyScreenshotToClipboard = false,
            IncludeSystemAudio = true,
            StartWithWindows = true
        });
        await File.WriteAllTextAsync(settingsPath, json);
        var store = new JsonSettingsStore(settingsPath);

        var settings = await store.LoadAsync();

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
        Assert.Equal(30, settings.RecordingFrameRate);
        Assert.False(settings.CopyScreenshotToClipboard);
        Assert.True(settings.IncludeSystemAudio);
        Assert.True(settings.StartWithWindows);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }
}
