using EzShot.Core.Recording;
using EzShot.Infrastructure.Recording;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class NativeRuntimeBoundaryTests
{
    // 제품 어셈블리에는 외부 FFmpeg 실행기와 이전 명령 생성기가 남지 않아야 합니다.
    [Fact]
    public void ProductAssembliesExcludeExternalFfmpegImplementation()
    {
        var infrastructure = typeof(NativeScreenRecorder).Assembly;
        foreach (var name in new[] { "FfmpegScreenRecorder", "FfmpegRecordingSession", "FfmpegEncoderCapabilityProbe",
                     "FfmpegProcessRunner", "FfmpegProgressParser", "FfmpegMediaMetadataParser" })
            Assert.Null(infrastructure.GetType("EzShot.Infrastructure.Recording." + name));
        var core = typeof(RealtimeRecordingEncoderKind).Assembly;
        Assert.Null(core.GetType("EzShot.Core.Recording.FfmpegCommandBuilder"));
        Assert.Null(core.GetType("EzShot.Core.Recording.RealtimeRecordingFfmpegArgsBuilder"));
        Assert.Equal(infrastructure, typeof(FfmpegRecordedSegment).Assembly);
        Assert.Equal(infrastructure, typeof(RecordingEncoderProbeResult).Assembly);
    }
}
