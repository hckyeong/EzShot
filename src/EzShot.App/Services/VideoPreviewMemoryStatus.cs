using System.Runtime.InteropServices;

namespace EzShot.App.Services;

internal readonly record struct VideoPreviewMemoryStatus(long TotalPhysicalBytes, long AvailablePhysicalBytes,
    long AvailableCommitBytes, bool Available = true)
{
    // 운영체제의 실제 물리 메모리와 커밋 여유를 읽고 실패 상태를 명시합니다.
    public static VideoPreviewMemoryStatus Read()
    {
        if (!OperatingSystem.IsWindows()) return new(0, 0, 0, false);
        var value = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref value)) return new(0, 0, 0, false);
        return new((long)Math.Min(value.TotalPhysical, (ulong)long.MaxValue),
            (long)Math.Min(value.AvailablePhysical, (ulong)long.MaxValue),
            (long)Math.Min(value.AvailablePageFile, (ulong)long.MaxValue));
    }

    // Windows가 제공하는 메모리 상태 구조체를 채웁니다.
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus value);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile;
        public ulong TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }
}

internal sealed record VideoPreviewMemoryState(int Percent, long TotalPhysicalBytes, long LimitBytes,
    long UsedBytes, bool IsReducing, bool Available, bool UnderPressure);
