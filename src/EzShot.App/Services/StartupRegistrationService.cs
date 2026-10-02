using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace EzShot.App.Services;

public sealed class StartupRegistrationService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "EzShot";
    private readonly Func<string?> _readCommand;
    private readonly Action<string?> _writeCommand;
    private readonly Func<string> _executablePath;

    // 현재 사용자 레지스트리와 현재 실행 파일을 등록 대상으로 사용합니다.
    [SupportedOSPlatform("windows")]
    public StartupRegistrationService() : this(ReadRegistryCommand, WriteRegistryCommand, GetExecutablePath)
    {
    }

    // 저장소와 실행 경로를 분리하여 등록 실패와 복원 동작을 검증할 수 있게 합니다.
    internal StartupRegistrationService(Func<string?> readCommand, Action<string?> writeCommand, Func<string> executablePath)
    {
        _readCommand = readCommand;
        _writeCommand = writeCommand;
        _executablePath = executablePath;
    }

    // 등록 여부는 저장된 설정 대신 현재 실행 파일과 실제 등록 명령을 비교합니다.
    public bool IsRegistered()
    {
        return _readCommand() is string command
            && string.Equals(command.Trim().Trim('"'), _executablePath(), StringComparison.OrdinalIgnoreCase);
    }

    // 켤 때 현재 경로를 새로 기록하고 끌 때 삭제한 뒤 결과를 다시 읽어 확인합니다.
    public void SetRegistered(bool isRegistered)
    {
        WriteAndVerify(isRegistered ? $"\"{_executablePath()}\"" : null);
    }

    // 등록 검증 후 설정을 저장하며 실패하면 변경 전 등록 명령을 복원합니다.
    public async Task SetRegisteredAsync(bool isRegistered, Func<Task> saveSettings)
    {
        ArgumentNullException.ThrowIfNull(saveSettings);
        var previousCommand = _readCommand();
        try
        {
            SetRegistered(isRegistered);
            await saveSettings();
        }
        catch (Exception failure)
        {
            try
            {
                WriteAndVerify(previousCommand);
            }
            catch (Exception restoreFailure)
            {
                throw new InvalidOperationException(
                    $"시작프로그램 변경과 이전 등록 복원에 실패했습니다. {failure.Message} / {restoreFailure.Message}",
                    new AggregateException(failure, restoreFailure));
            }

            throw;
        }
    }

    // 기록한 명령과 다시 읽은 명령이 다르면 성공으로 처리하지 않습니다.
    private void WriteAndVerify(string? command)
    {
        _writeCommand(command);
        if (!string.Equals(_readCommand(), command, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(command is null
                ? "Windows 시작프로그램 항목이 삭제되지 않았습니다."
                : "Windows 시작프로그램에 현재 실행 파일 경로가 반영되지 않았습니다.");
        }
    }

    // 앱 자신이 접근하는 사용자 레지스트리에서 등록 명령을 읽습니다.
    [SupportedOSPlatform("windows")]
    private static string? ReadRegistryCommand()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        var value = key?.GetValue(AppValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null)
        {
            return null;
        }

        if (value is not string command || key!.GetValueKind(AppValueName) != RegistryValueKind.String)
        {
            throw new InvalidOperationException("EzShot 시작프로그램 등록값의 형식이 올바르지 않습니다.");
        }

        return command;
    }

    // 등록 또는 삭제를 마친 핸들은 닫아서 별도 읽기로 결과를 확인하게 합니다.
    [SupportedOSPlatform("windows")]
    private static void WriteRegistryCommand(string? command)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);

        if (key is null)
        {
            throw new InvalidOperationException("Windows 시작프로그램 레지스트리 키를 열 수 없습니다.");
        }

        if (command is not null)
        {
            key.SetValue(AppValueName, command, RegistryValueKind.String);
            return;
        }

        key.DeleteValue(AppValueName, throwOnMissingValue: false);
    }

    // 시작 시점에 실행 가능한 현재 프로세스의 절대 경로를 반환합니다.
    private static string GetExecutablePath()
    {
        var executablePath = Environment.ProcessPath
            ?? Process.GetCurrentProcess().MainModule?.FileName;

        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new InvalidOperationException("EzShot 실행 파일 경로를 확인할 수 없습니다.");
        }

        return Path.GetFullPath(executablePath);
    }
}
