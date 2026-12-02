using System.Globalization;
using System.Text;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;

namespace EzShot.Infrastructure.Tests.VideoEditing;

// 이전 오디오 명령 생성은 호환 비교 검사에서만 사용합니다.
internal static class LegacyCompositionAudio
{
    // 최대 네 원본과 앞 배치의 부동소수 합산을 열어 클리핑 없는 전체 시간축을 만든다.
    internal static IReadOnlyList<string> BuildBatch(VideoTimelineProject project,
        IReadOnlyDictionary<Guid, VideoAsset> assets, IReadOnlyList<VideoTimelineClip> clips, string? previous, string output)
    {
        var duration = VideoTimelineLayout.GetDuration(project);
        var args = CommonArguments();
        var graph = new StringBuilder();
        var labels = new StringBuilder();
        var input = 0;
        if (previous is not null)
        {
            args.AddRange(["-i", previous]);
            labels.Append("[0:a:0]");
            input++;
        }
        foreach (var clip in clips)
        {
            var asset = assets[clip.AssetId];
            var offset = asset.AudioKind == VideoAudioKind.Sidecar ? asset.AudioOffset.TotalSeconds : 0;
            var sourceStart = clip.SourceIn.TotalSeconds - offset;
            var length = (clip.SourceOut - clip.SourceIn).TotalSeconds;
            var lead = Math.Min(length, Math.Max(0, -sourceStart));
            var hasRange = lead < length;
            args.AddRange(["-ss", Number(hasRange ? Math.Max(0, sourceStart) : 0), "-t", Number(hasRange ? length - lead : .001),
                "-i", asset.AudioKind == VideoAudioKind.Sidecar ? asset.AudioPath! : asset.VideoPath]);
            var label = "a" + input;
            graph.Append('[').Append(input).Append(":a:0]asetpts=PTS-STARTPTS,aresample=48000,")
                .Append("aformat=sample_fmts=fltp:channel_layouts=stereo,");
            // 오디오와 겹치지 않는 구간도 입력 스트림을 검증하고 그 구간 전체를 무음으로 만든다.
            if (!hasRange) graph.Append("volume=0,");
            graph.Append("apad,atrim=duration=").Append(Number(hasRange ? length - lead : length))
                .Append(",asetpts=N/SR/TB[raw").Append(input).Append("];");
            if (hasRange && lead > 0)
                graph.Append("anullsrc=r=48000:cl=stereo,atrim=end_sample=").Append(AudioSample(lead))
                    .Append(",asetpts=N/SR/TB[lead").Append(input).Append("];[lead").Append(input)
                    .Append("][raw").Append(input).Append("]concat=n=2:v=0:a=1,");
            else graph.Append("[raw").Append(input).Append(']');
            var startSample = AudioSample(VideoTimelineLayout.GetClipStart(project, clip).TotalSeconds);
            var endSample = AudioSample(VideoTimelineLayout.GetClipEnd(project, clip).TotalSeconds);
            var speed = VideoTimelineLayout.GetEffectiveSpeed(project, clip);
            graph.Append(speed == 1 ? "" : BuildTempoFilter(speed)).Append("apad,atrim=end_sample=")
                .Append(endSample - startSample).Append(",asetpts=N/SR/TB[sped").Append(input).Append("];");
            // 긴 시작 여백은 지연 버퍼 대신 순차 생성하는 무음 스트림으로 연결한다.
            if (startSample > 0)
                graph.Append("anullsrc=r=48000:cl=stereo,atrim=end_sample=").Append(startSample)
                    .Append(",asetpts=N/SR/TB[silence").Append(input).Append("];[silence").Append(input)
                    .Append("][sped").Append(input).Append("]concat=n=2:v=0:a=1,");
            else graph.Append("[sped").Append(input).Append(']');
            graph.Append("apad,asetpts=N/SR/TB,atrim=end_sample=").Append(AudioSample(duration.TotalSeconds))
                .Append('[').Append(label).Append("]; ");
            labels.Append('[').Append(label).Append(']');
            input++;
        }
        // 샘플 수로 시각을 다시 계산하여 지연된 첫 입력의 타임스탬프로 합산이 조기 종료되거나 무한 패딩되는 일을 막는다.
        graph.Append(labels).Append("amix=inputs=").Append(input).Append(":normalize=0:duration=longest:dropout_transition=0,")
            .Append("asetpts=N/SR/TB,atrim=duration=").Append(Number(duration.TotalSeconds)).Append("[mix]");
        args.AddRange(["-filter_complex", graph.ToString(), "-map", "[mix]", "-vn", "-c:a", "pcm_f32le", "-ar", "48000", "-ac", "2", output]);
        return args;
    }

    // 오디오 경계를 같은 48kHz 샘플 격자로 변환한다.
    private static long AudioSample(double seconds) => checked((long)Math.Round(seconds * 48000, MidpointRounding.AwayFromZero));

    // 오디오 속도를 음정 유지 필터의 안정 범위 안에서 여러 단계로 분해한다.
    private static string BuildTempoFilter(double speed)
    {
        var builder = new StringBuilder();
        while (speed > 2) { builder.Append("atempo=2,"); speed /= 2; }
        while (speed < .5) { builder.Append("atempo=0.5,"); speed /= .5; }
        builder.Append("atempo=").Append(Number(speed)).Append(',');
        return builder.ToString();
    }

    // 기준 실행 파일의 인수 순서를 보존합니다.
    private static List<string> CommonArguments() => ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-progress", "pipe:1", "-nostats"];
    // 이전 경로와 같은 소수점 형식으로 필터 인수를 만듭니다.
    private static string Number(double value) => value.ToString("0.############", CultureInfo.InvariantCulture);
}
