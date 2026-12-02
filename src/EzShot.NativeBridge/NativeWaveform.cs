using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public struct NativeWaveformRecord
{
    public long Index;
    public float Minimum, Maximum;
    public double SquareSum;
    public long Count;
}

public delegate void NativeWaveformSink(ReadOnlySpan<NativeWaveformRecord> records);

// 입력 표본과 완료 구간만 전달하고 표본별 계산·부분 프레임 상태는 Rust가 소유합니다.
public sealed unsafe partial class NativeWaveform : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "ezshot_native";
    private readonly CallbackState _callback = new();

    // 상세 구간의 표본 수 또는 요약의 예상 전체 표본 수로 집계 상태를 만듭니다.
    public NativeWaveform(bool detailed, int channels, double denominator) : base(true)
    {
        NativeBackend.EnsureCompatible();
        if (channels is < 1 or > 64 || !double.IsFinite(denominator) || denominator <= 0 || (!detailed && channels != 1))
            throw new ArgumentException("오디오 파형 집계 설정이 올바르지 않습니다.");
        NativeBackend.Check(Create((uint)channels, denominator, detailed ? 1u : 0u, out var pointer));
        SetHandle(pointer);
    }

    // 마지막 사용권을 반환할 때 고정 크기 Rust 상태를 해제합니다.
    protected override bool ReleaseHandle() => Destroy(handle) == 0;

    // 기존 PCM 호출은 공통 파일 분석으로 연결하며 표본 집계 계약을 유지합니다.
    public static Task AnalyzePcmFileAsync(string path, double start, double end, double offset, double binSeconds,
        NativeWaveformSink sink, CancellationToken token = default) => AnalyzeFileAsync(path, start, end, offset, binSeconds, sink, token);

    // 압축·PCM 원본의 시차·후행 무음 보정과 채널별 상세 집계를 Rust에서 처리합니다.
    public static Task AnalyzeFileAsync(string path, double start, double end, double offset, double binSeconds,
        NativeWaveformSink sink, CancellationToken token = default) =>
        AnalyzeFileAsync(path, new WaveRequest { Start = start, End = end, Offset = offset, BinSeconds = binSeconds }, true, sink, token);

    // 기존 1kHz 모노 진폭 방식으로 전체 요약 1024구간을 생성합니다.
    public static Task AnalyzeSummaryFileAsync(string path, double duration, double offset,
        NativeWaveformSink sink, CancellationToken token = default) =>
        AnalyzeFileAsync(path, new WaveRequest { Start = 0, End = duration, Offset = offset, BinSeconds = 1 }, false, sink, token);

    // 원본 존재와 경로를 확인한 뒤 UI 밖에서 동기 네이티브 호출을 시작합니다.
    private static Task AnalyzeFileAsync(string path, WaveRequest request, bool detailed, NativeWaveformSink sink, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(sink);
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("오디오 원본을 찾을 수 없습니다.", fullPath);
        return Task.Run(() => AnalyzeFile(fullPath, request, detailed, sink, token), token);
    }

    // 콜백과 파일 경로는 동기 작업이 반환될 때까지 유지하고 같은 예외를 복원합니다.
    private static void AnalyzeFile(string path, WaveRequest request, bool detailed, NativeWaveformSink sink, CancellationToken token)
    {
        NativeBackend.EnsureCompatible();
        token.ThrowIfCancellationRequested();
        var state = new CallbackState { Sink = sink, Token = token };
        var callback = GCHandle.Alloc(state);
        try
        {
            int status;
            fixed (char* text = path) status = AnalyzeNative(text, (nuint)path.Length, request, detailed ? 1u : 0u, &Emit, &IsCancelled, (nuint)GCHandle.ToIntPtr(callback));
            state.Error?.Throw();
            if (status == 2) throw new InvalidDataException("오디오 원본 또는 요청 구간이 올바르지 않습니다.");
            if (status < 0) throw new IOException($"오디오 원본 읽기 실패 (0x{status:X8})", Marshal.GetExceptionForHR(status));
            NativeBackend.Check(status, token);
        }
        finally { callback.Free(); }
    }

    // 한 번에 64KiB 이하를 빌려주며 완료 구간은 호출이 끝나기 전에 동기 전달합니다.
    public void Append(ReadOnlySpan<byte> bytes, NativeWaveformSink sink, CancellationToken token = default, bool finish = false)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (bytes.Length > 65_536) throw new ArgumentOutOfRangeException(nameof(bytes));
        token.ThrowIfCancellationRequested();
        lock (_callback)
        {
            if (_callback.Active) throw new InvalidOperationException("파형 결과 콜백에서 같은 집계 작업을 다시 호출할 수 없습니다.");
            _callback.Active = true;
            _callback.Sink = sink;
            _callback.Token = token;
            GCHandle callback = default;
            try
            {
                callback = GCHandle.Alloc(_callback);
                int status;
                fixed (byte* input = bytes)
                    status = Push(this, input, (nuint)bytes.Length, finish ? 1u : 0u, &Emit, &IsCancelled, (nuint)GCHandle.ToIntPtr(callback));
                _callback.Error?.Throw();
                if (status == 2) throw new InvalidDataException("오디오 파형 표본 또는 집계 상태가 올바르지 않습니다.");
                NativeBackend.Check(status, token);
            }
            finally
            {
                if (callback.IsAllocated) callback.Free();
                _callback.Sink = null;
                _callback.Token = default;
                _callback.Error = null;
                _callback.Active = false;
            }
        }
    }

    // 현재 호출의 수신 함수·취소·예외만 보관하며 비동기 작업으로 넘기지 않습니다.
    private sealed class CallbackState
    {
        public NativeWaveformSink? Sink { get; set; }
        public CancellationToken Token { get; set; }
        public ExceptionDispatchInfo? Error { get; set; }
        public bool Active { get; set; }
    }

    // 콜백에서 발생한 관리 예외를 저장하고 Rust 호출 경계가 반환된 뒤 다시 던집니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int Emit(nuint context, NativeWaveformRecord* records, nuint count)
    {
        var state = (CallbackState)GCHandle.FromIntPtr((nint)context).Target!;
        try
        {
            state.Token.ThrowIfCancellationRequested();
            state.Sink!(new ReadOnlySpan<NativeWaveformRecord>(records, checked((int)count)));
            return 0;
        }
        catch (Exception error) { state.Error = ExceptionDispatchInfo.Capture(error); return 4; }
    }

    // 처리 중인 고정 입력의 경계에서도 취소 토큰을 확인합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) => ((CallbackState)GCHandle.FromIntPtr((nint)context).Target!).Token.IsCancellationRequested ? 1 : 0;

    // 고정 크기 상태를 생성하며 실패 시 빈 포인터를 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_wave_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int Create(uint channels, double denominator, uint detailed, out nint pointer);

    // SafeHandle의 최종 해제를 Rust에 전달합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_wave_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int Destroy(nint pointer);

    // 콜백과 입력 포인터는 동기 호출 중에만 유효하며 Rust가 보관하지 않습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_wave_push")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int Push(NativeWaveform state, byte* input, nuint length, uint finish,
        delegate* unmanaged[Cdecl]<nuint, NativeWaveformRecord*, nuint, int> emit,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveRequest { public double Start, End, Offset, BinSeconds; }

    // 파일 기반 압축·PCM 분석은 입력·집계·취소 처리를 Rust 안에서 끝냅니다.
    [LibraryImport(Library, EntryPoint = "ezshot_wave_file")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AnalyzeNative(char* path, nuint length, WaveRequest request, uint detailed,
        delegate* unmanaged[Cdecl]<nuint, NativeWaveformRecord*, nuint, int> emit,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);
}
