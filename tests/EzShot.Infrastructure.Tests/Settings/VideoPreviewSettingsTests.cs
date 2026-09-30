using EzShot.Core.Settings;
using EzShot.Infrastructure.Settings;

namespace EzShot.Infrastructure.Tests.Settings;

public sealed class VideoPreviewSettingsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "EzShot.Tests", Guid.NewGuid().ToString("N"));

    // 지원 화질은 저장 후 그대로 복원하고 다른 보기 설정을 바꾸지 않습니다.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public async Task PreviewQualityRoundTrips(int divisor)
    {
        var store = new JsonSettingsStore(Path.Combine(_directory, "settings.json"));
        var settings = new AppSettings { VideoPreviewDivisor = divisor, IncludeSystemAudio = true };
        await store.SaveAsync(settings);
        Assert.Equal(settings, await store.LoadAsync());
    }

    // 예전 설정과 지원하지 않는 값은 기본 1/2 화질로 정규화합니다.
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"VideoPreviewDivisor\":0}")]
    [InlineData("{\"VideoPreviewDivisor\":3}")]
    [InlineData("{\"VideoPreviewDivisor\":-1}")]
    public async Task MissingOrInvalidQualityUsesDefault(string json)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "settings.json");
        await File.WriteAllTextAsync(path, json);
        Assert.Equal(2, (await new JsonSettingsStore(path).LoadAsync()).VideoPreviewDivisor);
    }

    // 비율 경계값과 기본값은 저장 후 정확히 복원하며 다른 설정을 유지합니다.
    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(100)]
    public async Task RamPercentRoundTrips(int percent)
    {
        var store = new JsonSettingsStore(Path.Combine(_directory, "settings.json"));
        var settings = new AppSettings { VideoPreviewRamPercent = percent, VideoPreviewDivisor = 4, IncludeSystemAudio = true };
        await store.SaveAsync(settings);
        Assert.Equal(settings, await store.LoadAsync());
    }

    // 예전 파일과 범위를 벗어난 비율은 기본 20퍼센트로 읽습니다.
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"VideoPreviewRamPercent\":0}")]
    [InlineData("{\"VideoPreviewRamPercent\":-1}")]
    [InlineData("{\"VideoPreviewRamPercent\":101}")]
    public async Task MissingOrInvalidRamPercentUsesDefault(string json)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "settings.json");
        await File.WriteAllTextAsync(path, json);
        Assert.Equal(20, (await new JsonSettingsStore(path).LoadAsync()).VideoPreviewRamPercent);
    }

    // 잘못된 비율을 저장할 때도 유효한 기본값으로 정규화합니다.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    public async Task SavingInvalidRamPercentUsesDefault(int percent)
    {
        var store = new JsonSettingsStore(Path.Combine(_directory, "settings.json"));
        await store.SaveAsync(new AppSettings { VideoPreviewRamPercent = percent });
        Assert.Equal(20, (await store.LoadAsync()).VideoPreviewRamPercent);
    }

    // 미리보기 FPS는 녹화 FPS와 별개로 저장하고 직접 입력값도 복원합니다.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(37)]
    [InlineData(120)]
    public async Task FrameRateLimitRoundTrips(int limit)
    {
        var store = new JsonSettingsStore(Path.Combine(_directory, "settings.json"));
        var settings = new AppSettings { VideoPreviewFrameRateLimit = limit, RecordingFrameRate = 60, VideoPreviewDivisor = 1 };
        await store.SaveAsync(settings);
        Assert.Equal(settings, await store.LoadAsync());
    }

    // 예전 파일과 범위를 벗어난 FPS는 원본 프레임률 모드로 읽습니다.
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"VideoPreviewFrameRateLimit\":-1}")]
    [InlineData("{\"VideoPreviewFrameRateLimit\":121}")]
    public async Task MissingOrInvalidFrameRateUsesNative(string json)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "settings.json");
        await File.WriteAllTextAsync(path, json);
        Assert.Equal(0, (await new JsonSettingsStore(path).LoadAsync()).VideoPreviewFrameRateLimit);
    }

    // 이 검사에서 생성한 임시 설정 폴더만 정리합니다.
    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }
}
