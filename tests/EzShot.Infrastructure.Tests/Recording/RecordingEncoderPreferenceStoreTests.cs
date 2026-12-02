using EzShot.Core.Recording;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class RecordingEncoderPreferenceStoreTests
{
    // 미래 버전은 인코더 후보로 사용하지 않고 새 성공값으로 덮어쓰지도 않는다.
    [Fact]
    public async Task FuturePreference_IsPreservedOnSave()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        const string content = "{\"schema\":2,\"encoder\":\"AmdH264\",\"savedAtUtc\":\"2026-10-02T00:00:00Z\"}";
        try
        {
            await File.WriteAllTextAsync(path, content);
            var store = new RecordingEncoderPreferenceStore(path);
            Assert.Null(await store.LoadAsync());
            await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(RealtimeRecordingEncoderKind.NvidiaH264));
            Assert.Equal(content, await File.ReadAllTextAsync(path));
        }
        finally { File.Delete(path); }
    }
    // 저장소를 새로 만들어도 성공 후보가 보존됩니다.
    [Fact]
    public async Task Save_Load_PreservesEncoder()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            await new RecordingEncoderPreferenceStore(path).SaveAsync(RealtimeRecordingEncoderKind.AmdH264);
            Assert.Equal(RealtimeRecordingEncoderKind.AmdH264, await new RecordingEncoderPreferenceStore(path).LoadAsync());
        }
        finally { File.Delete(path); }
    }

    // 손상·알 수 없는 이름·숫자 열거값은 모두 무시합니다.
    [Theory]
    [InlineData("깨진 내용")]
    [InlineData("{\"schema\":1,\"encoder\":\"999\",\"savedAtUtc\":\"2026-10-02T00:00:00Z\"}")]
    [InlineData("{\"schema\":2,\"encoder\":\"AmdH264\",\"savedAtUtc\":\"2026-10-02T00:00:00Z\"}")]
    public async Task Load_IgnoresInvalidData(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            await File.WriteAllTextAsync(path, content);
            Assert.Null(await new RecordingEncoderPreferenceStore(path).LoadAsync());
        }
        finally { File.Delete(path); }
    }

    // 쓰기 실패를 조정기가 기록할 수 있도록 예외를 전달합니다.
    [Fact]
    public async Task Save_ReportsWriteFailure()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            await File.WriteAllTextAsync(path, "파일");
            await Assert.ThrowsAnyAsync<IOException>(() => new RecordingEncoderPreferenceStore(Path.Combine(path, "blocked.json"))
                .SaveAsync(RealtimeRecordingEncoderKind.NvidiaH264));
        }
        finally { File.Delete(path); }
    }
}
