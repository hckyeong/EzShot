using System.Buffers.Binary;
using System.Diagnostics;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;

namespace EzShot.Infrastructure.VideoEditing;

public sealed partial class VideoTimelineMediaService
{
    private const int WaveRecordBytes = 24;
    private const long WaveCacheBudget = 256L * 1024 * 1024;
    private readonly SemaphoreSlim _waveGate = new(1, 1);

    private const double WaveTileSeconds = 60;
    private const int WaveCacheMagic = 0x57415634;
    internal Func<VideoAsset, double, double, double, Action<long, WaveAccumulator>, CancellationToken, Task>? WaveformDecoder { get; init; }

    // 가시 구간의 타일만 순차 생성하고 화면 열 수만큼 합쳐 장시간 원본의 메모리와 디스크를 제한합니다.
    public async Task<VideoWaveformSlice> GetWaveformSliceAsync(VideoAsset asset, VideoWaveformRequest request, CancellationToken token = default)
    {
        asset.Validate();
        if (request.AssetId != asset.Id || request.Columns is < 1 or > 8192 || !double.IsFinite(request.StartSeconds) ||
            !double.IsFinite(request.EndSeconds) || request.StartSeconds < 0 || request.EndSeconds <= request.StartSeconds ||
            request.EndSeconds > asset.Duration.TotalSeconds + .001) throw new ArgumentException("파형 요청 범위가 올바르지 않습니다.");
        await _waveGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (asset.AudioKind == VideoAudioKind.None) return new(request, new VideoWaveformBin[request.Columns]);
            Directory.CreateDirectory(_cacheRoot);
            var fingerprint = BuildPreviewKey(asset);
            var secondsPerColumn = (request.EndSeconds - request.StartSeconds) / request.Columns;
            var result = new WaveAccumulator[request.Columns];
            if (request.Detailed && secondsPerColumn < .001)
            {
                await DecodeWaveAsync(asset, request.StartSeconds, request.EndSeconds, secondsPerColumn,
                    (index, value) => { if (index < result.Length) result[index] = value; }, token).ConfigureAwait(false);
            }
            else
            {
                var baseResolution = request.Detailed ? .001 : Math.Max(.001, asset.Duration.TotalSeconds / 1024);
                var firstTile = request.Detailed ? (long)Math.Floor(request.StartSeconds / WaveTileSeconds) : 0;
                var lastTile = request.Detailed ? (long)Math.Ceiling(request.EndSeconds / WaveTileSeconds) - 1 : 0;
                for (var tile = firstTile; tile <= lastTile; tile++)
                {
                    token.ThrowIfCancellationRequested();
                    var tileStart = request.Detailed ? tile * WaveTileSeconds : 0;
                    var tileEnd = request.Detailed ? Math.Min(asset.Duration.TotalSeconds, tileStart + WaveTileSeconds) : asset.Duration.TotalSeconds;
                    var suffix = request.Detailed ? ".tile-" + tile.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".wave-v4" : ".wave-summary-v4";
                    var target = Path.Combine(_cacheRoot, fingerprint + suffix);
                    await EnsureWaveTileAsync(asset, fingerprint, target, tileStart, tileEnd, baseResolution, token).ConfigureAwait(false);
                    ReadWaveTile(target, tileStart, tileEnd, baseResolution, request, result, token);
                    File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
                }
            }
            token.ThrowIfCancellationRequested();
            if (fingerprint != BuildPreviewKey(asset)) throw new IOException("파형 분석 중 원본 파일이 변경되었습니다.");
            return new(request, result.Select(value => value.ToBin()).ToArray());
        }
        finally { _waveGate.Release(); }
    }

    // 한 타일의 1ms 집계와 두 배 피라미드를 임시 파일에 만들고 원본 검증 후 원자적으로 공개합니다.
    private async Task EnsureWaveTileAsync(VideoAsset asset, string fingerprint, string target, double start, double end,
        double baseResolution, CancellationToken token)
    {
        if (File.Exists(target)) return;
        var binCount = checked((long)Math.Ceiling((end - start) / baseResolution));
        var estimate = checked(binCount * WaveRecordBytes * 2 + 4096);
        TrimWaveCache(estimate, target);
        if (new DriveInfo(Path.GetPathRoot(_cacheRoot)!).AvailableFreeSpace < estimate + 16 * 1024 * 1024)
            throw new IOException("파형 캐시를 생성할 디스크 공간이 부족합니다.");
        var pending = target + "." + Guid.NewGuid().ToString("N") + ".pending";
        try
        {
            await using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 65536))
            {
                using var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, true);
                writer.Write(WaveCacheMagic);
                writer.Write(binCount);
                long count = 0;
                await DecodeWaveAsync(asset, start, end, baseResolution, (index, value) =>
                {
                    while (count < Math.Min(index, binCount)) { WriteWaveRecord(writer, new()); count++; }
                    if (index < binCount) { WriteWaveRecord(writer, value); count++; }
                }, token).ConfigureAwait(false);
                while (count < binCount) { token.ThrowIfCancellationRequested(); WriteWaveRecord(writer, new()); count++; }
                writer.Flush();
                using var pyramidInput = new FileStream(pending, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536);
                long levelOffset = 12;
                while (count > 1)
                {
                    var nextOffset = output.Length;
                    pyramidInput.Position = levelOffset;
                    output.Position = output.Length;
                    for (long i = 0; i < count; i += 2)
                    {
                        token.ThrowIfCancellationRequested();
                        var value = ReadWaveRecord(pyramidInput);
                        if (i + 1 < count) value = value.Merge(ReadWaveRecord(pyramidInput));
                        WriteWaveRecord(writer, value);
                    }
                    writer.Flush();
                    levelOffset = nextOffset;
                    count = (count + 1) / 2;
                }
            }
            token.ThrowIfCancellationRequested();
            if (fingerprint != BuildPreviewKey(asset)) throw new IOException("파형 분석 중 원본 파일이 변경되었습니다.");
            File.Move(pending, target, true);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    // 화면 해상도에 맞는 단계만 읽고 타일 경계를 넘는 열의 에너지와 진폭을 결합합니다.
    private static void ReadWaveTile(string path, double tileStart, double tileEnd, double baseResolution,
        VideoWaveformRequest request, WaveAccumulator[] result, CancellationToken token)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
        using var reader = new BinaryReader(input, System.Text.Encoding.UTF8, true);
        if (reader.ReadInt32() != WaveCacheMagic) throw new InvalidDataException("파형 캐시 형식이 올바르지 않습니다.");
        var records = reader.ReadInt64();
        long offset = 12;
        var resolution = baseResolution;
        var secondsPerColumn = (request.EndSeconds - request.StartSeconds) / request.Columns;
        while (records > 1 && resolution * 2 <= secondsPerColumn)
        {
            offset += records * WaveRecordBytes;
            records = (records + 1) / 2;
            resolution *= 2;
        }
        var firstColumn = Math.Max(0, (int)Math.Floor((tileStart - request.StartSeconds) / secondsPerColumn));
        var lastColumn = Math.Min(result.Length, (int)Math.Ceiling((tileEnd - request.StartSeconds) / secondsPerColumn));
        for (var i = firstColumn; i < lastColumn; i++)
        {
            token.ThrowIfCancellationRequested();
            var first = Math.Max(0, (long)Math.Floor((request.StartSeconds + i * secondsPerColumn - tileStart) / resolution));
            var last = Math.Min(records, (long)Math.Ceiling((request.StartSeconds + (i + 1) * secondsPerColumn - tileStart) / resolution));
            input.Position = offset + first * WaveRecordBytes;
            for (var index = first; index < last; index++) result[i] = result[i].Merge(ReadWaveRecord(input));
        }
    }

    // 단일 작업자 아래에서 사용을 마친 타일만 오래된 순서로 회수해 생성 중에도 총 예산을 지킵니다.
    internal void TrimWaveCache(long reserve, string target, long byteLimit = WaveCacheBudget)
    {
        var files = Directory.EnumerateFiles(_cacheRoot, "*.wave-*")
            .Where(path => Path.GetFileName(path).Length >= 64 && Path.GetFileName(path)[..64].All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f'))
            .Where(path => !path.EndsWith(".pending", StringComparison.Ordinal))
            .Select(path => new FileInfo(path)).OrderBy(file => file.LastWriteTimeUtc).ToArray();
        var bytes = files.Sum(file => file.Length);
        foreach (var file in files)
        {
            if (bytes + reserve <= byteLimit) break;
            if (file.FullName == target || (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            try { var length = file.Length; file.Delete(); bytes -= length; } catch (IOException) { }
        }
        if (bytes + reserve > byteLimit) throw new IOException("사용 중인 파형 캐시 때문에 디스크 예산을 확보할 수 없습니다.");
    }

    // 채널을 합치거나 다운샘플링하지 않은 부동소수점 WAV 스트림을 작은 버퍼로 집계합니다.
    private async Task DecodeWaveAsync(VideoAsset asset, double startSeconds, double endSeconds, double binSeconds,
        Action<long, WaveAccumulator> emit, CancellationToken token)
    {
        if (WaveformDecoder is { } decoder)
        {
            await decoder(asset, startSeconds, endSeconds, binSeconds, emit, token).ConfigureAwait(false);
            return;
        }
        var start = new ProcessStartInfo(_ffmpegPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in BuildDetailedWaveformArguments(asset, startSeconds, endSeconds)) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("파형 분석기를 시작하지 못했습니다.");
        var errors = ReadErrorsAsync(process.StandardError);
        try
        {
            await AggregateDetailedWaveformAsync(process.StandardOutput.BaseStream, binSeconds, emit, token).ConfigureAwait(false);
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            var error = await errors.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidOperationException("파형 분석에 실패했습니다. " + error);
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            throw;
        }
    }

    // 요청 시작에 해당하는 원본 위치로 먼저 탐색하고 구간 안의 선행·후행 무음만 보정합니다.
    internal static IReadOnlyList<string> BuildDetailedWaveformArguments(VideoAsset asset, double start, double end)
    {
        var offset = asset.AudioKind == VideoAudioKind.Sidecar ? asset.AudioOffset.TotalSeconds : 0;
        var sourceStart = Math.Max(0, start - offset);
        var duration = end - start;
        var delay = Math.Clamp(offset - start, 0, duration);
        var filter = "asetpts=PTS-STARTPTS,";
        if (delay > 0) filter += "adelay=" + Number(delay * 1000) + ":all=1,";
        filter += "apad,atrim=duration=" + Number(duration) + ",asetpts=PTS-STARTPTS";
        return ["-hide_banner", "-loglevel", "error", "-nostdin", "-ss", Number(sourceStart), "-t", Number(duration),
            "-i", asset.AudioKind == VideoAudioKind.Sidecar ? asset.AudioPath! : asset.VideoPath,
            "-map", "0:a:0", "-vn", "-af", filter, "-c:a", "pcm_f32le", "-f", "wav", "pipe:1"];
    }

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

    // 고정 길이 레코드를 써 임의 타일의 디스크 위치를 직접 계산할 수 있게 합니다.
    private static void WriteWaveRecord(BinaryWriter writer, WaveAccumulator value)
    {
        writer.Write(value.Minimum); writer.Write(value.Maximum); writer.Write(value.SquareSum); writer.Write(value.Count);
    }
    // 한 레코드만 읽어 전체 파형이 메모리에 올라오지 않게 합니다.
    private static WaveAccumulator ReadWaveRecord(Stream stream)
    {
        Span<byte> bytes = stackalloc byte[WaveRecordBytes];
        stream.ReadExactly(bytes);
        return new(BinaryPrimitives.ReadSingleLittleEndian(bytes), BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]),
            BinaryPrimitives.ReadDoubleLittleEndian(bytes[8..]), BinaryPrimitives.ReadInt64LittleEndian(bytes[16..]));
    }
}
