using EzShot.Core.VideoLibrary;

namespace EzShot.Infrastructure.Tests.Reference;

internal static class LegacyWaveformArguments
{
    // 별도 오디오 시차를 반영한 파형 추출 명령을 셸 인용 없이 구성한다.
    internal static IReadOnlyList<string> BuildWaveformArguments(VideoAsset asset)
    {
        var input = asset.AudioKind == VideoAudioKind.Sidecar ? asset.AudioPath! : asset.VideoPath;
        var filter = "asetpts=PTS-STARTPTS,";
        if (asset.AudioKind == VideoAudioKind.Sidecar && asset.AudioOffset > TimeSpan.Zero)
            filter += "adelay=" + Number(asset.AudioOffset.TotalMilliseconds) + ":all=1,";
        else if (asset.AudioKind == VideoAudioKind.Sidecar && asset.AudioOffset < TimeSpan.Zero)
            filter += "atrim=start=" + Number(-asset.AudioOffset.TotalSeconds) + ",asetpts=PTS-STARTPTS,";
        // 고주파 음성이 1kHz 다운샘플링에서 사라지지 않도록 진폭을 정류한 뒤 축소한다.
        filter += "atrim=duration=" + Number(asset.Duration.TotalSeconds) + ",aformat=channel_layouts=mono,aeval=abs(val(0)),aresample=1000";
        return ["-hide_banner", "-loglevel", "error", "-nostdin", "-i", input, "-map", "0:a:0", "-vn", "-af", filter,
            "-ac", "1", "-ar", "1000", "-c:a", "pcm_f32le", "-f", "f32le", "pipe:1"];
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

    // 이전 필터 인수의 소수점 표현을 비교용으로 보존합니다.
    private static string Number(double value) => value.ToString("0.############", System.Globalization.CultureInfo.InvariantCulture);
}
