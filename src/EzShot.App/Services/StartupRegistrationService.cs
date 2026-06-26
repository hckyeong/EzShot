using System.Diagnostics;
using Microsoft.Win32;

namespace EzShot.App.Services;

public sealed class StartupRegistrationService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "EzShot";

    public bool IsRegistered()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(AppValueName) is string value
            && IsCurrentExecutableCommand(value);
    }

    public void SetRegistered(bool isRegistered)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);

        if (key is null)
        {
            throw new InvalidOperationException("Windows 시작프로그램 레지스트리 키를 열 수 없습니다.");
        }

        if (isRegistered)
        {
            key.SetValue(AppValueName, BuildStartupCommand(), RegistryValueKind.String);
            return;
        }

        key.DeleteValue(AppValueName, throwOnMissingValue: false);
    }

    private static string BuildStartupCommand()
    {
        var executablePath = Environment.ProcessPath
            ?? Process.GetCurrentProcess().MainModule?.FileName;

        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new InvalidOperationException("EzShot 실행 파일 경로를 확인할 수 없습니다.");
        }

        return $"\"{executablePath}\"";
    }

    private static bool IsCurrentExecutableCommand(string command)
    {
        var executablePath = Environment.ProcessPath
            ?? Process.GetCurrentProcess().MainModule?.FileName;

        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        return string.Equals(
            command.Trim().Trim('"'),
            executablePath,
            StringComparison.OrdinalIgnoreCase);
    }
}
