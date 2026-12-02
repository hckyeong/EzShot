using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

public readonly record struct NativeMp4Settings(uint Width, uint Height, uint FrameRateNumerator,
    uint FrameRateDenominator, uint Bitrate, ulong FrameCount, uint AudioBitrate = 192_000);

// 한 출력의 인코더·파일·전용 스레드를 소유하며 호출 중 해제를 차단합니다.
public sealed unsafe partial class NativeMp4Writer : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly int frameBytes;

    // 준비가 끝난 네이티브 기록기와 고정 프레임 크기를 함께 보관합니다.
    private NativeMp4Writer(nint pointer, int bytes) : base(true) { SetHandle(pointer); frameBytes = bytes; }

    // UI 밖에서 MP4 인코더를 열며 기존 출력 파일은 덮어쓰지 않습니다.
    public static Task<NativeMp4Writer> OpenAsync(string path, NativeMp4Settings settings,
        string? audioPath = null, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = Path.GetFullPath(path);
        if (audioPath is not null) audioPath = Path.GetFullPath(audioPath);
        return Task.Run(() => Open(path, settings, audioPath, token), token);
    }

    // 호출 완료까지 BGRA 메모리를 고정하고 준비된 한 프레임을 순서대로 기록합니다.
    public Task WriteFrameAsync(ReadOnlyMemory<byte> pixels, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        if (pixels.Length != frameBytes) throw new ArgumentException("MP4 프레임 크기가 출력 설정과 다릅니다.", nameof(pixels));
        return Task.Run(() => Write(pixels, token), token);
    }

    // 전체 프레임을 기록한 뒤 인코더 배출·파일 인덱스·파일 닫기까지 기다립니다.
    public Task FinishAsync(CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        return Task.Run(() => Finish(token), token);
    }

    // 마지막 네이티브 호출이 끝난 후 작업 스레드와 운영체제 자원을 반환합니다.
    protected override bool ReleaseHandle() => CloseNative(handle) == 0;

    // 설정·경로·취소 토큰은 네이티브 준비가 끝날 때까지 유효하게 유지합니다.
    private static NativeMp4Writer Open(string path, NativeMp4Settings settings, string? audio, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); NativeBackend.EnsureCompatible();
        int bytes = checked((int)(checked((ulong)settings.Width * settings.Height * 4)));
        var cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (char* output = path)
            fixed (char* sound = audio)
            {
                Check(OpenNative(new Settings(settings), output, (nuint)path.Length, sound, (nuint)(audio?.Length ?? 0),
                    &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation), out nint pointer), token);
                try { return new NativeMp4Writer(pointer, bytes); }
                catch { CloseNative(pointer); throw; }
            }
        }
        finally { cancellation.Free(); }
    }

    // 취소돼도 Rust가 버퍼 사용을 끝낸 뒤에만 고정을 해제합니다.
    private void Write(ReadOnlyMemory<byte> pixels, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); var cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (byte* source = pixels.Span)
                Check(WriteNative(this, source, (nuint)pixels.Length, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation)), token);
        }
        finally { cancellation.Free(); }
    }

    // 완료 응답은 파일이 닫힌 뒤 도착하여 호출자가 안전하게 최종 경로로 옮길 수 있습니다.
    private void Finish(CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); var cancellation = GCHandle.Alloc(token);
        try { Check(FinishNative(this, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation)), token); }
        finally { cancellation.Free(); }
    }

    // Windows 인코더 오류 코드를 보존하고 나머지는 공통 취소·범위 오류로 변환합니다.
    private static void Check(int status, CancellationToken token)
    {
        if (status < 0) throw new COMException($"MP4 저장 처리 실패 (0x{status:X8})", status);
        NativeBackend.Check(status, token);
    }

    // 관리 취소 상태는 진행 중인 네이티브 호출 안에서만 조회합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) =>
        ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Settings
    {
        private readonly uint width, height, numerator, denominator, bitrate, audioBitrate;
        private readonly ulong frames;
        // 기존 C ABI 정렬을 유지하면서 영상·오디오 비트레이트를 전달합니다.
        internal Settings(NativeMp4Settings value) =>
            (width, height, numerator, denominator, bitrate, audioBitrate, frames) =
            (value.Width, value.Height, value.FrameRateNumerator, value.FrameRateDenominator, value.Bitrate, value.AudioBitrate, value.FrameCount);
    }

    // 인코더 생성 ABI를 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_mp4_open")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int OpenNative(Settings settings, char* path, nuint length, char* audio, nuint audioLength,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out nint writer);

    // SafeHandle 참조를 유지하며 한 프레임을 기록합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_mp4_write")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int WriteNative(NativeMp4Writer writer, byte* pixels, nuint length,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);

    // 기록 완료 ABI를 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_mp4_finish")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int FinishNative(NativeMp4Writer writer, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);

    // 네이티브 기록기의 소유권을 반환합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_mp4_close")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CloseNative(nint writer);
}
