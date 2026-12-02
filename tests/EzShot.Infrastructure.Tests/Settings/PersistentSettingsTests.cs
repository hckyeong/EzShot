using EzShot.Core.Settings;
using EzShot.Core.Windowing;
using EzShot.Infrastructure.Settings;
using System.Security.Principal;
using System.Security.AccessControl;

namespace EzShot.Infrastructure.Tests.Settings;

public sealed class PersistentSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EzShot.Tests", Guid.NewGuid().ToString("N"));

    // 검증 전용 경로를 준비한다.
    public PersistentSettingsTests() => Directory.CreateDirectory(_root);

    [Fact]
    // 손상된 주 파일 이후 저장에서도 마지막 정상 백업을 보존한다.
    public async Task CorruptPrimary_PreservesValidBackupOnNextSave()
    {
        var path = Path.Combine(_root, "settings.json");
        var store = new JsonSettingsStore(path);
        await store.SaveAsync(new() { RecordingFrameRate = 48 });
        await store.SaveAsync(new() { RecordingFrameRate = 60 });
        await File.WriteAllTextAsync(path, "{broken");
        Assert.Equal(48, (await new JsonSettingsStore(path).LoadAsync()).RecordingFrameRate);
        await store.SaveAsync(new() { RecordingFrameRate = 90 });
        Assert.Equal(48, (await new JsonSettingsStore(path + ".bak").LoadAsync()).RecordingFrameRate);
        Assert.Equal(90, (await new JsonSettingsStore(path).LoadAsync()).RecordingFrameRate);
    }

    [Fact]
    // 미래 버전 설정은 읽기와 저장 모두 거부하여 데이터 다운그레이드를 막는다.
    public async Task FutureSchema_IsNeverOverwritten()
    {
        var path = Path.Combine(_root, "settings.json");
        const string future = "{\"SchemaVersion\":100,\"RecordingFrameRate\":120}";
        await File.WriteAllTextAsync(path, future);
        var store = new JsonSettingsStore(path);
        await Assert.ThrowsAsync<NotSupportedException>(() => store.LoadAsync());
        await Assert.ThrowsAsync<NotSupportedException>(() => store.SaveAsync(new()));
        Assert.Equal(future, await File.ReadAllTextAsync(path));
    }

    [Fact]
    // 쓰기 실패 이후에도 정상 주 파일과 저장 직렬화 잠금이 유지된다.
    public async Task LockedPrimary_FailsWithoutChangingSettings()
    {
        var path = Path.Combine(_root, "settings.json");
        var store = new JsonSettingsStore(path);
        await store.SaveAsync(new() { RecordingFrameRate = 48 });
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(new() { RecordingFrameRate = 90 }));
        Assert.Equal(48, (await store.LoadAsync()).RecordingFrameRate);
        await store.SaveAsync(new() { RecordingFrameRate = 60 });
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    // 여러 창의 동시 변경을 병합하고 새 저장기에서 모든 크기를 복원한다.
    public async Task WindowUpdates_MergeAndSurviveReload()
    {
        var path = Path.Combine(_root, "window-state.json");
        var store = new WindowStateStore(path);
        var keys = new[] { "Main", "ImageEditor", "VideoEditor", "RecordingSave", "RecordingSaveProgress" };
        await Task.WhenAll(keys.Select((key, index) => store.UpdateAsync(key, new(800 + index, 600 + index, 144, index % 2 == 0))));
        var restored = new WindowStateStore(path);
        await restored.LoadAsync();
        for (var i = 0; i < keys.Length; i++) Assert.Equal(new WindowState(800 + i, 600 + i, 144, i % 2 == 0), restored.Get(keys[i]));
        Assert.Equal(new WindowPixelSize(1200, 900), restored.Get("Main")!.ToPixels(144, new(1920, 1080)));
        Assert.Equal(new WindowPixelSize(1024, 768), restored.Get("Main")!.ToPixels(192, new(1024, 768)));
    }

    [Fact]
    // 설치 위치에서 사용자별 생성·교체·일회 이관을 수행하고 기존 파일을 보존한다.
    public async Task PerUserPath_MigratesOnceAndPreservesLegacy()
    {
        var provider = new SettingsPathProvider(Path.Combine(_root, "설치 폴더"));
        provider.EnsureWritable();
        Assert.Equal(WindowsIdentity.GetCurrent().User!.Value, Path.GetFileName(provider.Root));
        var legacy = Path.Combine(_root, "이전 설정");
        var old = new JsonSettingsStore(Path.Combine(legacy, "settings.json"));
        await old.SaveAsync(new() { RecordingFrameRate = 48 });
        await provider.MigrateAsync<AppSettings>("settings.json", legacy);
        await old.SaveAsync(new() { RecordingFrameRate = 120 });
        await provider.MigrateAsync<AppSettings>("settings.json", legacy);
        Assert.Equal(48, (await new JsonSettingsStore(provider.FilePath("settings.json")).LoadAsync()).RecordingFrameRate);
        Assert.Equal(120, (await old.LoadAsync()).RecordingFrameRate);
        Assert.Throws<ArgumentException>(() => provider.FilePath("../settings.json"));
    }

    [Fact]
    // 텍스트 내용·객체 좌표·잘못된 옵션을 새 작업의 기본값에 저장하지 않는다.
    public async Task EditorPreferences_WhitelistSurvivesReload()
    {
        var store = new AtomicJsonStore<EditorPreferences>(Path.Combine(_root, "editor-preferences.json"), EditorPreferences.Normalize);
        await store.SaveAsync(new()
        {
            ImageNumbers = new() { ["Blur.strength"] = 25, ["CanvasSize.width"] = 9999, ["fontSize"] = -2 },
            ImageChoices = new() { ["Text.text"] = "복원하면 안 되는 내용", ["Text.fontFamily"] = "Noto Sans KR" },
            VideoStyle = new(Text: "입력 내용", FontSize: 45), ExportFps = 59.94, Snap = false
        });
        var restored = await store.LoadAsync();
        Assert.Single(restored.ImageNumbers); Assert.Single(restored.ImageChoices);
        Assert.Equal("", restored.VideoStyle.Text); Assert.Equal(45, restored.VideoStyle.FontSize);
        Assert.Equal(59.94, restored.ExportFps); Assert.False(restored.Snap);
    }

    [Fact]
    // 설치 루트는 읽기만 허용하고 설정 루트의 폴더 생성 권한으로 사용자 전용 저장이 가능한지 확인한다.
    public async Task RestrictedInstallRoot_AllowsOnlyPerUserSettingsWrites()
    {
        var installation = new DirectoryInfo(Path.Combine(_root, "제한된 설치"));
        installation.Create();
        var user = WindowsIdentity.GetCurrent().User!;
        var original = installation.GetAccessControl(AccessControlSections.Access);
        var rootAcl = new DirectorySecurity();
        rootAcl.SetAccessRuleProtection(true, false);
        rootAcl.AddAccessRule(new(user, FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        rootAcl.AddAccessRule(new(user, FileSystemRights.ChangePermissions, AccessControlType.Allow));
        var config = new DirectoryInfo(Path.Combine(installation.FullName, "Config"));
        config.Create();
        var configOriginal = config.GetAccessControl(AccessControlSections.Access);
        var configAcl = new DirectorySecurity();
        configAcl.SetAccessRuleProtection(true, false);
        configAcl.AddAccessRule(new(user, FileSystemRights.ReadAndExecute | FileSystemRights.CreateDirectories | FileSystemRights.ChangePermissions, AccessControlType.Allow));
        configAcl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.CreatorOwnerSid, null), FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly, AccessControlType.Allow));
        try
        {
            installation.SetAccessControl(rootAcl);
            config.SetAccessControl(configAcl);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => File.WriteAllTextAsync(Path.Combine(installation.FullName, "실행파일.dll"), "금지"));
            var provider = new SettingsPathProvider(installation.FullName);
            provider.EnsureWritable();
            var store = new JsonSettingsStore(provider.FilePath("settings.json"));
            await store.SaveAsync(new() { RecordingFrameRate = 48 });
            await store.SaveAsync(new() { RecordingFrameRate = 60 });
            Assert.Equal(60, (await store.LoadAsync()).RecordingFrameRate);
            Assert.True(File.Exists(provider.FilePath("settings.json") + ".bak"));
        }
        finally
        {
            original.AddAccessRule(new(user, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            configOriginal.AddAccessRule(new(user, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            installation.SetAccessControl(original);
            config.SetAccessControl(configOriginal);
        }
    }

    // 이 검사에서 만든 임시 루트만 정리한다.
    public void Dispose() => Directory.Delete(_root, true);
}
