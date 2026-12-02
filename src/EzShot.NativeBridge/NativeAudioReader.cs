using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public struct NativeAudioInfo
{
    public uint SampleRate, Channels, ChannelMask, Reserved;
    public long DurationTicks, TotalFrames;
}
public readonly record struct NativeAudioBlock(long StartFrame, int FrameCount);

// Rust의 원본 오디오 작업자와 파일 수명을 하나의 안전 핸들로 소유합니다.
public sealed unsafe partial class NativeAudioReader : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "ezshot_native";
    public NativeAudioInfo Info { get; }

    // 준비가 끝난 핸들만 연결하고 형식 정보는 변경하지 않습니다.
    private NativeAudioReader(nint pointer, NativeAudioInfo info) : base(true) { SetHandle(pointer); Info = info; }

    // 로컬 원본을 검증하고 UI를 막지 않는 Rust 작업자에서 오디오 디코더를 준비합니다.
    public static Task<NativeAudioReader> OpenAsync(string path, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.Contains('\0')) throw new ArgumentException("오디오 경로에 널 문자를 사용할 수 없습니다.", nameof(path));
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("오디오 원본을 찾을 수 없습니다.", fullPath);
        return Task.Run(() => Open(fullPath, token), token);
    }

    // 표본은 채널이 교차된 float 배열이며 탐색 위치는 채널 프레임 단위입니다.
    public Task<NativeAudioBlock> ReadAsync(Memory<float> output, long? sourceFrame = null, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        if (sourceFrame < 0) throw new ArgumentOutOfRangeException(nameof(sourceFrame));
        if (output.Length is < 1 or > 262144 || output.Length % Info.Channels != 0)
            throw new ArgumentException("오디오 버퍼 길이가 채널 수 또는 허용 범위와 맞지 않습니다.", nameof(output));
        return Task.Run(() => Read(output, sourceFrame, token), token);
    }

    // 마지막 네이티브 호출 뒤 디코더와 작업 스레드를 종료합니다.
    protected override bool ReleaseHandle() => CloseNative(handle) == 0;

    // 준비가 성공한 뒤 취소·관리 객체 생성 실패에도 반환되지 않은 핸들을 정리합니다.
    private static NativeAudioReader Open(string path, CancellationToken token)
    {
        NativeBackend.EnsureCompatible();
        token.ThrowIfCancellationRequested();
        var cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (char* text = path)
            {
                Check(OpenNative(text, (nuint)path.Length, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation), out var pointer, out var info), token);
                try { return new NativeAudioReader(pointer, info); }
                catch { CloseNative(pointer); throw; }
            }
        }
        finally { cancellation.Free(); }
    }

    // 출력 버퍼를 고정하고 실제 읽기 완료까지 취소 토큰의 소유권을 유지합니다.
    private NativeAudioBlock Read(Memory<float> output, long? sourceFrame, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (float* buffer = output.Span)
            {
                Check(ReadNative(this, sourceFrame ?? -1, buffer, (nuint)output.Length, &IsCancelled,
                    (nuint)GCHandle.ToIntPtr(cancellation), out var info), token);
                return new(info.StartFrame, checked((int)info.Frames));
            }
        }
        finally { cancellation.Free(); }
    }

    // 운영체제 실패 코드를 보존하고 Rust의 공통 오류·취소를 관리 예외로 변환합니다.
    private static void Check(int status, CancellationToken token)
    {
        if (status < 0) throw new COMException($"Windows 오디오 처리 실패 (0x{status:X8}): {Marshal.GetExceptionForHR(status)?.Message}", status);
        if (status == 2) throw new InvalidDataException("오디오 원본 구조 또는 표본 범위가 올바르지 않습니다.");
        NativeBackend.Check(status, token);
    }

    // 호출 중에만 유효한 취소 토큰을 조회합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) => ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct BlockInfo { public long StartFrame; public uint Frames, Reserved; }

    // 지속 오디오 디코더를 열고 원본 채널 정보를 받습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_audio_open")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int OpenNative(char* path, nuint length, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context,
        out nint pointer, out NativeAudioInfo info);

    // 안전 핸들을 임대하는 동안만 원본을 읽고 출력 배열에 기록합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_audio_read")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ReadNative(NativeAudioReader reader, long frame, float* output, nuint capacity,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out BlockInfo info);

    // 최종 해제를 Rust 작업자에 전달합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_audio_close")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CloseNative(nint pointer);
}
