using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

[StructLayout(LayoutKind.Sequential)]
public struct NativeCompositionSettings
{
    public uint Width, Height, Stride, FrameRateNumerator, FrameRateDenominator, BackgroundArgb;
    public double BoundsX, BoundsY, BoundsWidth, BoundsHeight;
}

[StructLayout(LayoutKind.Sequential)]
public struct NativeCompositionVideoLayer
{
    public uint Source, Stretch;
    public long StartFrame, EndFrame;
    public double OriginTicks, Speed, X, Y, Width, Height, Left, Top, Right, Bottom;
}

public enum NativeCompositionEffectKind : uint { Bitmap, Mosaic, Blur }

[StructLayout(LayoutKind.Sequential)]
public struct NativeCompositionEffectSettings
{
    public uint BeforeVideo;
    public NativeCompositionEffectKind Kind;
    public uint X, Y, Width, Height, Stride, BlockWidth, BlockHeight;
    public long StartFrame, EndFrame;
    public double SigmaX, SigmaY;
}
public sealed record NativeCompositionEffect(NativeCompositionEffectSettings Settings, ReadOnlyMemory<byte> Pixels);

// 불변 합성 계획과 원본 디코더의 수명을 소유하며 픽셀 처리·배치는 Rust가 수행합니다.
public sealed unsafe partial class NativeVideoComposition : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Library = "ezshot_native";
    public int FrameByteCount { get; }

    // 검증된 네이티브 핸들과 호출자가 확보해야 하는 출력 용량을 보관합니다.
    private NativeVideoComposition(nint pointer, int bytes) : base(true)
    { SetHandle(pointer); FrameByteCount = bytes; }

    // 경로와 레이어를 호출 중에만 고정하고 Rust가 독립 복사본을 만들도록 전달합니다.
    public static NativeVideoComposition Create(NativeCompositionSettings settings,
        IReadOnlyList<string> paths, ReadOnlySpan<NativeCompositionVideoLayer> layers,
        IReadOnlyList<NativeCompositionEffect>? effects = null)
    {
        NativeBackend.EnsureCompatible();
        ArgumentNullException.ThrowIfNull(paths);
        int bytes = new NativeRasterLayout(checked((int)settings.Width), checked((int)settings.Height),
            checked((int)settings.Stride), NativePixelAlpha.Straight).ByteLength();
        var pins = new GCHandle[paths.Count];
        var nativePaths = new SourcePath[paths.Count];
        try
        {
            for (int i = 0; i < paths.Count; i++)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(paths[i]);
                if (paths[i].Contains('\0')) throw new ArgumentException("원본 경로에 널 문자를 사용할 수 없습니다.");
                string path = Path.GetFullPath(paths[i]);
                pins[i] = GCHandle.Alloc(path, GCHandleType.Pinned);
                nativePaths[i] = new SourcePath { Path = (char*)pins[i].AddrOfPinnedObject(), Length = (nuint)path.Length };
            }
            fixed (SourcePath* sources = nativePaths)
            fixed (NativeCompositionVideoLayer* videos = layers)
            {
                Check(CreateNative(settings, sources, (nuint)nativePaths.Length, videos, (nuint)layers.Length, out nint handle), default);
                var composition = new NativeVideoComposition(handle, bytes);
                try
                {
                    if (effects is not null) composition.SetEffects(effects);
                    return composition;
                }
                catch { composition.Dispose(); throw; }
            }
        }
        finally { foreach (var pin in pins) if (pin.IsAllocated) pin.Free(); }
    }

    // 디코더를 유지한 채 효과 마스크를 원자적으로 교체하며 호출 중에만 원본 메모리를 고정합니다.
    public void SetEffects(IReadOnlyList<NativeCompositionEffect> effects)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        ArgumentNullException.ThrowIfNull(effects);
        var pins = new System.Buffers.MemoryHandle[effects.Count];
        var native = new EffectInput[effects.Count];
        int pinned = 0;
        try
        {
            for (int i = 0; i < effects.Count; i++)
            {
                ArgumentNullException.ThrowIfNull(effects[i]);
                pins[i] = effects[i].Pixels.Pin(); pinned++;
                native[i] = new EffectInput { Settings = effects[i].Settings, Pixels = (byte*)pins[i].Pointer, Length = (nuint)effects[i].Pixels.Length };
            }
            fixed (EffectInput* values = native) Check(EffectsNative(this, values, (nuint)native.Length), default);
        }
        finally { for (int i = 0; i < pinned; i++) pins[i].Dispose(); }
    }

    // 출력 메모리를 요청 완료까지 유지하고 긴 합성 호출은 UI 스레드 밖에서 실행합니다.
    public Task RenderFrameAsync(long frame, Memory<byte> pixels, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(IsClosed, this);
        if (frame < 0) throw new ArgumentOutOfRangeException(nameof(frame));
        if (pixels.Length < FrameByteCount) throw new ArgumentException("합성 출력 버퍼가 부족합니다.", nameof(pixels));
        return Task.Run(() => Render(frame, pixels, token), token);
    }

    // SafeHandle이 호출 중 해제를 막고 고정 메모리와 취소 토큰은 동기 반환 뒤 해제합니다.
    private void Render(long frame, Memory<byte> pixels, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var cancellation = GCHandle.Alloc(token);
        try
        {
            using var memory = pixels.Pin();
            Check(RenderNative(this, frame, (byte*)memory.Pointer, (nuint)pixels.Length,
                &IsCancelled, (nuint)GCHandle.ToIntPtr(cancellation)), token);
        }
        finally { cancellation.Free(); }
    }

    // 운영체제 디코더 오류와 공통 Rust 오류를 원래 의미대로 관리 예외로 변환합니다.
    private static void Check(int status, CancellationToken token)
    {
        if (status < 0) throw new COMException($"Windows 영상 합성 실패 (0x{status:X8}): {Marshal.GetExceptionForHR(status)?.Message}", status);
        NativeBackend.Check(status, token);
    }

    // 마지막 진행 중 호출이 반환한 후 지속 디코더와 합성 계획을 한 번 해제합니다.
    protected override bool ReleaseHandle() => CloseNative(handle) == 0;

    // 호출에 종속된 취소 상태만 Rust 작업자에게 제공합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) => ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct SourcePath { internal char* Path; internal nuint Length; }
    [StructLayout(LayoutKind.Sequential)]
    private struct EffectInput { internal NativeCompositionEffectSettings Settings; internal byte* Pixels; internal nuint Length; }

    // 필터 영역과 독립 알파 도형 마스크를 검증된 합성 계획에 연결합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_composition_effects")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int EffectsNative(NativeVideoComposition handle, EffectInput* effects, nuint count);

    // 고정 길이 구조체와 UTF-16 경로 배열을 합성 계획 생성기에 전달합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_composition_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(NativeCompositionSettings settings, SourcePath* paths, nuint pathCount,
        NativeCompositionVideoLayer* layers, nuint layerCount, out nint handle);

    // 지정 프레임의 영상 레이어를 호출자 소유 BGRA 출력에 합성합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_composition_render")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int RenderNative(NativeVideoComposition handle, long frame, byte* pixels, nuint capacity,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context);

    // 생성 쪽과 같은 Rust 할당기로 합성 핸들을 반환합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_composition_close")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CloseNative(nint handle);
}
