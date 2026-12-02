using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.VideoEditing;

public sealed partial class VideoTimelineMediaService
{
    private const long WaveCacheBudget = 256L * 1024 * 1024;
    internal Func<VideoAsset, double, double, double, Action<long, WaveAccumulator>, CancellationToken, Task>? WaveformDecoder { get; init; }

    // 자산과 요청을 연결하고 Rust가 계산한 화면 열을 공개 DTO로 반환합니다.
    public async Task<VideoWaveformSlice> GetWaveformSliceAsync(VideoAsset asset, VideoWaveformRequest request, CancellationToken token = default)
    {
        asset.Validate();
        if (request.AssetId != asset.Id) throw new ArgumentException("파형 요청 범위가 올바르지 않습니다.");
        var audioPath = asset.AudioKind switch
        {
            VideoAudioKind.None => null,
            VideoAudioKind.Sidecar => asset.AudioPath,
            _ => asset.VideoPath
        };
        var decoder = WaveformDecoder;
        var bins = await NativeWaveformTiles.ReadAsync(_cacheRoot, audioPath,
            asset.AudioKind == VideoAudioKind.Sidecar ? asset.AudioOffset.TotalSeconds : 0,
            asset.Duration.TotalSeconds, request.StartSeconds, request.EndSeconds, request.Columns, request.Detailed,
            () => BuildPreviewKey(asset),
            decoder is null ? null : (start, end, resolution, sink) =>
                DecodeInjectedWave(decoder, asset, start, end, resolution, sink, token), token).ConfigureAwait(false);
        return new(request, Array.ConvertAll(bins, value => new VideoWaveformBin(value.Minimum, value.Maximum, value.Rms)));
    }

    // 내부 호출의 테스트용 예산과 보호 경로를 Rust 타일 캐시에 전달합니다.
    internal void TrimWaveCache(long reserve, string target, long byteLimit = WaveCacheBudget) =>
        NativeWaveformTiles.Trim(_cacheRoot, target, reserve, byteLimit);

    // 기존 비동기 디코더 주입 계약을 유지하며 완료 구간만 고정 크기 묶음으로 전달합니다.
    private static void DecodeInjectedWave(
        Func<VideoAsset, double, double, double, Action<long, WaveAccumulator>, CancellationToken, Task> decoder,
        VideoAsset asset, double start, double end, double resolution, NativeWaveformSink sink, CancellationToken token)
    {
        var buffer = new NativeWaveformRecord[256];
        var count = 0;
        decoder(asset, start, end, resolution, (index, value) =>
        {
            buffer[count++] = new()
            {
                Index = index, Minimum = value.Minimum, Maximum = value.Maximum, SquareSum = value.SquareSum, Count = value.Count
            };
            if (count == buffer.Length)
            {
                sink(buffer);
                count = 0;
            }
        }, token).GetAwaiter().GetResult();
        if (count != 0) sink(buffer.AsSpan(0, count));
    }

    internal readonly record struct WaveAccumulator(float Minimum = 0, float Maximum = 0, double SquareSum = 0, long Count = 0)
    {
        // 주입 디코더의 표본 하나를 Rust 누적기로 전달합니다.
        public WaveAccumulator Add(float sample) => FromNative(NativeWaveformTiles.Add(ToNative(), sample));

        // 테스트와 제품에서 같은 Rust 구간 병합을 사용합니다.
        public WaveAccumulator Merge(WaveAccumulator other) => FromNative(NativeWaveformTiles.Merge(ToNative(), other.ToNative()));

        // 화면 표시용 진폭과 RMS를 Rust 결과에서 옮깁니다.
        public VideoWaveformBin ToBin()
        {
            var value = NativeWaveformTiles.ToBin(ToNative());
            return new(value.Minimum, value.Maximum, value.Rms);
        }

        // 관리 테스트의 누적 구조를 네이티브 인수로 옮깁니다.
        private NativeWaveformStatistics ToNative() => new(Minimum, Maximum, SquareSum, Count);

        // 네이티브 누적 결과를 기존 관리 테스트 구조로 옮깁니다.
        private static WaveAccumulator FromNative(NativeWaveformStatistics value) =>
            new(value.Minimum, value.Maximum, value.SquareSum, value.Count);
    }
}
