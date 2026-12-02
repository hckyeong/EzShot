using EzShot.Core.Recording;

namespace EzShot.Infrastructure.Recording;

// 기존 응답 형식을 유지하며 실제 인코더 검사는 Rust 엔진이 수행합니다.
public sealed record FfmpegEncoderCapabilities(bool SupportsH264MediaFoundation,
    bool SupportsHardwareEncoding, IReadOnlySet<RealtimeRecordingEncoderKind> SupportedEncoders);

public enum RecordingEncoderProbeFailureKind { None, EncoderUnavailable, CommonEnvironment, Timeout, InvalidOutput }
public sealed record RecordingEncoderProbeResult(bool Success, RecordingEncoderProbeFailureKind FailureKind,
    int? ExitCode, string Output, string Stage);
