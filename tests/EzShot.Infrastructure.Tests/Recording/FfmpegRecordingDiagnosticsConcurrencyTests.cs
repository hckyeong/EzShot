using EzShot.Core.Recording;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class FfmpegRecordingDiagnosticsConcurrencyTests
{
    [Fact]
    // 같은 경로의 여러 저장소가 동시에 기록해도 최근 열 건과 JSON 형식을 보존합니다.
    public async Task AddAsync_Serializes_Multiple_Stores_For_The_Same_Path()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EzShot.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "diagnostics.json");
        try
        {
            var time = DateTimeOffset.UtcNow;
            await Task.WhenAll(Enumerable.Range(0, 25).Select(index =>
                new FfmpegRecordingDiagnosticsStore(path).AddAsync(new FfmpegRecordingDiagnostics(
                    time.AddSeconds(index), RecordingQualityProfile.Standard,
                    RealtimeRecordingEncoderKind.MediaFoundationH264, RealtimeRecordingRateControlMode.ConstantBitrate,
                    30, 8_000_000, 8_000_000, 640, 480, index, "진단 오류")
                {
                    Stage = "Startup", Container = "mkv", UseHardwareEncoding = false
                })));
            var entries = await new FfmpegRecordingDiagnosticsStore(path).ReadAsync();
            Assert.Equal(Enumerable.Range(15, 10), entries.Select(entry => entry.ExitCode));
            Assert.All(entries, entry => Assert.False(entry.UseHardwareEncoding));
        }
        finally
        {
            if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
        }
    }
}
