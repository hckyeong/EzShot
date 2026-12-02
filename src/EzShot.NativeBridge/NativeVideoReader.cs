using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public struct NativeMediaInfo
{
    public uint Width, Height, FrameRateNumerator, FrameRateDenominator;
    public long DurationTicks;
    public uint PixelAspectNumerator, PixelAspectDenominator;
    // Windows 원본 회전 속성의 규약이며 표시 시 이 각도만큼 시계 방향으로 보정합니다.
    public uint Rotation;
    public uint HasAudio;
}

// 출력 프레임 번호와 원본 시간 변환을 Rust의 32바이트 요청 규약으로 전달합니다.
[StructLayout(LayoutKind.Sequential)]
public struct NativeFrameRequest
{
    public long Frame;
    public double OriginTicks, Speed;
    public uint FrameRateNumerator, FrameRateDenominator;
}
public readonly record struct NativeVideoFrame(long TimestampTicks, long DurationTicks, int ByteCount);

// 원본 하나의 Rust 디코더를 소유하고 호출 중 해제되지 않도록 보호합니다.
public sealed unsafe partial class NativeVideoReader : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "ezshot_native";
    public NativeMediaInfo Info { get; }
    public int FrameByteCount => checked((int)(Info.Width * Info.Height * 4));

    // 검증된 Rust 핸들과 같은 원본의 고정 메타데이터를 묶습니다.
    private NativeVideoReader(nint pointer, NativeMediaInfo info) : base(true)
    { SetHandle(pointer); Info = info; }

    // UI 스레드를 막지 않고 원본의 메타데이터만 조회합니다.
    public static Task<NativeMediaInfo> ProbeAsync(string path, CancellationToken token = default)
    {
        path = ValidatePath(path);
        return Task.Run(() => Probe(path, token, false), token);
    }

    // 가져오기와 목록에는 오디오를 포함한 파일 전체 길이를 조회합니다.
    public static Task<NativeMediaInfo> ReadMetadataAsync(string path, CancellationToken token = default)
    {
        path = ValidatePath(path);
        return Task.Run(() => Probe(path, token, true), token);
    }

    // UI의 COM 모드를 바꾸지 않고 전용 Rust 작업 스레드에서 디코더를 엽니다.
    public static Task<NativeVideoReader> OpenAsync(string path, CancellationToken token = default)
    {
        path = ValidatePath(path);
        return Task.Run(() => Open(path, token), token);
    }

    // 취소가 완료될 때까지 출력 메모리를 소유한 상태로 프레임을 읽습니다.
    public Task<NativeVideoFrame?> ReadFrameAsync(Memory<byte> pixels, long? ticks = null, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        if (ticks < 0) throw new ArgumentOutOfRangeException(nameof(ticks));
        if (pixels.Length < FrameByteCount) throw new ArgumentException("프레임 출력 버퍼가 너무 작습니다.", nameof(pixels));
        return Task.Run(() => Read(pixels, ticks, token), token);
    }

    // 미리보기 FPS와 배속에 맞는 원본 프레임을 선택하고 반복 표본의 색 변환을 재사용합니다.
    public Task<NativeVideoFrame?> SampleFrameAsync(Memory<byte> pixels, NativeFrameRequest request, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        if (request.Frame < 0 || !double.IsFinite(request.OriginTicks) || !double.IsFinite(request.Speed) ||
            request.Speed <= 0 || request.FrameRateNumerator == 0 || request.FrameRateDenominator == 0)
            throw new ArgumentOutOfRangeException(nameof(request));
        if (pixels.Length < FrameByteCount) throw new ArgumentException("프레임 출력 버퍼가 너무 작습니다.", nameof(pixels));
        return Task.Run(() => Read(pixels, null, token, request), token);
    }
    // 현재 출력 시각의 원본을 선택하고 원본 YUV에서 요청한 표시 크기를 준비합니다.
    public Task<NativeVideoFrame?> RenderFrameAsync(Memory<byte> pixels, NativeFrameRequest request, NativeRasterTransform transform, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(IsClosed,this);
        if (request.Frame<0 || !double.IsFinite(request.OriginTicks) || !double.IsFinite(request.Speed) ||
            request.Speed<=0 || request.FrameRateNumerator==0 || request.FrameRateDenominator==0)
            throw new ArgumentOutOfRangeException(nameof(request));
        int bytes=new NativeRasterLayout(checked((int)transform.Width),checked((int)transform.Height),checked((int)transform.Stride),NativePixelAlpha.Premultiplied).ByteLength();
        if (pixels.Length<bytes) throw new ArgumentException("변환 프레임 출력 버퍼가 너무 작습니다.",nameof(pixels));
        return Task.Run(()=>Read(pixels,null,token,request,transform),token);
    }

    // 네이티브 마지막 호출이 끝난 뒤 디코더와 작업 스레드를 해제합니다.
    protected override bool ReleaseHandle() => CloseNative(handle) == 0;

    // 경로를 절대 경로로 정규화하고 외부 주소·없는 파일을 차단합니다.
    private static string ValidatePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.Contains('\0')) throw new ArgumentException("파일 경로에 널 문자를 사용할 수 없습니다.", nameof(path));
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("영상 원본을 찾을 수 없습니다.", fullPath);
        return fullPath;
    }

    // 조회 호출 동안 경로·취소를 고정하고 파일 전체 길이와 디코딩 길이를 구분합니다.
    private static NativeMediaInfo Probe(string path, CancellationToken token, bool containerDuration)
    {
        NativeBackend.EnsureCompatible();
        token.ThrowIfCancellationRequested();
        GCHandle cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (char* text = path)
            {
                NativeMediaInfo info;
                var status = containerDuration
                    ? MetadataNative(text, (nuint)path.Length, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation), out info)
                    : ProbeNative(text, (nuint)path.Length, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation), out info);
                Check(status, token);
                return info;
            }
        }
        finally { cancellation.Free(); }
    }

    // 파일 전체 메타데이터 조회 ABI를 호출합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_media_metadata")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int MetadataNative(char* path, nuint length, delegate* unmanaged[Cdecl]<nuint, int> cancel,
        nuint context, out NativeMediaInfo info);

    // 준비가 성공한 핸들만 관리 수명 객체에 연결합니다.
    private static NativeVideoReader Open(string path, CancellationToken token)
    {
        NativeBackend.EnsureCompatible();
        token.ThrowIfCancellationRequested();
        GCHandle cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (char* text = path)
            {
                Check(OpenNative(text, (nuint)path.Length, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation), out nint pointer, out var info), token);
                try { return new NativeVideoReader(pointer, info); }
                catch { CloseNative(pointer); throw; }
            }
        }
        finally { cancellation.Free(); }
    }

    // 순차 읽기 또는 출력 격자 선택 결과를 호출자 픽셀 메모리에 받습니다.
    private NativeVideoFrame? Read(Memory<byte> pixels, long? ticks, CancellationToken token, NativeFrameRequest? request = null, NativeRasterTransform? transform = null)
    {
        token.ThrowIfCancellationRequested();
        GCHandle cancellation = GCHandle.Alloc(token);
        try
        {
            fixed (byte* destination = pixels.Span)
            {
                FrameInfo frame;
                int status = transform is { } geometry
                    ? RenderNative(this,request!.Value,geometry,destination,(nuint)pixels.Length,&IsCancelled,(nuint)GCHandle.ToIntPtr(cancellation),out frame)
                    : request is { } sample
                    ? SampleNative(this, sample, destination, (nuint)pixels.Length, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation), out frame)
                    : ReadNative(this, ticks ?? -1, destination, (nuint)pixels.Length, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation), out frame);
                if (status == 6) return null;
                Check(status, token);
                return new NativeVideoFrame(frame.Timestamp, frame.Duration, checked((int)frame.Bytes));
            }
        }
        finally { cancellation.Free(); }
    }

    // HRESULT는 원래 코드를 보존하고 공통 Rust 오류는 기존 규약으로 전달합니다.
    private static void Check(int status, CancellationToken token)
    {
        if (status < 0) throw new COMException($"Windows 미디어 처리 실패 (0x{status:X8}): {Marshal.GetExceptionForHR(status)?.Message}", status);
        NativeBackend.Check(status, token);
    }

    // 표시 크기·자르기·회전을 원본 선택과 함께 같은 Rust 작업자에게 전달합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_media_render")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int RenderNative(NativeVideoReader handle,NativeFrameRequest request,NativeRasterTransform transform,
        byte* pixels,nuint capacity,delegate* unmanaged[Cdecl]<nuint,int> cancel,nuint context,out FrameInfo frame);

    // Rust가 요청 수명 안에서만 취소 상태를 조회하도록 연결합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) => ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameInfo { internal long Timestamp, Duration; internal ulong Bytes; }

    // 메타데이터 조회용 C ABI를 호출합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_media_probe")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ProbeNative(char* path, nuint length, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out NativeMediaInfo info);

    // 지속 디코더 생성용 C ABI를 호출합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_media_open")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int OpenNative(char* path, nuint length, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out nint handle, out NativeMediaInfo info);

    // SafeHandle 참조를 유지한 채 프레임 읽기 C ABI를 호출합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_media_read")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ReadNative(NativeVideoReader handle, long ticks, byte* pixels, nuint capacity,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out FrameInfo info);

    // SafeHandle과 요청 구조체를 유지한 채 미리보기 표본 선택 ABI를 호출합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_media_sample")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int SampleNative(NativeVideoReader handle, NativeFrameRequest request, byte* pixels, nuint capacity,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out FrameInfo info);
    // 원본 디코더 종료용 C ABI를 호출합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_media_close")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CloseNative(nint handle);
}
