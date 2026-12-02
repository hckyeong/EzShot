using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct NativeTranscodeSettings(uint Width, uint Height, uint FrameRateNumerator, uint FrameRateDenominator,
    uint VideoBitrate, uint AudioBitrate, uint Format, uint PaletteColors, long StartTicks, long EndTicks, double Speed);
[StructLayout(LayoutKind.Sequential)]
public readonly record struct NativeTranscodeResult(ulong Frames, long DurationTicks, uint Width, uint Height);
public readonly record struct NativeTranscodeProgress(long DurationTicks, ulong Completed, ulong Total);

public static partial class NativeMediaTranscoder
{
    // 오디오와 영상이 동일한 정수 출력 프레임 길이를 사용하도록 Rust 계획을 먼저 조회합니다.
    public static NativeTranscodeResult Plan(NativeTranscodeSettings settings)
    {
        NativeBackend.EnsureCompatible();
        NativeBackend.Check(PlanNative(settings, out var result), default);
        return result;
    }
    private sealed record State(Action<NativeTranscodeProgress>? Progress, CancellationToken Token)
    {
        internal ExceptionDispatchInfo? Error;
    }

    // 프레임별 관리 코드 왕복 없이 Rust에 전체 변환 작업과 진행·취소 통로를 전달합니다.
    public static Task<NativeTranscodeResult> TranscodeAsync(string input, string output, NativeTranscodeSettings settings,
        string? audio = null, Action<NativeTranscodeProgress>? progress = null, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input); ArgumentException.ThrowIfNullOrWhiteSpace(output);
        input = Path.GetFullPath(input); output = Path.GetFullPath(output);
        if (audio is not null) audio = Path.GetFullPath(audio);
        return Task.Run(() => Transcode(input, output, settings, audio, progress, token), token);
    }

    // 동기 네이티브 호출이 파일과 원본 디코더를 닫을 때까지 경로·콜백 상태를 유지합니다.
    private static unsafe NativeTranscodeResult Transcode(string input, string output, NativeTranscodeSettings settings,
        string? audio, Action<NativeTranscodeProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); NativeBackend.EnsureCompatible();
        var state = new State(progress, token); var handle = GCHandle.Alloc(state);
        try
        {
            fixed (char* source = input) fixed (char* target = output) fixed (char* sound = audio)
            {
                int status = TranscodeNative(settings, source, (nuint)input.Length, target, (nuint)output.Length,
                    sound, (nuint)(audio?.Length ?? 0), &Progress, &Cancelled, (nuint)GCHandle.ToIntPtr(handle), out var result);
                state.Error?.Throw();
                if (status < 0) throw new COMException($"영상 변환 실패 (0x{status:X8})", status);
                NativeBackend.Check(status, token);
                return result;
            }
        }
        finally { handle.Free(); }
    }

    // 진행 알림 예외는 네이티브 경계를 넘지 않고 정리 뒤 관리 호출자에게 전달합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Progress(long duration, ulong completed, ulong total, nuint context)
    {
        var state = (State)GCHandle.FromIntPtr((nint)context).Target!;
        try { state.Progress?.Invoke(new(duration, completed, total)); return 0; }
        catch (Exception error) { state.Error = ExceptionDispatchInfo.Capture(error); return 4; }
    }

    // 디코딩·인코딩·팔레트 처리 중에도 같은 취소 토큰을 조회합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Cancelled(nuint context) => ((State)GCHandle.FromIntPtr((nint)context).Target!).Token.IsCancellationRequested ? 1 : 0;

    // 미디어 파일을 열지 않고 출력 크기·프레임 수를 검증합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_media_transcode_plan")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int PlanNative(NativeTranscodeSettings settings, out NativeTranscodeResult result);

    // 버전이 고정된 설정·결과 구조와 절대 경로로 단일 변환 ABI를 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_media_transcode")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe partial int TranscodeNative(NativeTranscodeSettings settings, char* input, nuint inputLength,
        char* output, nuint outputLength, char* audio, nuint audioLength,
        delegate* unmanaged[Cdecl]<long, ulong, ulong, nuint, int> progress,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out NativeTranscodeResult result);
}
