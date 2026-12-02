using System.Security.AccessControl;
using System.Security.Principal;

namespace EzShot.Infrastructure.Settings;

public sealed class SettingsPathProvider
{
    public string Root { get; }

    // 실행 파일 위치를 기준으로 현재 Windows 계정의 설정 경로를 구성한다.
    public SettingsPathProvider(string installationDirectory)
    {
        var sid = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("Windows 사용자 식별자를 확인할 수 없습니다.");
        Root = Path.Combine(Path.GetFullPath(installationDirectory), "Config", sid.Value);
    }

    // 설정 폴더의 소유자·재분석 지점과 쓰기 권한을 확인하고 사용자 전용 접근권한을 부여한다.
    public void EnsureWritable()
    {
        var user = WindowsIdentity.GetCurrent().User!;
        var parent = new DirectoryInfo(Path.GetDirectoryName(Root)!);
        if (!parent.Exists) parent.Create();
        if ((parent.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("설정 폴더는 연결 경로를 사용할 수 없습니다.");
        var directory = new DirectoryInfo(Root);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(user);
        foreach (var sid in new[] { user, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (!directory.Exists) directory.Create(security);
        directory.Refresh();
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0 || !user.Equals(directory.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
            throw new UnauthorizedAccessException($"현재 사용자 소유의 설정 폴더가 아닙니다: {Root}");
        directory.SetAccessControl(security);
        using var probe = new FileStream(Path.Combine(Root, Guid.NewGuid().ToString("N") + ".tmp"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    // 지원하는 설정 파일 이름만 사용자 전용 루트에 결합한다.
    public string FilePath(string name)
    {
        if (Path.GetFileName(name) != name) throw new ArgumentException("설정 이름에 경로를 넣을 수 없습니다.", nameof(name));
        return Path.Combine(Root, name);
    }

    // 새 설정이 없을 때만 검증·재읽기를 거쳐 기존 설정을 복사하고 원본은 보존한다.
    public async Task MigrateAsync<T>(string name, string legacyDirectory) where T : class, new()
    {
        var destination = FilePath(name);
        var source = Path.Combine(legacyDirectory, name);
        if (File.Exists(destination) || File.Exists(destination + ".bak") || !File.Exists(source)) return;
        var value = await new AtomicJsonStore<T>(source).LoadExistingAsync();
        if (value is null) return;
        var store = new AtomicJsonStore<T>(destination);
        await store.SaveAsync(value);
        _ = await store.LoadAsync();
    }
}
