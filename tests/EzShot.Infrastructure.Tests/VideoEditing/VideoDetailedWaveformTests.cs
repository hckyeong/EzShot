using System.Text;
using EzShot.Infrastructure.VideoEditing;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class VideoDetailedWaveformTests
{
    // 역상 스테레오를 먼저 합치지 않아 양쪽 최대 진폭과 에너지를 보존합니다.
    [Fact]
    public async Task OppositeChannelsPreserveImpulseAndRms()
    {
        using var wav = Wave(48_000, 2, 480, (frame, channel) => frame == 24 ? (channel == 0 ? 1 : -1) : 0);
        var bins = new List<VideoTimelineMediaService.WaveAccumulator>();
        await EzShot.Infrastructure.Tests.Reference.NativeWaveformAggregation.AggregateDetailedWaveformAsync(wav, .001, (_, value) => bins.Add(value), CancellationToken.None);
        Assert.Equal(10, bins.Count);
        Assert.Equal(-1, bins[0].Minimum);
        Assert.Equal(1, bins[0].Maximum);
        Assert.Equal(Math.Sqrt(1d / 48), bins[0].ToBin().Rms, 6);
        Assert.All(bins.Skip(1), value => Assert.Equal(0, value.ToBin().Rms));
    }

    // 밀리초보다 촘촘한 요청에서도 임펄스 위치를 별도 표본 구간으로 보존합니다.
    [Fact]
    public async Task SubMillisecondResolutionSeparatesSamples()
    {
        using var wav = Wave(48_000, 1, 48, (frame, _) => frame == 30 ? .75f : 0);
        var bins = new Dictionary<long, VideoTimelineMediaService.WaveAccumulator>();
        await EzShot.Infrastructure.Tests.Reference.NativeWaveformAggregation.AggregateDetailedWaveformAsync(wav, .00025, (index, value) => bins[index] = value, CancellationToken.None);
        Assert.Equal(4, bins.Count);
        Assert.Equal(.75f, bins[2].Maximum);
        Assert.Equal(0, bins[1].Maximum);
    }

    // 단계 병합은 구간 길이가 다른 마지막 버킷의 RMS 가중치도 유지합니다.
    [Fact]
    public void PyramidMergeUsesSampleCount()
    {
        var first = new VideoTimelineMediaService.WaveAccumulator().Add(1);
        var rest = new VideoTimelineMediaService.WaveAccumulator().Add(0).Add(0).Add(0);
        Assert.Equal(.5f, first.Merge(rest).ToBin().Rms);
    }

    // 채널 변환이나 저표본률 다운샘플링 없이 원본 형식을 디코딩하도록 명령을 고정합니다.
    [Fact]
    public void DetailedCommandDoesNotMixChannelsOrDecimate()
    {
        var asset = new EzShot.Core.VideoLibrary.VideoAsset { VideoPath = "C:\\video.mp4", Duration = TimeSpan.FromSeconds(2) };
        var args = EzShot.Infrastructure.Tests.Reference.LegacyWaveformArguments.BuildDetailedWaveformArguments(asset, 0, 2);
        Assert.DoesNotContain("-ac", args);
        Assert.DoesNotContain("-ar", args);
        Assert.DoesNotContain(args, value => value.Contains("mono") || value.Contains("aresample"));
        Assert.Contains("wav", args);
    }

    // PCM 표본이 중간에 잘린 경우 무음 결과로 숨기지 않고 실패를 반환합니다.
    [Fact]
    public async Task TruncatedPcmFails()
    {
        using var wav = Wave(48_000, 2, 48, (_, _) => 0);
        wav.SetLength(wav.Length - 1);
        await Assert.ThrowsAsync<InvalidDataException>(() => EzShot.Infrastructure.Tests.Reference.NativeWaveformAggregation.AggregateDetailedWaveformAsync(wav, .001, (_, _) => { }, CancellationToken.None));
    }

    // 긴 PCM은 원본 전체 배열 없이 제한된 읽기 버퍼와 한 구간 집계 상태만 사용합니다.
    [Fact]
    public async Task LongAudioKeepsReadBuffersBounded()
    {
        using var header = Wave(48_000, 2, 0, (_, _) => 0);
        using var stream = new SilenceStream(header.ToArray(), 48_000L * 2 * 4 * 60);
        long count = 0;
        await EzShot.Infrastructure.Tests.Reference.NativeWaveformAggregation.AggregateDetailedWaveformAsync(stream, .001, (_, value) =>
        {
            Assert.Equal(0, value.ToBin().Rms);
            count++;
        }, CancellationToken.None);
        Assert.Equal(60_000, count);
        Assert.InRange(stream.MaximumRead, 1, 65_536);
    }

    private sealed class SilenceStream(byte[] header, long pcmBytes) : Stream
    {
        private long _position;
        public int MaximumRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => header.Length + pcmBytes;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        // 짧은 헤더 다음에 무음을 즉석 생성하여 긴 원본 배열을 만들지 않습니다.
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        // 요청 버퍼 크기를 기록하고 가상 PCM의 다음 구간을 반환합니다.
        public override int Read(Span<byte> buffer)
        {
            MaximumRead = Math.Max(MaximumRead, buffer.Length);
            var length = (int)Math.Min(buffer.Length, Length - _position);
            buffer[..length].Clear();
            if (_position < header.Length)
            {
                var headerLength = Math.Min(length, header.Length - (int)_position);
                header.AsSpan((int)_position, headerLength).CopyTo(buffer);
            }
            _position += length;
            return length;
        }
        // 비동기 읽기도 같은 제한 버퍼로 처리하고 취소를 전달합니다.
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Read(buffer.Span));
        }
        // 읽기 전용 가상 스트림에는 플러시할 데이터가 없습니다.
        public override void Flush() { }
        // 순차 스트림에서 임의 이동을 허용하지 않습니다.
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        // 읽기 전용 길이 변경을 허용하지 않습니다.
        public override void SetLength(long value) => throw new NotSupportedException();
        // 읽기 전용 스트림에 쓰기를 허용하지 않습니다.
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // 작은 테스트 WAV를 만들어 실제 채널 수와 표본률이 있는 디코딩 스트림을 재현합니다.
    private static MemoryStream Wave(int rate, int channels, int frames, Func<int, int, float> sample)
    {
        var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + frames * channels * 4); writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
        writer.Write(16); writer.Write((short)3); writer.Write((short)channels); writer.Write(rate); writer.Write(rate * channels * 4);
        writer.Write((short)(channels * 4)); writer.Write((short)32); writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(frames * channels * 4);
        for (var frame = 0; frame < frames; frame++) for (var channel = 0; channel < channels; channel++) writer.Write(sample(frame, channel));
        writer.Flush(); stream.Position = 0;
        return stream;
    }
}
