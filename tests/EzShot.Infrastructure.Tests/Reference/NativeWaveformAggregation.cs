using System.Buffers.Binary;
using EzShot.NativeBridge;
using WaveAccumulator = EzShot.Infrastructure.VideoEditing.VideoTimelineMediaService.WaveAccumulator;

namespace EzShot.Infrastructure.Tests.Reference;

internal static class NativeWaveformAggregation
{
    private const int WaveformBucketCount = 1024;
    // 고정 입력 버퍼를 전달하고 Rust가 계산한 1024개 진폭을 기존 자료형으로 받습니다.
    internal static async Task<float[]> AggregateWaveformAsync(Stream stream, TimeSpan duration, CancellationToken token)
    {
        var peaks = new float[WaveformBucketCount];
        var buffer = new byte[8192];
        var expectedSamples = Math.Max(1d, duration.TotalSeconds * 1000);
        using var accumulator = new NativeWaveform(false, 1, expectedSamples);
        // 완료된 요약 구간을 고정 크기 관리 배열에 복사합니다.
        void Receive(ReadOnlySpan<NativeWaveformRecord> records)
        {
            foreach (var record in records) peaks[checked((int)record.Index)] = record.Maximum;
        }
        NativeWaveformSink receiver = Receive;
        while (true)
        {
            var count = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (count == 0) break;
            accumulator.Append(buffer.AsSpan(0, count), receiver, token);
        }
        accumulator.Append([], receiver, token, finish: true);
        return peaks;
    }

    // WAV 형식을 전달하고 Rust의 채널별 표본 집계로 역상 신호와 짧은 임펄스를 보존합니다.
    internal static async Task AggregateDetailedWaveformAsync(Stream stream, double binSeconds, Action<long, WaveAccumulator> emit, CancellationToken token)
    {
        var header = new byte[12];
        await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        if (System.Text.Encoding.ASCII.GetString(header, 0, 4) != "RIFF") throw new InvalidDataException("PCM 헤더가 없습니다.");
        int channels = 0, sampleRate = 0;
        var chunkHeader = new byte[8];
        while (true)
        {
            await stream.ReadExactlyAsync(chunkHeader, token).ConfigureAwait(false);
            var name = System.Text.Encoding.ASCII.GetString(chunkHeader, 0, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader.AsSpan(4));
            if (name == "data") break;
            if (size > 1048576) throw new InvalidDataException("PCM 메타데이터가 너무 큽니다.");
            var chunk = new byte[(int)size + ((int)size & 1)];
            await stream.ReadExactlyAsync(chunk, token).ConfigureAwait(false);
            if (name == "fmt " && size >= 16)
            {
                channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(2));
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(chunk.AsSpan(4));
                if (BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(14)) != 32) throw new InvalidDataException("PCM 표본 형식이 올바르지 않습니다.");
            }
        }
        if (channels is < 1 or > 64 || sampleRate is < 1000 or > 768000 || !double.IsFinite(binSeconds) || binSeconds <= 0)
            throw new InvalidDataException("PCM 채널 또는 표본률이 올바르지 않습니다.");
        var buffer = new byte[65536];
        using var accumulator = new NativeWaveform(true, channels, sampleRate * binSeconds);
        // 완료된 구간만 기존 캐시 기록 콜백으로 전달합니다.
        void Receive(ReadOnlySpan<NativeWaveformRecord> records)
        {
            foreach (var record in records) emit(record.Index, new(record.Minimum, record.Maximum, record.SquareSum, record.Count));
        }
        NativeWaveformSink receiver = Receive;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0) break;
            accumulator.Append(buffer.AsSpan(0, read), receiver, token);
        }
        accumulator.Append([], receiver, token, finish: true);
    }

}
