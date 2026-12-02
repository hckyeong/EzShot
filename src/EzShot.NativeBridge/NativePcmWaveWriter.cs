using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

public sealed unsafe partial class NativePcmWaveWriter : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "ezshot_native";
    public int Channels { get; }

    // 기존 파일을 덮어쓰지 않는 임시 WAV를 만들고 Rust 기록기의 수명을 소유합니다.
    public NativePcmWaveWriter(string pendingPath, int sampleRate, int channels, uint channelMask = 0,
        bool floatSamples = false, CancellationToken token = default) : base(true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pendingPath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        NativeBackend.EnsureCompatible(); token.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(pendingPath);
        var cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (char* text = path)
            {
                Check(Create(text, (nuint)path.Length, (uint)sampleRate, (uint)channels, channelMask,
                    floatSamples ? 32u : 16u, out var pointer, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation)), token);
                SetHandle(pointer); Channels = channels;
            }
        }
        finally { cancellation.Free(); }
    }

    // 원본 실수 버퍼를 호출 동안만 고정하고 파일 변환과 쓰기는 Rust에 위임합니다.
    public void Write(ReadOnlySpan<float> samples, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (samples.Length % Channels != 0) throw new ArgumentException("완전한 채널 프레임 단위로 기록해야 합니다.");
        var cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (float* input = samples)
                Check(WriteNative(this, input, (nuint)samples.Length, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation)), token);
        }
        finally { cancellation.Free(); }
    }

    // 헤더 길이와 파일 버퍼를 확정한 뒤 표본 프레임 수를 반환하며 게시 전 Dispose가 필요합니다.
    public long Finish(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested(); var cancellation = GCHandle.Alloc(token);
        try
        {
            Check(FinishNative(this, out var frames, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation)), token);
            return checked((long)frames);
        }
        finally { cancellation.Free(); }
    }

    // 완료 여부와 무관하게 파일을 닫으며 미완료 임시 파일의 삭제는 작업 폴더 소유자가 처리합니다.
    protected override bool ReleaseHandle() => Destroy(handle) == 0;

    // 파일 오류 번호를 보존하고 데이터 검증·취소 오류를 별도로 전달합니다.
    private static void Check(int status, CancellationToken token)
    {
        if (status < 0) throw new IOException($"오디오 파일 기록 실패 (0x{status:X8}): {Marshal.GetExceptionForHR(status)?.Message}", status);
        NativeBackend.Check(status, token);
    }

    // 현재 동기 호출에서만 취소 상태를 조회합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) => ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    // UTF-16 경로와 PCM 형식을 검증하여 새 출력 핸들을 생성합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_pcm_wave_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int Create(char* path, nuint length, uint rate, uint channels, uint mask, uint bits,
        out nint pointer, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);

    // 안전 핸들을 유지하며 호출자의 실수 표본을 전달합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_pcm_wave_write")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int WriteNative(NativePcmWaveWriter writer, float* samples, nuint length,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);

    // 최종 파일 길이와 표본 수를 확정합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_pcm_wave_finish")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int FinishNative(NativePcmWaveWriter writer, out ulong frames,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);

    // 파일 핸들과 제한된 출력 버퍼를 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_pcm_wave_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int Destroy(nint writer);
}
