using EzShot.Core.Recording;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegRecordingDiagnosticsStoreTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(
        Path.GetTempPath(),
        "EzShot.Tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ReadAsync_Returns_Empty_List_When_File_Does_Not_Exist()
    {
        var path = Path.Combine(_testDirectory, "recording-diagnostics.json");
        var store = new FfmpegRecordingDiagnosticsStore(path);

        var entries = await store.ReadAsync();

        Assert.Empty(entries);
    }

    [Fact]
    public async Task AddAsync_Keeps_Only_Last_Ten_Entries_And_Truncates_Stderr_Tail()
    {
        var path = Path.Combine(_testDirectory, "recording-diagnostics.json");
        var store = new FfmpegRecordingDiagnosticsStore(path);
        var baseTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var longStderr = new string('x', 5000);

        for (var index = 0; index < 12; index++)
        {
            await store.AddAsync(new FfmpegRecordingDiagnostics(
                baseTime.AddSeconds(index),
                RecordingQualityProfile.Game,
                RealtimeRecordingEncoderKind.NvidiaH264,
                RealtimeRecordingRateControlMode.PeakConstrainedVbr,
                FrameRate: 60,
                VideoBitrateBitsPerSecond: 36_000_000,
                MaxVideoBitrateBitsPerSecond: 120_000_000,
                Width: 1920,
                Height: 1080,
                ExitCode: -22,
                StderrTail: longStderr));
        }

        var entries = await store.ReadAsync();

        Assert.Equal(10, entries.Count);
        Assert.All(entries, entry => Assert.True(entry.StderrTail.Length <= 2000));
        Assert.Equal(baseTime.AddSeconds(2), entries[0].CreatedAtUtc);
        Assert.Equal(baseTime.AddSeconds(11), entries[entries.Count - 1].CreatedAtUtc);
    }

    [Fact]
    public async Task AddAsync_Masks_Local_User_Paths_In_Stderr_Tail()
    {
        var path = Path.Combine(_testDirectory, "recording-diagnostics.json");
        var store = new FfmpegRecordingDiagnosticsStore(path);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var tempPath = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        await store.AddAsync(new FfmpegRecordingDiagnostics(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            RecordingQualityProfile.Game,
            RealtimeRecordingEncoderKind.NvidiaH264,
            RealtimeRecordingRateControlMode.PeakConstrainedVbr,
            FrameRate: 60,
            VideoBitrateBitsPerSecond: 36_000_000,
            MaxVideoBitrateBitsPerSecond: 120_000_000,
            Width: 1920,
            Height: 1080,
            ExitCode: -22,
            StderrTail: $"open {userProfile}\\Videos\\capture.mkv failed; temp {tempPath}\\EzShot\\Recordings"));

        var entry = Assert.Single(await store.ReadAsync());

        Assert.DoesNotContain(userProfile, entry.StderrTail, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(tempPath, entry.StderrTail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<USERPROFILE>", entry.StderrTail);
        Assert.Contains("<TEMP>", entry.StderrTail);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }
}
