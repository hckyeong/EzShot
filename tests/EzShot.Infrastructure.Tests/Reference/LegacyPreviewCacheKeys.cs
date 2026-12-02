using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;

namespace EzShot.Infrastructure.Tests.Reference;

internal static class LegacyPreviewCacheKeys
{
    // 이전 제품에서 저장한 원본 경로와 메타데이터 키를 기준값으로 계산합니다.
    internal static string Preview(VideoAsset asset)
    {
        var video = new FileInfo(asset.VideoPath);
        if (!video.Exists) throw new FileNotFoundException("미리보기 원본이 없습니다.", asset.VideoPath);
        var fingerprint = $"preview-v2|{video.FullName}|{video.Length}|{video.LastWriteTimeUtc.Ticks}|{asset.Duration.Ticks}|{asset.Width}|{asset.Height}|{asset.FrameRateNumerator}/{asset.FrameRateDenominator}|{asset.AudioKind}|{asset.AudioOffset.Ticks}";
        if (asset.AudioPath is not null)
        {
            var audio = new FileInfo(asset.AudioPath);
            if (!audio.Exists) throw new FileNotFoundException("미리보기 오디오 원본이 없습니다.", asset.AudioPath);
            fingerprint += $"|{audio.FullName}|{audio.Length}|{audio.LastWriteTimeUtc.Ticks}";
        }
        return Hash(fingerprint);
    }

    // 이전 제품의 프록시 전용 버전을 기준값으로 계산합니다.
    internal static string DiskPreview(VideoAsset asset) => Hash("native-disk-preview-v1|" + Preview(asset));

    // 이전 제품이 정해진 클립 순서와 배속 표현으로 저장한 혼합 오디오 키를 계산합니다.
    internal static string Audio(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets, IReadOnlyList<VideoTimelineClip> audible)
    {
        var value = new StringBuilder("composition-audio-rust-v1|48000|stereo|gain=1|limit=.95|latency=1|")
            .Append(VideoTimelineLayout.GetDuration(project).Ticks)
            .Append('|').Append(project.Settings.PlaybackSpeed.ToString("R", CultureInfo.InvariantCulture));
        foreach (var clip in audible)
            value.Append('|').Append(Preview(assets[clip.AssetId])).Append('|').Append(clip.Start.Ticks)
                .Append('|').Append(clip.SourceIn.Ticks).Append('|').Append(clip.SourceOut.Ticks)
                .Append('|').Append(clip.PlaybackSpeed.ToString("R", CultureInfo.InvariantCulture));
        return Hash(value.ToString());
    }

    // 이전 관리 코드의 UTF-8 SHA-256 소문자 표현을 유지합니다.
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
