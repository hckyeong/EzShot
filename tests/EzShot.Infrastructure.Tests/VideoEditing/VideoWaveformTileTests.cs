using System.Text;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class VideoWaveformTileTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "EzShot-wave-tiles-" + Guid.NewGuid().ToString("N"));

    // 검사 전용 폴더를 만들어 다른 작업의 캐시와 격리합니다.
    public VideoWaveformTileTests() => Directory.CreateDirectory(_folder);

    // 네 시간 뒤의 짧은 가시 구간은 전체 원본 대신 한 타일만 분석하고 중복 요청을 공유합니다.
    [Fact]
    public async Task LongSourceRequestsOnlyVisibleTileAndSharesSingleFlight()
    {
        var asset = Asset(6 * 3600);
        var calls = new List<(double Start, double End)>();
        var service = new VideoTimelineMediaService(Ffmpeg(), Cache())
        {
            WaveformDecoder = (_, start, end, resolution, emit, token) =>
            {
                calls.Add((start, end));
                var count = (long)Math.Ceiling((end - start) / resolution);
                for (long i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    emit(i, new VideoTimelineMediaService.WaveAccumulator().Add(.25f));
                }
                return Task.CompletedTask;
            }
        };
        var request = new VideoWaveformRequest(asset.Id, 14_461, 14_462, 500, true);
        var slices = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => service.GetWaveformSliceAsync(asset, request)));
        Assert.Single(calls);
        Assert.Equal((14_460d, 14_520d), calls[0]);
        Assert.All(slices.SelectMany(slice => slice.Bins), bin => Assert.Equal(.25f, bin.Maximum));
        Assert.Single(Directory.GetFiles(Cache(), "*.tile-*.wave-v5"));
        Assert.InRange(Directory.GetFiles(Cache()).Sum(path => new FileInfo(path).Length), 1, 3_000_000);
    }

    // 양수·음수 지연을 원본 탐색 위치로 변환하고 입력 앞에 탐색 옵션을 둡니다.
    [Theory]
    [InlineData(.5, 120, 119.5)]
    [InlineData(-.5, 120, 120.5)]
    [InlineData(120.5, 120, 0)]
    public void SeekUsesOffsetBeforeInput(double offset, double start, double expected)
    {
        var asset = Asset(300) with { AudioKind = VideoAudioKind.Sidecar, AudioPath = Path.Combine(_folder, "audio.wav"), AudioOffset = TimeSpan.FromSeconds(offset) };
        var args = EzShot.Infrastructure.Tests.Reference.LegacyWaveformArguments.BuildDetailedWaveformArguments(asset, start, start + 60).ToList();
        Assert.True(args.IndexOf("-ss") < args.IndexOf("-i"));
        Assert.Equal(expected, double.Parse(args[args.IndexOf("-ss") + 1], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("60", args[args.IndexOf("-t") + 1]);
        Assert.DoesNotContain(args, value => value.Contains("atrim=start=120"));
    }

    // 취소한 타일은 임시 파일을 남기지 않고 다음 요청에서 정상적으로 다시 생성됩니다.
    [Fact]
    public async Task CancelledTileDoesNotPublishOrLeavePendingFile()
    {
        var asset = Asset(100);
        using var cancellation = new CancellationTokenSource();
        var service = new VideoTimelineMediaService(Ffmpeg(), Cache())
        {
            WaveformDecoder = (_, _, _, _, emit, token) =>
            {
                emit(0, new VideoTimelineMediaService.WaveAccumulator().Add(.5f));
                cancellation.Cancel(); token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetWaveformSliceAsync(asset, new(asset.Id, 60, 61, 100, true), cancellation.Token));
        Assert.Empty(Directory.GetFiles(Cache()));
    }

    // 예산 회수는 사용 중인 타일과 미완성 파일을 유지하며 오래된 타일부터 제거합니다.
    [Fact]
    public void CacheEvictsLeastRecentlyUsedTilesWithinBudget()
    {
        var cache = Cache();
        Directory.CreateDirectory(cache);
        var paths = Enumerable.Range(0, 4).Select(index => Path.Combine(cache, new string((char)('a' + index), 64) + ".tile-0.wave-v5")).ToArray();
        for (var i = 0; i < paths.Length; i++)
        {
            File.WriteAllBytes(paths[i], new byte[128]);
            File.SetLastWriteTimeUtc(paths[i], DateTime.UtcNow.AddMinutes(i - 10));
        }
        var pending = paths[0] + ".pending";
        File.WriteAllBytes(pending, new byte[384]);
        using var opened = new FileStream(paths[0], FileMode.Open, FileAccess.Read, FileShare.Read);
        Service().TrimWaveCache(64, paths[3], 384);
        Assert.True(File.Exists(paths[0]));
        Assert.True(File.Exists(pending));
        Assert.False(File.Exists(paths[1]));
        Assert.False(File.Exists(paths[2]));
        Assert.True(File.Exists(paths[3]));
        Assert.True(Directory.GetFiles(cache, "*.wave-v5").Sum(path => new FileInfo(path).Length) + 64 <= 384);
    }

    // 기존 v5 파일을 재사용하고 같은 바이트로 다시 만들며 손상된 헤더를 거절합니다.
    [Fact]
    public async Task ReadsExistingV5TileAndRejectsCorruptHeader()
    {
        var asset = Asset(.004);
        Directory.CreateDirectory(Cache());
        var target = Path.Combine(Cache(), VideoTimelineMediaService.BuildPreviewKey(asset) + ".tile-0.wave-v5");
        (float Minimum, float Maximum, double SquareSum, long Count)[] records =
        [
            (0, 1, 1, 1), (0, 0, 0, 3), (-.5f, 0, .25, 1), (0, 0, 0, 3),
            (0, 1, 1, 4), (-.5f, 0, .25, 4), (-.5f, 1, 1.25, 8)
        ];
        using (var writer = new BinaryWriter(File.Create(target)))
        {
            writer.Write(0x57415635);
            writer.Write(4L);
            foreach (var record in records)
            {
                writer.Write(record.Minimum);
                writer.Write(record.Maximum);
                writer.Write(record.SquareSum);
                writer.Write(record.Count);
            }
        }

        var service = new VideoTimelineMediaService(Ffmpeg(), Cache())
        {
            WaveformDecoder = (_, _, _, _, _, _) => throw new InvalidOperationException("기존 v5 타일이 재사용되지 않았습니다.")
        };
        var request = new VideoWaveformRequest(asset.Id, 0, .004, 1, true);
        var slice = await service.GetWaveformSliceAsync(asset, request);
        Assert.Equal(new VideoWaveformBin(-.5f, 1, (float)Math.Sqrt(1.25 / 8)), Assert.Single(slice.Bins));

        var expectedFile = await File.ReadAllBytesAsync(target);
        File.Delete(target);
        var writerService = new VideoTimelineMediaService(Ffmpeg(), Cache())
        {
            WaveformDecoder = (_, _, _, _, emit, _) =>
            {
                for (var i = 0; i < 4; i++)
                {
                    var record = records[i];
                    emit(i, new(record.Minimum, record.Maximum, record.SquareSum, record.Count));
                }
                return Task.CompletedTask;
            }
        };
        Assert.Equal(slice.Bins, (await writerService.GetWaveformSliceAsync(asset, request)).Bins);
        Assert.Equal(expectedFile, await File.ReadAllBytesAsync(target));

        using (var writer = new BinaryWriter(File.OpenWrite(target)))
        {
            writer.Write(0x57415635);
            writer.Write(long.MaxValue);
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => service.GetWaveformSliceAsync(asset, request));
        Assert.Equal(target, Assert.Single(Directory.GetFiles(Cache())));
    }

    // 디코딩 중 원본 지문이 바뀌면 완성 이름과 임시 파일이 모두 남지 않습니다.
    [Fact]
    public async Task ChangedSourceDoesNotPublishTile()
    {
        var asset = Asset(.004);
        var service = new VideoTimelineMediaService(Ffmpeg(), Cache())
        {
            WaveformDecoder = async (_, _, _, _, emit, token) =>
            {
                emit(0, new VideoTimelineMediaService.WaveAccumulator().Add(.5f));
                await File.AppendAllTextAsync(asset.VideoPath, "원본 변경", token);
            }
        };
        var request = new VideoWaveformRequest(asset.Id, 0, .004, 1, true);
        await Assert.ThrowsAsync<IOException>(() => service.GetWaveformSliceAsync(asset, request));
        Assert.Empty(Directory.GetFiles(Cache()));
    }

    // Rust 원본 탐색에서도 60초 경계 양쪽 임펄스가 지연 보정과 함께 살아 있습니다.
    [Theory]
    [InlineData(.005)]
    [InlineData(-.005)]
    public async Task ActualNativePreservesBothSidesOfTileBoundary(double offset)
    {
        var audio = Path.Combine(_folder, "impulses.wav");
        WriteWave(audio, 61, frame => frame == 2_879_040 || frame == 2_880_960 ? .8f : 0);
        var asset = Asset(61) with { AudioKind = VideoAudioKind.Sidecar, AudioPath = audio, AudioOffset = TimeSpan.FromSeconds(offset) };
        var service = Service();
        var request = new VideoWaveformRequest(asset.Id, 59.96, 60.04, 40, true);
        var slice = await service.GetWaveformSliceAsync(asset, request);
        var active = slice.Bins.Select((value, index) => (value, index)).Where(pair => pair.value.Maximum > .7).ToArray();
        Assert.Contains(active, pair => Math.Abs(59.96 + (pair.index + .5) * .002 - (59.98 + offset)) <= .004);
        Assert.Contains(active, pair => Math.Abs(59.96 + (pair.index + .5) * .002 - (60.02 + offset)) <= .004);
        Assert.Equal(2, Directory.GetFiles(Cache(), "*.tile-*.wave-v5").Length);
        Assert.InRange(Directory.GetFiles(Cache()).Sum(path => new FileInfo(path).Length), 1, 6_000_000);
        var repeated = await service.GetWaveformSliceAsync(asset, request);
        Assert.Equal(slice.Bins, repeated.Bins);
    }

    // 실제 짧은 오디오의 선행 지연·음수 보정·후행 무음을 고해상도 직접 분석에서도 보존합니다.
    [Theory]
    [InlineData(.02, .02, .07)]
    [InlineData(-.02, 0, .03)]
    public async Task ActualNativeAlignsOffsetsAndTrailingSilence(double offset, double activeStart, double activeEnd)
    {
        var audio = Path.Combine(_folder, "short.wav");
        WriteWave(audio, .05, _ => .5f);
        var asset = Asset(2) with { AudioKind = VideoAudioKind.Sidecar, AudioPath = audio, AudioOffset = TimeSpan.FromSeconds(offset) };
        var service = Service();
        var slice = await service.GetWaveformSliceAsync(asset, new(asset.Id, 0, .1, 200, true));
        for (var i = 0; i < slice.Bins.Count; i++)
        {
            var time = (i + .5) * .0005;
            if (time > activeStart + .001 && time < activeEnd - .001) Assert.InRange(slice.Bins[i].Maximum, .49f, .51f);
            else if (time < activeStart - .001 || time > activeEnd + .001) Assert.Equal(0, slice.Bins[i].Maximum);
        }
        var late = await service.GetWaveformSliceAsync(asset, new(asset.Id, 1.8, 2, 400, true));
        Assert.All(late.Bins, value => Assert.Equal(0, value.Maximum));
    }

    // 최소 메타데이터와 실제 지문 파일로 분석 대상 원본을 구성합니다.
    private VideoAsset Asset(double seconds)
    {
        var path = Path.Combine(_folder, "video.dat");
        if (!File.Exists(path)) File.WriteAllText(path, "검사용 지문");
        return new() { VideoPath = path, Name = "파형 검사", Width = 320, Height = 180, FrameRateNumerator = 30,
            Duration = TimeSpan.FromSeconds(seconds), AudioKind = VideoAudioKind.Embedded };
    }

    // 작은 버퍼의 파일 쓰기로 실제 PCM 테스트 원본을 만들며 전체 배열을 보관하지 않습니다.
    private static void WriteWave(string path, double seconds, Func<int, float> sample)
    {
        var frames = (int)(48_000 * seconds);
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536);
        using var writer = new BinaryWriter(output, Encoding.ASCII);
        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + frames * 4); writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16); writer.Write((short)3); writer.Write((short)1); writer.Write(48_000); writer.Write(48_000 * 4);
        writer.Write((short)4); writer.Write((short)32); writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(frames * 4);
        for (var frame = 0; frame < frames; frame++) writer.Write(sample(frame));
    }

    // 테스트 폴더 안의 캐시 경로를 반환합니다.
    private string Cache() => Path.Combine(_folder, "cache");
    // 실제 미디어 실행기를 사용하는 서비스를 생성합니다.
    private VideoTimelineMediaService Service() => new(Ffmpeg(), Cache());
    // 저장소에 포함된 FFmpeg 실행 파일을 찾아 외부 설치 의존성을 없앱니다.
    private static string Ffmpeg()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "third_party"))) directory = directory.Parent;
        return Path.Combine(directory?.FullName ?? throw new DirectoryNotFoundException("저장소 경로를 찾을 수 없습니다."), "third_party", "ffmpeg", "bin", "ffmpeg.exe");
    }
    // 검사가 만든 전용 임시 폴더만 제거합니다.
    public void Dispose() => Directory.Delete(_folder, true);
}
