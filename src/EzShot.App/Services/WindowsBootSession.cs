using System.Diagnostics.Eventing.Reader;

namespace EzShot.App.Services;

internal static class WindowsBootSession
{
    // 일반 부팅과 빠른 시작 기록을 읽되 절전·최대 절전 복귀와 로그오프는 새 세션으로 보지 않는다.
    internal static string ReadIdentity()
    {
        const string query = "*[System[Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27] and EventData[Data[@Name='BootType']=0 or Data[@Name='BootType']=1]]";
        using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, query) { ReverseDirection = true });
        using var record = reader.ReadEvent(TimeSpan.FromSeconds(5));
        if (record?.RecordId is not long id || record.TimeCreated is not DateTime created)
            throw new InvalidOperationException("Windows 시작 기록을 찾을 수 없어 이전 작업의 정리 시점을 확인할 수 없습니다.");
        return FormattableString.Invariant($"kernel-boot:{id}:{created.ToUniversalTime():O}");
    }
}
