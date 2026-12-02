using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

public enum NativePixelAlpha : uint { Straight = 0, Premultiplied = 1, Opaque = 2 }
public enum NativeRasterProfile { Image, Video }

[StructLayout(LayoutKind.Sequential)]
public struct NativeRasterLayout
{
    public uint Width, Height, Stride;
    public NativePixelAlpha Alpha;
    // 관리 버퍼와 Rust가 같은 BGRA 크기·행 간격·알파 형식을 사용하도록 전달합니다.
    public NativeRasterLayout(int width, int height, int stride, NativePixelAlpha alpha)
    {
        if (width is <= 0 or > 32768 || height is <= 0 or > 32768 || stride < checked(width * 4)
            || (long)stride * height > 512L * 1024 * 1024 || alpha > NativePixelAlpha.Opaque)
            throw new ArgumentOutOfRangeException(nameof(width), "픽셀 버퍼 범위가 유효하지 않습니다.");
        Width = (uint)width; Height = (uint)height; Stride = (uint)stride; Alpha = alpha;
    }
    // 잘못 구성된 기본 구조체도 호출 전에 검사합니다.
    internal readonly int ByteLength()
    {
        _ = new NativeRasterLayout(checked((int)Width), checked((int)Height), checked((int)Stride), Alpha);
        return checked((int)(Stride * Height));
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct NativeRasterTransform
{
    public double Left, Top, Right, Bottom;
    public uint Rotation, Width, Height, Stride;
    // 자르기는 회전 후 표시 좌표의 비율이며 회전값은 표시를 바로잡는 시계 방향 각도입니다.
    public NativeRasterTransform(int width, int height, uint rotation = 0,
        double left = 0, double top = 0, double right = 1, double bottom = 1, int stride = 0)
    {
        var layout = new NativeRasterLayout(width, height, stride == 0 ? checked(width * 4) : stride, NativePixelAlpha.Premultiplied);
        Left = left; Top = top; Right = right; Bottom = bottom;
        Rotation = rotation; Width = layout.Width; Height = layout.Height; Stride = layout.Stride;
    }
}

public sealed unsafe partial class NativeRasterPlan : IDisposable
{
    private const string Library = "ezshot_native";
    private readonly RasterHandle _handle;
    private readonly object _sync = new();
    private readonly int _inputBytes, _outputBytes;

    // 필터·작업 버퍼를 한 번 생성하고 같은 배치의 다음 프레임에서 재사용합니다.
    public NativeRasterPlan(NativeRasterLayout source, NativeRasterTransform transform)
        : this(source,transform,NativeRasterProfile.Image) { }

    // 영상의 기존 축소 규약과 이미지의 투명 경계 규약을 명시적으로 선택합니다.
    public NativeRasterPlan(NativeRasterLayout source, NativeRasterTransform transform, NativeRasterProfile profile)
    {
        if (profile is not (NativeRasterProfile.Image or NativeRasterProfile.Video)) throw new ArgumentOutOfRangeException(nameof(profile));
        NativeBackend.EnsureCompatible();
        _inputBytes = source.ByteLength();
        _outputBytes = new NativeRasterLayout(checked((int)transform.Width), checked((int)transform.Height),
            checked((int)transform.Stride), NativePixelAlpha.Premultiplied).ByteLength();
        nint handle;
        NativeBackend.Check(profile==NativeRasterProfile.Video ? CreateVideo(source,transform,out handle) : Create(source,transform,out handle));
        _handle = new RasterHandle(handle);
    }

    // 동시 렌더·해제를 직렬화하고 고정 버퍼는 동기 호출이 끝날 때까지만 빌립니다.
    public void Render(ReadOnlySpan<byte> source, Span<byte> output, CancellationToken token = default)
    {
        if (source.Length < _inputBytes || output.Length < _outputBytes) throw new ArgumentException("픽셀 버퍼가 부족합니다.");
        if (source[.._inputBytes].Overlaps(output[.._outputBytes])) throw new ArgumentException("입력과 출력 픽셀 버퍼가 겹칩니다.");
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
            token.ThrowIfCancellationRequested();
            var cancellation = GCHandle.Alloc(token);
            try
            {
                fixed (byte* input = source)
                fixed (byte* destination = output)
                    NativeBackend.Check(RenderNative(_handle, input, (nuint)source.Length, destination, (nuint)output.Length,
                        &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation)), token);
            }
            finally { cancellation.Free(); }
        }
    }

    // 진행 중인 렌더가 반환된 뒤 필터와 작업 메모리를 해제합니다.
    public void Dispose() { lock (_sync) _handle.Dispose(); }

    // 호출 범위 안에 보관한 토큰만 Rust 작업자에서 조회합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) => ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    private sealed class RasterHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        // Rust에서 생성한 계획의 소유권을 안전 핸들로 받습니다.
        public RasterHandle(nint value) : base(true) => SetHandle(value);
        // 마지막 사용이 끝난 계획만 Rust에서 해제합니다.
        protected override bool ReleaseHandle() { Destroy(handle); return true; }
    }

    // 고정 ABI 구조체로 변환 계획을 생성합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_raster_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int Create(NativeRasterLayout source, NativeRasterTransform transform, out nint plan);
    // 영상의 색상 샘플링과 필터 경계를 보존하는 계획을 생성합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_raster_create_video")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateVideo(NativeRasterLayout source, NativeRasterTransform transform, out nint plan);

    // 관리 핸들을 호출 동안 유지하며 빌린 픽셀 범위와 취소 요청을 전달합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_raster_render")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int RenderNative(RasterHandle plan, byte* source, nuint sourceLength, byte* output, nuint outputLength,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);
    // 계획의 필터·중간 버퍼 소유권을 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_raster_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void Destroy(nint plan);
}