namespace EzShot.Infrastructure.Recording;

public sealed record FfmpegRecordingCompletion(
    int ExitCode,
    bool HasOutputFrames,
    string StandardError,
    bool Unexpected)
{
    public bool OutputStateUncertain { get; init; }
    public uint? NativeFailureStage { get; init; }
}

public sealed class FfmpegRecordingStartupException : InvalidOperationException
{
    // 시작 실패의 재시도 가능 여부와 원본 보존 근거를 전달합니다.
    public FfmpegRecordingStartupException(string message, string failureKind, string stage,
        int? exitCode, string standardError, bool hasOutputFrames,
        bool canRetryWithAnotherEncoder, bool preserveOutput) : base(message)
    {
        FailureKind = failureKind;
        Stage = stage;
        ExitCode = exitCode;
        StandardError = standardError;
        HasOutputFrames = hasOutputFrames;
        CanRetryWithAnotherEncoder = canRetryWithAnotherEncoder;
        PreserveOutput = preserveOutput;
    }

    public string FailureKind { get; }
    public string Stage { get; }
    public int? ExitCode { get; }
    public string StandardError { get; }
    public bool HasOutputFrames { get; }
    public bool CanRetryWithAnotherEncoder { get; }
    public bool PreserveOutput { get; }

    // 네이티브 오류는 명시적 단계로, 기존 프로세스 오류는 알려진 진단으로 재시도를 판정합니다.
    internal static FfmpegRecordingStartupException FromCompletion(FfmpegRecordingCompletion completion)
    {
        if (completion.NativeFailureStage is { } stage)
        {
            var nativeRetry = stage == 2 && !completion.HasOutputFrames && !completion.OutputStateUncertain;
            return new FfmpegRecordingStartupException(completion.StandardError,
                nativeRetry ? "EncoderInitialization" : "NativeRecording", "Startup", completion.ExitCode,
                completion.StandardError, completion.HasOutputFrames, nativeRetry, !nativeRetry);
        }
        var error = completion.StandardError;
        var forbidden = ContainsAny(error, "Permission denied", "Access is denied", "No space left",
            "Disk quota", "Input/output error", "Error opening input", "Could not open input",
            "Failed to open input", "Failed to capture", "Can't find window", "Could not find window",
            "Error reading", "Error writing", "av_interleaved_write_frame", "Error muxing");
        var encoder = ContainsAny(error, "Error while opening encoder", "Error initializing output stream",
            "Error opening encoder", "Unknown encoder", "No capable devices found", "No NVENC capable devices",
            "Cannot load nvcuda", "Cannot load nvEncodeAPI", "Driver does not support the required nvenc",
            "Failed to initialise AMF", "Failed to initialize AMF", "Error creating a MFX session",
            "No device available for encoder", "Could not write header");
        var retry = !completion.HasOutputFrames && !completion.OutputStateUncertain && !forbidden && encoder;
        return new FfmpegRecordingStartupException(
            $"FFmpeg 녹화가 종료 코드 {completion.ExitCode}(으)로 실패했습니다.\n{error}".TrimEnd(),
            retry ? "EncoderInitialization" : "Unknown", "Startup", completion.ExitCode,
            error, completion.HasOutputFrames, retry, !retry);
    }

    // 대소문자에 관계없이 알려진 오류 문구를 검사합니다.
    private static bool ContainsAny(string value, params string[] patterns) =>
        patterns.Any(pattern => value.Contains(pattern, StringComparison.OrdinalIgnoreCase));
}
