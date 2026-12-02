using System.Diagnostics;
using System.Text;
using System.Text.Json;
using EzShot.Infrastructure.Tests.Reference;
using EzShot.Infrastructure.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class RustWaveformParityTests
{
    // 서로 다른 채널·표본률·입력 분할·상세 구간을 차등 검사 사례로 제공합니다.
    public static IEnumerable<object[]> Cases()
    {
        foreach (var channels in new[] { 1, 2, 6, 64 })
            foreach (var rate in new[] { 1000, 44100, 48000, 768000 })
                foreach (var chunk in new[] { 1, 257, 65536 })
                    yield return new object[] { channels, rate, chunk };
    }

    // 모든 부동소수점 필드와 구간 인덱스를 이전 C# 구현과 비트 단위로 비교합니다.
    [Theory]
    [MemberData(nameof(Cases))]
    public async Task DetailedMatchesPreviousAccumulator(int channels, int rate, int chunk)
    {
        var bytes = Wave(channels, rate, 1139);
        foreach (var resolution in new[] { 0.00001, 0.001, 0.0173, 0.5 })
        {
            var expected = new List<(long, ManagedWaveformReference.WaveAccumulator)>();
            var actual = new List<(long, VideoTimelineMediaService.WaveAccumulator)>();
            using var reference = new FragmentStream(bytes, chunk);
            using var native = new FragmentStream(bytes, chunk);
            await ManagedWaveformReference.AggregateDetailedWaveformAsync(reference, resolution, (i, s) => expected.Add((i, s)), default);
            await EzShot.Infrastructure.Tests.Reference.NativeWaveformAggregation.AggregateDetailedWaveformAsync(native, resolution, (i, s) => actual.Add((i, s)), default);
            Assert.Equal(expected.Count, actual.Count);
            for (var i = 0; i < actual.Count; i++)
            {
                Assert.Equal(expected[i].Item1, actual[i].Item1);
                Assert.Equal(BitConverter.SingleToInt32Bits(expected[i].Item2.Minimum), BitConverter.SingleToInt32Bits(actual[i].Item2.Minimum));
                Assert.Equal(BitConverter.SingleToInt32Bits(expected[i].Item2.Maximum), BitConverter.SingleToInt32Bits(actual[i].Item2.Maximum));
                Assert.Equal(BitConverter.DoubleToInt64Bits(expected[i].Item2.SquareSum), BitConverter.DoubleToInt64Bits(actual[i].Item2.SquareSum));
                Assert.Equal(expected[i].Item2.Count, actual[i].Item2.Count);
            }
        }
    }

    // 요약은 예상 시간보다 짧거나 긴 입력과 비정상 진폭도 기존 배열과 같습니다.
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(257)]
    [InlineData(8192)]
    public async Task SummaryMatchesPreviousAccumulator(int chunk)
    {
        var bytes = Wave(1, 1000, 10037)[44..];
        foreach (var seconds in new[] { 0.0, 0.001, 1.0, 13.7 })
        {
            using var reference = new FragmentStream(bytes, chunk);
            using var native = new FragmentStream(bytes, chunk);
            var expected = await ManagedWaveformReference.AggregateWaveformAsync(reference, TimeSpan.FromSeconds(seconds), default);
            var actual = await EzShot.Infrastructure.Tests.Reference.NativeWaveformAggregation.AggregateWaveformAsync(native, TimeSpan.FromSeconds(seconds), default);
            Assert.Equal(expected.Select(BitConverter.SingleToInt32Bits), actual.Select(BitConverter.SingleToInt32Bits));
        }
    }

    // 콜백 예외가 ABI를 넘지 않고 동일 관리 예외로 반환되며 부분 상태는 재사용하지 않습니다.
    [Fact]
    public void CallbackFailureAndReentryRemainManaged()
    {
        var error = new IOException("검사용 파형 저장 실패");
        using var state = new NativeWaveform(true, 1, 1);
        Assert.Same(error, Assert.Throws<IOException>(() => state.Append(new byte[16], _ => throw error)));
        Assert.Throws<InvalidDataException>(() => state.Append([], _ => { }, finish: true));
        using var recursive = new NativeWaveform(true, 1, 1);
        Assert.Throws<InvalidOperationException>(() => recursive.Append(new byte[16], _ => recursive.Append([], _ => { })));
    }

    // 처리 도중 취소와 콜백 안의 해제에도 진행 중 SafeHandle의 소유권을 유지합니다.
    [Fact]
    public void MidBatchCancellationAndDisposeAreSafe()
    {
        using var cancellation = new CancellationTokenSource();
        using var state = new NativeWaveform(true, 1, 1);
        Assert.ThrowsAny<OperationCanceledException>(() => state.Append(new byte[8192], _ => cancellation.Cancel(), cancellation.Token));
        Assert.Throws<InvalidDataException>(() => state.Append([], _ => { }, finish: true));
        var disposed = new NativeWaveform(true, 1, 1);
        disposed.Append(new byte[16], _ => disposed.Dispose(), finish: true);
        Assert.True(disposed.IsClosed);
        Assert.Throws<ObjectDisposedException>(() => disposed.Append([], _ => { }));
    }

    // 실제 호출 경계와 입력 스트림 비용을 포함해 기존·Rust 집계를 번갈아 측정합니다.
    [Fact]
    public async Task CompareStreamingAggregationPerformance()
    {
        if (Environment.GetEnvironmentVariable("EZSHOT_WAVEFORM_BENCHMARK") != "1") return;
        var bytes = Wave(2, 48000, 48000 * 60);
        var results = new List<object>();
        long? expectedEnergy = null;
        for (var run = 0; run < 7; run++)
        {
            foreach (var native in run % 2 == 0 ? new[] { false, true } : new[] { true, false })
            {
                using var stream = new MemoryStream(bytes, false);
                long count = 0;
                double energy = 0;
                var before = GC.GetTotalAllocatedBytes(true);
                var timer = Stopwatch.StartNew();
                if (native)
                    await EzShot.Infrastructure.Tests.Reference.NativeWaveformAggregation.AggregateDetailedWaveformAsync(stream, .001, (_, value) => { count++; energy += value.SquareSum; }, default);
                else
                    await ManagedWaveformReference.AggregateDetailedWaveformAsync(stream, .001, (_, value) => { count++; energy += value.SquareSum; }, default);
                timer.Stop();
                Assert.Equal(60000, count);
                expectedEnergy ??= BitConverter.DoubleToInt64Bits(energy);
                Assert.Equal(expectedEnergy.Value, BitConverter.DoubleToInt64Bits(energy));
                results.Add(new { Run = run, Engine = native ? "Rust" : "CSharp", Milliseconds = timer.Elapsed.TotalMilliseconds,
                    AllocatedBytes = GC.GetTotalAllocatedBytes(true) - before, Bins = count, Energy = energy });
            }
        }
        var target = Environment.GetEnvironmentVariable("EZSHOT_WAVEFORM_OUTPUT") ?? throw new InvalidOperationException("검사 결과 경로가 필요합니다.");
        await File.WriteAllTextAsync(target, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
    }

    // 재현 가능한 유한값·NaN·무한대·부호 있는 0으로 다채널 부동소수점 WAV를 만듭니다.
    private static byte[] Wave(int channels, int rate, int frames)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, true);
        writer.Write("RIFF"u8); writer.Write(36 + frames * channels * 4); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)3); writer.Write((short)channels); writer.Write(rate); writer.Write(rate * channels * 4);
        writer.Write((short)(channels * 4)); writer.Write((short)32); writer.Write("data"u8); writer.Write(frames * channels * 4);
        var random = new Random(9043);
        for (var i = 0; i < frames * channels; i++)
        {
            var sample = (i % 97) switch { 0 => float.NaN, 1 => float.NegativeInfinity, 2 => float.PositiveInfinity,
                3 => -0.0f, 4 => 0.0f, _ => (float)(random.NextDouble() * 2.5 - 1.25) };
            writer.Write(sample);
        }
        writer.Flush();
        return stream.ToArray();
    }

    private sealed class FragmentStream(byte[] bytes, int maximum) : MemoryStream(bytes, false)
    {
        // 헤더·채널·표본 경계와 무관하게 입력이 잘려 도착하는 스트림을 재현합니다.
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, maximum)], cancellationToken);
    }
}
