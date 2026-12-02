using System.Globalization;
using System.Text.Json;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Tests.Reference;
using EzShot.Infrastructure.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativePreviewDiskCacheTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("EzShot-preview-disk-cache-").FullName;

    // Unicode 경로·정확한 파일 시각·문화권 음수 부호·배속 왕복 표현을 지문에 유지합니다.
    [Fact]
    public void KeysMatchLegacyFileFingerprintsAndClipOrder()
    {
        var first = Asset("영상-한글-🎞.mp4") with
        {
            AudioKind = VideoAudioKind.Sidecar,
            AudioPath = Write(_root, "음성-한글.wav"),
            AudioOffset = TimeSpan.FromTicks(-1234567)
        };
        var second = Asset("다음 영상.mp4") with { AudioKind = VideoAudioKind.Embedded };
        var assets = new Dictionary<Guid, VideoAsset> { [first.Id] = first, [second.Id] = second };
        VideoTimelineClip[] clips =
        [
            new(Guid.NewGuid(), first.Id, TimeSpan.FromTicks(1), first.Duration, PlaybackSpeed: Math.BitIncrement(1d)),
            new(Guid.NewGuid(), second.Id, TimeSpan.FromTicks(2), second.Duration, Start: first.Duration, PlaybackSpeed: Math.BitDecrement(.75d))
        ];
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion,
            new(640, 360, PlaybackSpeed: Math.BitDecrement(1d)), clips, TimeSpan.Zero, 80);
        var oldCulture = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "음수";
        CultureInfo.CurrentCulture = culture;
        try
        {
            Assert.Equal(LegacyPreviewCacheKeys.Preview(first), VideoTimelineMediaService.BuildPreviewKey(first));
            Assert.Equal(LegacyPreviewCacheKeys.Preview(second), VideoTimelineMediaService.BuildPreviewKey(second));
            Assert.Equal(LegacyPreviewCacheKeys.Audio(project, assets, clips), VideoTimelineMediaService.BuildCompositionAudioKey(project, assets, clips));
            var reversed = Enumerable.Reverse(clips).ToArray();
            Assert.Equal(LegacyPreviewCacheKeys.Audio(project, assets, reversed), VideoTimelineMediaService.BuildCompositionAudioKey(project, assets, reversed));
            Assert.NotEqual(VideoTimelineMediaService.BuildCompositionAudioKey(project, assets, clips), VideoTimelineMediaService.BuildCompositionAudioKey(project, assets, reversed));
        }
        finally { CultureInfo.CurrentCulture = oldCulture; }
    }

    // 실제 제품 경로가 이전 프록시 파일을 재사용하고 읽은 캐시의 수정 시각을 갱신합니다.
    [Fact]
    public async Task ExistingLegacyProxyIsReusedAndTouched()
    {
        var cacheRoot = Directory.CreateDirectory(Path.Combine(_root, "캐시")).FullName;
        var asset = Asset("원본.mp4");
        var target = Write(cacheRoot, LegacyPreviewCacheKeys.DiskPreview(asset) + ".mp4");
        var before = File.GetLastWriteTimeUtc(target);
        var service = new VideoTimelineMediaService(cacheRoot);
        Assert.Equal(target, await service.EnsurePreviewAsync(asset));
        Assert.True(File.GetLastWriteTimeUtc(target) > before);
    }

    // 각각의 누락 파일은 기존 메시지와 원래 경로가 있는 파일 없음 예외를 반환합니다.
    [Fact]
    public void MissingVideoAndSidecarRetainTheirFileNames()
    {
        var asset = Asset("존재하는 영상.mp4") with
        {
            AudioKind = VideoAudioKind.Sidecar,
            AudioPath = Path.Combine(_root, "누락된 음성.wav")
        };
        var audio = Assert.Throws<FileNotFoundException>(() => VideoTimelineMediaService.BuildPreviewKey(asset));
        Assert.Equal(asset.AudioPath, audio.FileName);
        File.Delete(asset.VideoPath);
        var video = Assert.Throws<FileNotFoundException>(() => VideoTimelineMediaService.BuildPreviewKey(asset));
        Assert.Equal(asset.VideoPath, video.FileName);
    }

    // 같은 원본의 사용권을 독립적으로 차감하고 상한을 넘는 최신 항목도 유지합니다.
    [Fact]
    public void LeaseReleasePreservesOtherHoldersAndLatestFile()
    {
        var oldest = Write(_root, new string('a', 64) + ".WAV");
        var latest = Write(_root, new string('b', 64) + ".Mp4");
        File.SetLastWriteTimeUtc(latest, File.GetLastWriteTimeUtc(oldest).AddHours(1));
        var nested = Directory.CreateDirectory(Path.Combine(_root, "하위")).FullName;
        var nestedFile = Write(nested, new string('c', 64) + ".mp4");
        var other = Write(_root, new string('D', 64) + ".mp4");
        using var cache = new NativePreviewDiskCache(_root);
        using var first = cache.Acquire(oldest);
        using var second = cache.Acquire(oldest);
        first.Dispose();
        first.Dispose();
        cache.Trim("", 0);
        Assert.True(File.Exists(oldest));
        second.Dispose();
        cache.Trim("", 0);
        Assert.False(File.Exists(oldest));
        Assert.True(File.Exists(latest));
        Assert.True(File.Exists(nestedFile));
        Assert.True(File.Exists(other));
        using var surviving = cache.Acquire(latest);
        cache.Dispose();
        surviving.Dispose();
        Assert.True(File.Exists(latest));
    }

    // 캐시의 루트와 개별 완성 파일이 연결 지점이면 외부 파일을 삭제하지 않습니다.
    [Fact]
    public void TrimSkipsReparseRootAndEntries()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root, "외부")).FullName;
        var external = Write(source, new string('a', 64) + ".mp4");
        var linkRoot = Path.Combine(_root, "캐시 연결");
        Directory.CreateSymbolicLink(linkRoot, source);
        try
        {
            using var throughLink = new NativePreviewDiskCache(linkRoot);
            throughLink.Trim(Path.Combine(_root, "다른 파일"), -1);
            Assert.True(File.Exists(external));
        }
        finally { Directory.Delete(linkRoot); }

        var cacheRoot = Directory.CreateDirectory(Path.Combine(_root, "캐시")).FullName;
        var linkFile = Path.Combine(cacheRoot, new string('b', 64) + ".wav");
        File.CreateSymbolicLink(linkFile, external);
        try
        {
            var removable = Write(cacheRoot, new string('c', 64) + ".mp4");
            using var cache = new NativePreviewDiskCache(cacheRoot);
            cache.Trim(Path.Combine(_root, "다른 파일"), -1);
            Assert.True(File.Exists(linkFile));
            Assert.True(File.Exists(external));
            Assert.False(File.Exists(removable));
        }
        finally { File.Delete(linkFile); }
    }

    // 기존 1024구간 JSON을 읽어 같은 경계로 축소하고 손상된 캐시는 재생성합니다.
    [Fact]
    public async Task LegacyWaveformIsReusedAndCorruptedWaveformIsReplaced()
    {
        var asset = Asset("무음.mp4");
        var cacheRoot = Directory.CreateDirectory(Path.Combine(_root, "캐시")).FullName;
        var target = Path.Combine(cacheRoot, LegacyPreviewCacheKeys.Preview(asset) + ".waveform.json");
        var peaks = new float[1024];
        (peaks[0], peaks[341], peaks[342], peaks[683], peaks[1023]) = (.125f, .25f, .5f, .75f, 1f);
        var original = JsonSerializer.SerializeToUtf8Bytes(peaks);
        await File.WriteAllBytesAsync(target, original);
        var service = new VideoTimelineMediaService(cacheRoot);
        Assert.Equal(new[] { .25f, .5f, 1f }, await service.GetWaveformAsync(asset, 3));
        Assert.Equal(original, await File.ReadAllBytesAsync(target));

        await File.WriteAllTextAsync(target, "[0,0,]");
        Assert.Equal(new[] { 0f, 0f, 0f }, await service.GetWaveformAsync(asset, 3));
        var replaced = JsonSerializer.Deserialize<float[]>(await File.ReadAllBytesAsync(target))!;
        Assert.Equal(1024, replaced.Length);
        Assert.All(replaced, peak => Assert.Equal(0f, peak));
        Assert.Single(Directory.GetFiles(cacheRoot));
    }

    // 실제 여유 공간보다 큰 요청은 기존 오류를 반환하고 미완성 출력을 남기지 않습니다.
    [Fact]
    public void InsufficientSpaceUsesExistingErrorAndLeavesNoPendingFile()
    {
        using var cache = new NativePreviewDiskCache(_root);
        var error = Assert.Throws<IOException>(() => cache.Begin(NativePreviewCacheKind.Preview, new string('a', 64), TimeSpan.MaxValue.TotalSeconds));
        Assert.Contains("미리보기 파일을 만들 디스크 공간이 부족합니다.", error.Message);
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    // 렌더링 중 원본이 바뀐 대표 이미지는 게시하지 않고 같은 서비스에서 재시도할 수 있습니다.
    [Fact]
    public async Task ThumbnailSourceChangeDoesNotPublishAndAllowsRetry()
    {
        var asset = Asset("변경 대상.mp4");
        var cacheRoot = Path.Combine(_root, "캐시");
        var calls = 0;
        var service = new VideoTimelineMediaService(null, cacheRoot, null, thumbnailRenderer: async (source, pending, token) =>
        {
            await File.WriteAllTextAsync(pending, "대표 이미지", token);
            if (++calls == 1) await File.AppendAllTextAsync(source.VideoPath, "원본 수정", token);
        });
        await Assert.ThrowsAsync<IOException>(() => service.EnsureThumbnailAsync(asset));
        Assert.Empty(Directory.GetFileSystemEntries(cacheRoot));
        var target = await service.EnsureThumbnailAsync(asset);
        Assert.Equal(Path.Combine(cacheRoot, LegacyPreviewCacheKeys.Preview(asset) + ".thumbnail.png"), target);
        Assert.Equal(new[] { target }, Directory.GetFiles(cacheRoot));
    }

    // 속성이 매번 같은 작은 원본을 준비합니다.
    private VideoAsset Asset(string name) => new()
    {
        Name = name, VideoPath = Write(_root, name), Duration = TimeSpan.FromTicks(30_000_001),
        Width = 640, Height = 360, FrameRateNumerator = 30_000, FrameRateDenominator = 1_001
    };

    // 실제 Windows 파일 시각의 100나노초 단위까지 지문 비교에 포함합니다.
    private static string Write(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, "검사 파일");
        File.SetLastWriteTimeUtc(path, new DateTime(638900000000000123, DateTimeKind.Utc));
        return path;
    }

    // 검사에서 발급한 전용 임시 폴더를 정리합니다.
    public void Dispose() => Directory.Delete(_root, true);
}
