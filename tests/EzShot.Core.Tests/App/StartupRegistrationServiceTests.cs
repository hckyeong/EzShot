using EzShot.App.Services;

namespace EzShot.Core.Tests.App;

public sealed class StartupRegistrationServiceTests
{
    // 끄기로 이전 경로를 삭제하고 다음 켜기에서 변경된 실행 경로를 새로 계산합니다.
    [Fact]
    public void ToggleOffThenOn_ReplacesOldPathWithCurrentExecutable()
    {
        string? command = "\"C:\\old\\EzShot.App.exe\"";
        var path = @"C:\old\EzShot.App.exe";
        var service = new StartupRegistrationService(() => command, value => command = value, () => path);
        service.SetRegistered(false);
        Assert.Null(command);
        path = @"C:\Program Files\EzShot\EzShot.App.exe";
        service.SetRegistered(true);
        Assert.Equal($"\"{path}\"", command);
        Assert.True(new StartupRegistrationService(() => command, _ => { }, () => path).IsRegistered());
    }

    // 오래된 실행 경로는 현재 실행 파일의 정상 등록으로 취급하지 않습니다.
    [Fact]
    public void IsRegistered_RejectsOldPath()
    {
        var service = new StartupRegistrationService(() => "\"C:\\old\\EzShot.App.exe\"", _ => { },
            () => @"C:\Program Files\EzShot\EzShot.App.exe");
        Assert.False(service.IsRegistered());
    }

    // 설정 저장 콜백은 등록된 명령을 다시 읽어 확인한 다음에만 실행합니다.
    [Fact]
    public async Task SetRegisteredAsync_VerifiesBeforeSavingSettings()
    {
        string? command = null;
        var readCount = 0;
        var service = new StartupRegistrationService(() => { readCount++; return command; },
            value => command = value, () => @"C:\EzShot.App.exe");
        await service.SetRegisteredAsync(true, () =>
        {
            Assert.Equal("\"C:\\EzShot.App.exe\"", command);
            Assert.True(readCount >= 2);
            return Task.CompletedTask;
        });
    }

    // 쓰기 호출이 조용히 무시되면 설정을 저장하지 않고 오류로 처리합니다.
    [Fact]
    public async Task SetRegisteredAsync_RejectsUnchangedRegistration()
    {
        const string oldCommand = "\"C:\\old\\EzShot.App.exe\"";
        var saved = false;
        var service = new StartupRegistrationService(() => oldCommand, _ => { }, () => @"C:\EzShot.App.exe");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetRegisteredAsync(true, () =>
        {
            saved = true;
            return Task.CompletedTask;
        }));
        Assert.False(saved);
    }

    // 삭제 후에도 항목이 남아 있으면 해제 성공으로 표시하지 않습니다.
    [Fact]
    public void SetRegistered_RejectsUnchangedDeletion()
    {
        var service = new StartupRegistrationService(() => "\"C:\\EzShot.App.exe\"", _ => { }, () => @"C:\EzShot.App.exe");
        var error = Assert.Throws<InvalidOperationException>(() => service.SetRegistered(false));
        Assert.Contains("삭제되지 않았습니다", error.Message);
    }

    // 설정 파일 저장 실패 시 기존 경로 또는 미등록 상태를 정확히 복원합니다.
    [Theory]
    [InlineData(null, true)]
    [InlineData("\"C:\\old\\EzShot.App.exe\"", true)]
    [InlineData("\"C:\\EzShot.App.exe\"", false)]
    public async Task SetRegisteredAsync_RestoresRegistrationWhenSettingsSaveFails(string? previousCommand, bool enabled)
    {
        string? command = previousCommand;
        var service = new StartupRegistrationService(() => command, value => command = value, () => @"C:\EzShot.App.exe");
        await Assert.ThrowsAsync<IOException>(() => service.SetRegisteredAsync(enabled,
            () => Task.FromException(new IOException("설정 저장 실패"))));
        Assert.Equal(previousCommand, command);
    }

    // 이전 등록 복원마저 실패하면 두 실패를 모두 전달합니다.
    [Fact]
    public async Task SetRegisteredAsync_ReportsRollbackFailure()
    {
        string? command = null;
        var service = new StartupRegistrationService(() => command, value =>
        {
            if (value is null) throw new UnauthorizedAccessException("복원 실패");
            command = value;
        }, () => @"C:\EzShot.App.exe");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetRegisteredAsync(true,
            () => Task.FromException(new IOException("설정 저장 실패"))));
        Assert.Contains("설정 저장 실패", error.Message);
        Assert.Contains("복원 실패", error.Message);
    }
}
