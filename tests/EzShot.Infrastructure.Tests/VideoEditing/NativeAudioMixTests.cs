using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeAudioMixTests
{
    // 합산 중간 피크를 보존하고 작은 블록으로 제한·저장한 뒤 실제 원본과 시간을 비교합니다.
    [Fact]
    public async Task MixLimitAndWriteWithoutTimelineLatency()
    {
        var path = Path.Combine(Path.GetTempPath(), "EzShot-mix-" + Guid.NewGuid().ToString("N") + ".wav");
        var first = Enumerable.Range(0, 10007).SelectMany(n => new[] { n < 300 ? 0f : .8f, n < 300 ? 0f : -.4f }).ToArray();
        var mixed = (float[])first.Clone(); NativeAudioMixer.Add(first, mixed);
        Assert.Equal(1.6f, mixed[600]);
        try
        {
            var expected = new List<float>(); var output = new float[23 * 2]; var offset = 0;
            using (var limiter = new NativeAudioLimiter(48000, 2))
            using (var writer = new NativePcmWaveWriter(path, 48000, 2, 3, true))
            {
                while (true)
                {
                    var end = Math.Min(offset + 17 * 2, mixed.Length);
                    var p = limiter.Process(mixed.AsSpan(offset, end - offset), output, end == mixed.Length);
                    offset += p.ConsumedFrames * 2;
                    expected.AddRange(output.AsSpan(0, p.ProducedFrames * 2).ToArray());
                    writer.Write(output.AsSpan(0, p.ProducedFrames * 2));
                    if (p.Finished) break;
                    Assert.True(p.ProducedFrames + p.ConsumedFrames > 0);
                }
                Assert.Equal(10007, writer.Finish());
            }
            Assert.Equal(first.Length, expected.Count);
            Assert.Equal(600, expected.FindIndex(value => value != 0));
            Assert.All(expected, sample => Assert.InRange(sample, -.950001f, .950001f));
            using var reader = await NativeAudioReader.OpenAsync(path);
            var actual = new float[expected.Count]; offset = 0;
            while (offset < actual.Length)
            {
                var p = await reader.ReadAsync(actual.AsMemory(offset)); Assert.True(p.FrameCount > 0); offset += p.FrameCount * 2;
            }
            Assert.Equal(expected, actual);
        }
        finally { File.Delete(path); }
    }

    // 합산 별칭·무효 입력과 제한기 사전 취소·초기화·해제 수명을 확인합니다.
    [Fact]
    public void CancellationAliasAndLifetime()
    {
        var input = Enumerable.Repeat(.2f, 2000).ToArray(); var output = new float[2000];
        Assert.Throws<ArgumentException>(() => NativeAudioMixer.Add(input, input));
        Assert.Throws<ArgumentException>(() => NativeAudioMixer.Add([float.NaN], new float[1]));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => NativeAudioMixer.Add(input, output, cancellation.Token));
        var limiter = new NativeAudioLimiter(48000, 2);
        Assert.ThrowsAny<OperationCanceledException>(() => limiter.Process(input, output, true, cancellation.Token));
        Assert.Throws<ArgumentException>(() => limiter.Process(input, input));
        var first = limiter.Process(input, output, true); Assert.True(first.Finished); Assert.Equal(input, output);
        limiter.Reset(); Assert.Equal(first, limiter.Process(input, output, true));
        limiter.Dispose(); Assert.Throws<ObjectDisposedException>(() => limiter.Process(input, output));
    }
}
