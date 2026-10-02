using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Core.Tests.Recording;

public sealed class RecordingEncoderSelectionPolicyTests
{
    // 최초 후보 순서와 기억값 우선 및 제외 동작을 검증합니다.
    [Fact]
    public void Candidates_PreserveFixedOrderAndPreference()
    {
        Assert.Equal(new[] { RealtimeRecordingEncoderKind.NvidiaH264, RealtimeRecordingEncoderKind.AmdH264,
            RealtimeRecordingEncoderKind.IntelQuickSyncH264, RealtimeRecordingEncoderKind.MediaFoundationH264 },
            RecordingEncoderSelectionPolicy.GetCandidates());
        Assert.Equal(new[] { RealtimeRecordingEncoderKind.MediaFoundationH264, RealtimeRecordingEncoderKind.NvidiaH264,
            RealtimeRecordingEncoderKind.IntelQuickSyncH264 }, RecordingEncoderSelectionPolicy.GetCandidates(
                RealtimeRecordingEncoderKind.MediaFoundationH264, new HashSet<RealtimeRecordingEncoderKind> { RealtimeRecordingEncoderKind.AmdH264 }));
    }

    // 홀수 크기 검사에서도 실제 녹화와 같은 출력 옵션을 사용합니다.
    [Fact]
    public void Probe_SharesOutputAndExplicitSoftwareSetting()
    {
        var rect = new ScreenRect(0, 0, 1919, 1079);
        var options = RealtimeRecordingProfilePolicy.CreateOptionsForEncoder(rect, 60, RecordingQualityProfile.HighQuality,
            RealtimeRecordingEncoderKind.MediaFoundationH264);
        var probe = RealtimeRecordingFfmpegArgsBuilder.BuildProbe("probe.mkv", rect, options);
        var recording = RealtimeRecordingFfmpegArgsBuilder.Build("probe.mkv", rect, false, options);
        Assert.False(options.UseHardwareEncoding);
        Assert.Contains("-hw_encoding 0", probe);
        Assert.Contains("testsrc2=size=1919x1079:rate=60", probe);
        Assert.Equal(recording[recording.IndexOf("-vf", StringComparison.Ordinal)..], probe[probe.IndexOf("-vf", StringComparison.Ordinal)..]);
    }
}
