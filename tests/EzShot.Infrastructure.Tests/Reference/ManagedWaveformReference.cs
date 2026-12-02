using System.Buffers.Binary;
using EzShot.Core.VideoEditing;

namespace EzShot.Infrastructure.Tests.Reference;

// 이전 제품의 표본 집계 순서를 변경하지 않고 차등 검사 기준으로 보존합니다.
internal static class ManagedWaveformReference
{
    private const int WaveformBucketCount = 1024;
    // WAV의 채널별 표본을 직접 집계하여 역상 신호와 짧은 임펄스를 보존합니다.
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
        var frameBytes = channels * 4;
        var buffer = new byte[65536 + frameBytes];
        int remaining = 0;
        long frame = 0, current = 0;
        var value = new WaveAccumulator();
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(remaining, 65536), token).ConfigureAwait(false);
            if (read == 0) break;
            var available = remaining + read;
            var complete = available / frameBytes * frameBytes;
            for (var offset = 0; offset < complete; offset += frameBytes)
            {
                var index = (long)Math.Floor(frame / (sampleRate * binSeconds));
                if (index != current)
                {
                    emit(current, value);
                    current = index;
                    value = new();
                }
                for (var channel = 0; channel < channels; channel++) value = value.Add(BinaryPrimitives.ReadSingleLittleEndian(buffer.AsSpan(offset + channel * 4, 4)));
                frame++;
            }
            remaining = available - complete;
            buffer.AsSpan(complete, remaining).CopyTo(buffer);
        }
        if (remaining != 0) throw new InvalidDataException("PCM 표본이 잘렸습니다.");
        if (value.Count > 0) emit(current, value);
    }

    // 원본 표본 수와 제곱합을 유지하여 단계 병합의 RMS 가중치를 보존합니다.
    internal readonly record struct WaveAccumulator(float Minimum = 0, float Maximum = 0, double SquareSum = 0, long Count = 0)
    {
        // 유효한 각 채널 표본을 독립적으로 누적합니다.
        public WaveAccumulator Add(float sample)
        {
            sample = float.IsFinite(sample) ? Math.Clamp(sample, -1, 1) : 0;
            return new(Math.Min(Minimum, sample), Math.Max(Maximum, sample), SquareSum + sample * (double)sample, Count + 1);
        }
        // 인접 시간 구간의 외곽과 에너지를 손실 없이 결합합니다.
        public WaveAccumulator Merge(WaveAccumulator other) => new(Math.Min(Minimum, other.Minimum), Math.Max(Maximum, other.Maximum), SquareSum + other.SquareSum, Count + other.Count);
        // 화면 표시용 실제 진폭과 RMS를 계산합니다.
        public VideoWaveformBin ToBin() => new(Minimum, Maximum, Count == 0 ? 0 : (float)Math.Sqrt(SquareSum / Count));
    }

    // 최대 8KiB 샘플 버퍼와 1024개 진폭만 유지하면서 임의 길이 음성을 집계한다.
    internal static async Task<float[]> AggregateWaveformAsync(Stream stream, TimeSpan duration, CancellationToken token)
    {
        var peaks = new float[WaveformBucketCount];
        var buffer = new byte[8192];
        var remaining = 0;
        long sample = 0;
        var expectedSamples = Math.Max(1d, duration.TotalSeconds * 1000);
        while (true)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(remaining), token).ConfigureAwait(false);
            if (count == 0) break;
            var available = remaining + count;
            var complete = available / 4 * 4;
            for (var offset = 0; offset < complete; offset += 4)
            {
                var value = BinaryPrimitives.ReadSingleLittleEndian(buffer.AsSpan(offset, 4));
                var bucket = (int)Math.Min(WaveformBucketCount - 1, sample / expectedSamples * WaveformBucketCount);
                if (float.IsFinite(value)) peaks[bucket] = Math.Max(peaks[bucket], Math.Min(1, Math.Abs(value)));
                sample++;
            }
            remaining = available - complete;
            buffer.AsSpan(complete, remaining).CopyTo(buffer);
        }
        if (remaining != 0) throw new InvalidDataException("오디오 파형 샘플이 불완전합니다.");
        return peaks;
    }

}
