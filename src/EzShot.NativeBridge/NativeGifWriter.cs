using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct NativeGifSettings(uint Width, uint Height, uint FrameRateNumerator,
    uint FrameRateDenominator, uint Colors, uint ReserveTransparent, ulong FrameCount);

// 전역 팔레트 집계·LZW 파일 기록을 소유하며 네이티브 호출 중 해제를 차단합니다.
public sealed unsafe partial class NativeGifWriter : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly int bytes;
    // 같은 크기의 프레임만 받아 네이티브 입력 범위를 고정합니다.
    private NativeGifWriter(nint pointer, int bytes) : base(true) { SetHandle(pointer); this.bytes = bytes; }

    // 네이티브 팔레트와 두 색인 화면의 최대 예약량을 호스트 예산에 반영합니다.
    public static long WorkingBytes(int width, int height) => checked(32L * 1024 * 1024 + (long)width * height * 2);

    // 운영체제 UI 스레드 밖에서 제한된 크기의 전역 색상 집계기를 준비합니다.
    public static Task<NativeGifWriter> CreateAsync(NativeGifSettings settings, CancellationToken token = default) =>
        Task.Run(() => Create(settings, token), token);

    // 첫 통과의 한 프레임을 집계하며 반환 이후 입력 버퍼를 재사용할 수 있습니다.
    public Task AnalyzeFrameAsync(ReadOnlyMemory<byte> pixels, CancellationToken token = default) => FrameAsync(pixels, true, token);

    // 전체 색상 집계가 끝난 다음 신규 파일에 전역 팔레트와 반복 헤더를 기록합니다.
    public Task BeginAsync(string path, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this); path = Path.GetFullPath(path);
        return Task.Run(() => Begin(path, token), token);
    }

    // 두 번째 통과는 순서가 같은 한 프레임을 색인화하고 변경 영역만 기록합니다.
    public Task WriteFrameAsync(ReadOnlyMemory<byte> pixels, CancellationToken token = default) => FrameAsync(pixels, false, token);

    // 전체 프레임이 기록된 경우에만 파일을 닫아 게시를 허용합니다.
    public Task FinishAsync(CancellationToken token = default)
    { ObjectDisposedException.ThrowIf(IsClosed, this); return Task.Run(() => Finish(token), token); }

    // Windows 디코더로 출력 프레임 수와 첫 화면 전체의 디코딩 가능 여부를 확인합니다.
    public static Task ValidateAsync(string path, NativeGifSettings settings, Memory<byte> pixels, CancellationToken token = default)
    {
        path = Path.GetFullPath(path);
        if (pixels.Length != checked((int)((long)settings.Width * settings.Height * 4))) throw new ArgumentException("GIF 확인 버퍼 크기가 다릅니다.", nameof(pixels));
        return Task.Run(() => Validate(path, settings, pixels, token), token);
    }

    // 마지막 호출이 끝나면 파일·팔레트·색인 버퍼를 한 번 해제합니다.
    protected override bool ReleaseHandle() => CloseNative(handle) == 0;

    // 설정 범위와 ABI를 확인한 뒤 네이티브 소유권을 SafeHandle로 감쌉니다.
    private static NativeGifWriter Create(NativeGifSettings settings, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); NativeBackend.EnsureCompatible();
        int length = checked((int)((long)settings.Width * settings.Height * 4));
        Check(CreateNative(settings, out var pointer), token);
        try { return new(pointer, length); } catch { CloseNative(pointer); throw; }
    }

    // 한 프레임 길이를 검증하고 작업자에서 네이티브 동기 호출을 수행합니다.
    private Task FrameAsync(ReadOnlyMemory<byte> pixels, bool analyze, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        if (pixels.Length != bytes) throw new ArgumentException("GIF 프레임 크기가 다릅니다.", nameof(pixels));
        return Task.Run(() => Frame(pixels, analyze, token), token);
    }

    // 집계·기록이 실제 반환할 때까지 원본 픽셀과 취소 상태를 고정합니다.
    private void Frame(ReadOnlyMemory<byte> pixels, bool analyze, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); var cancellation = GCHandle.Alloc(token);
        try { fixed (byte* p = pixels.Span) Check(FrameNative(this, p, (nuint)pixels.Length, analyze ? 1u : 0u, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation)), token); }
        finally { cancellation.Free(); }
    }

    // 새 경로만 허용하는 네이티브 기록기로 UTF-16 경로와 취소 상태를 전달합니다.
    private void Begin(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); var cancellation = GCHandle.Alloc(token);
        try { fixed (char* p = path) Check(BeginNative(this, p, (nuint)path.Length, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation)), token); }
        finally { cancellation.Free(); }
    }

    // 종료 바이트·디스크 반영·파일 닫기가 완료될 때까지 기다립니다.
    private void Finish(CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); var cancellation = GCHandle.Alloc(token);
        try { Check(FinishNative(this, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation)), token); }
        finally { cancellation.Free(); }
    }

    // 독립 디코더가 첫 화면을 읽는 동안 검증 버퍼의 수명을 보호합니다.
    private static void Validate(string path, NativeGifSettings settings, Memory<byte> pixels, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); NativeBackend.EnsureCompatible(); var cancellation = GCHandle.Alloc(token);
        try { fixed (char* p = path) fixed (byte* b = pixels.Span)
            Check(ReadNative(p, (nuint)path.Length, settings.Width, settings.Height, checked((uint)settings.FrameCount), b, (nuint)pixels.Length,
                &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation)), token); }
        finally { cancellation.Free(); }
    }

    // 파일·디코더 오류 코드와 취소를 숨기지 않고 호출자에게 전달합니다.
    private static void Check(int status, CancellationToken token)
    { if (status < 0) throw new COMException($"GIF 처리 실패 (0x{status:X8})", status); NativeBackend.Check(status, token); }

    // 취소 콜백은 네이티브 호출이 진행 중일 때만 고정된 상태를 읽습니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) => ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    // 네이티브 GIF 기록기를 생성합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_gif_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(NativeGifSettings settings, out nint writer);
    // SafeHandle 수명 안에서 한 프레임을 집계하거나 기록합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_gif_frame")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int FrameNative(NativeGifWriter writer, byte* pixels, nuint length, uint analyze, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);
    // GIF 전역 팔레트와 파일 헤더를 기록합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_gif_begin")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int BeginNative(NativeGifWriter writer, char* path, nuint length, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);
    // 파일 기록을 완료합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_gif_finish")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int FinishNative(NativeGifWriter writer, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);
    // 독립 GIF 읽기로 완성한 결과를 확인합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_gif_read")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ReadNative(char* path, nuint pathLength, uint width, uint height, uint frames, byte* pixels, nuint length,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);
    // 네이티브 기록기 소유권을 반환합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_gif_close")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CloseNative(nint writer);
}
