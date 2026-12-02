namespace EzShot.DesktopHost;

internal static class Program
{
    // 표준 출력은 바이너리 프로토콜로 예약하고 Windows 표준 오류는 UTF-8로 기록합니다.
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        uint? owner = null;
        var directory = args switch
        {
            ["--app-dir", var app] => app,
            ["--app-dir", var app, "--owner-pid", var number] when uint.TryParse(number, out var pid) && pid != 0
                => SelectOwner(app, pid, out owner),
            _ => null
        };
        if (directory is null || !Path.IsPathFullyQualified(directory))
        {
            Console.Error.WriteLine("EzShot 호스트의 실행 폴더가 올바르지 않습니다.");
            return 2;
        }

        try
        {
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            Console.SetOut(Console.Error);
            DesktopBackend.InitializePlatform();
            using var backend = new DesktopBackend(directory, owner);
            await HostProtocol.RunAsync(input, output, backend).ConfigureAwait(false);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"EzShot 호스트 오류: {error.Message}");
            return 1;
        }
    }
    // 고정된 실행 인수에서만 Tauri 소유 프로세스 번호를 받습니다.
    private static string SelectOwner(string directory, uint processId, out uint? owner)
    {
        owner = processId;
        return directory;
    }
}
