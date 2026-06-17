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
    public async Task SaveAsync_And_LoadAsync_Preserves_AppSettings_Values()
    {
        var settingsPath = Path.Combine(_testDirectory, "nested", "settings.json");
        var store = new JsonSettingsStore(settingsPath);
        var settings = new AppSettings
        {
            AreaCaptureHotkey = new HotkeyGesture(true, false, false, false, "a"),
            FullscreenCaptureHotkey = new HotkeyGesture(false, true, false, false, "b"),
            AreaRecordingHotkey = new HotkeyGesture(false, false, true, false, "c"),
            FullscreenRecordingHotkey = new HotkeyGesture(false, false, false, true, "d"),
            RecordingPreset = RecordingPreset.HighQuality,
            CopyScreenshotToClipboard = false,
            IncludeSystemAudio = true
        };

        await store.SaveAsync(settings);
        var loaded = await store.LoadAsync();

        Assert.Equal(settings, loaded);
    }

    [Fact]
    public async Task SaveAsync_Does_Not_Write_Computed_Hotkey_Properties()
    {
        var settingsPath = Path.Combine(_testDirectory, "settings.json");
        var store = new JsonSettingsStore(settingsPath);
        var settings = new AppSettings
        {
            AreaCaptureHotkey = new HotkeyGesture(true, true, false, false, "s"),
            RecordingPreset = RecordingPreset.HighQuality
        };

        await store.SaveAsync(settings);
        var json = await File.ReadAllTextAsync(settingsPath);

        Assert.Contains(Environment.NewLine, json);
        Assert.Contains("\"RecordingPreset\": \"HighQuality\"", json);
        Assert.DoesNotContain(nameof(HotkeyGesture.IsAssigned), json);
        Assert.DoesNotContain(nameof(HotkeyGesture.DisplayText), json);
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
    public async Task LoadAsync_Normalizes_Null_Hotkeys_To_None()
    {
        var settingsPath = Path.Combine(_testDirectory, "settings.json");
        Directory.CreateDirectory(_testDirectory);
        var json = JsonSerializer.Serialize(new
        {
            AreaCaptureHotkey = (object?)null,
            FullscreenCaptureHotkey = (object?)null,
            AreaRecordingHotkey = (object?)null,
            FullscreenRecordingHotkey = (object?)null,
            RecordingPreset = RecordingPreset.SmallSize,
            CopyScreenshotToClipboard = false,
            IncludeSystemAudio = true
        });
        await File.WriteAllTextAsync(settingsPath, json);
        var store = new JsonSettingsStore(settingsPath);

        var settings = await store.LoadAsync();

        Assert.Equal(HotkeyGesture.None, settings.AreaCaptureHotkey);
        Assert.Equal(HotkeyGesture.None, settings.FullscreenCaptureHotkey);
        Assert.Equal(HotkeyGesture.None, settings.AreaRecordingHotkey);
        Assert.Equal(HotkeyGesture.None, settings.FullscreenRecordingHotkey);
        Assert.Equal(RecordingPreset.SmallSize, settings.RecordingPreset);
        Assert.False(settings.CopyScreenshotToClipboard);
        Assert.True(settings.IncludeSystemAudio);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }
}
