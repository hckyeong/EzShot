using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

// Rust가 소유한 픽셀 주소를 복사 없이 기존 Memory API로 연결합니다.
public sealed unsafe partial class NativePixelBuffer : MemoryManager<byte>
{
    private const string Library = "ezshot_native";
    private readonly StorageHandle _storage;
    private readonly Lifetime _lifetime;
    private readonly nint _pixels;
    private int _disposed;
    public int Length { get; }
    public Task Completion => _lifetime.Completion;
    public bool IsPinned
    {
        get { NativeBackend.Check(IsPinnedNative(_storage, out var pinned)); return pinned != 0; }
    }
    public byte this[int index]
    {
        get => GetSpan()[index];
        set => GetSpan()[index] = value;
    }

    // 생성 성공 뒤 실제 마지막 해제 시에만 예약 반환 알림을 실행합니다.
    public NativePixelBuffer(int length, Action? released = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        NativeBackend.EnsureCompatible();
        Length = length;
        _lifetime = new(released);
        _storage = new(_lifetime);
        NativeBackend.Check(CreateNative((nuint)length, out var pointer, out _pixels));
        _storage.Initialize(pointer);
    }

    // 호출자가 읽기 임대나 렌더 소유권을 유지하는 동안만 주소를 노출합니다.
    public override Span<byte> GetSpan()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return new((void*)_pixels, Length);
    }

    // 고정마다 Rust 공유 소유권을 추가하여 원래 소유자가 닫혀도 주소를 유지합니다.
    public override MemoryHandle Pin(int elementIndex = 0)
    {
        if ((uint)elementIndex > (uint)Length) throw new ArgumentOutOfRangeException(nameof(elementIndex));
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var retained = new StorageHandle(_lifetime);
        try
        {
            NativeBackend.Check(CloneNative(_storage, out var pointer));
            retained.Initialize(pointer);
            return new((byte*)_pixels + elementIndex, default, new PinOwner(retained));
        }
        catch { retained.Dispose(); throw; }
    }

    // 각 MemoryHandle의 독립 PinOwner가 해제를 담당하므로 관리자 자체는 고정을 소유하지 않습니다.
    public override void Unpin() { }

    // 원래 소유권을 닫고 남은 고정이 없을 때의 반환 오류만 즉시 전달합니다.
    protected override void Dispose(bool disposing)
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) _storage.Dispose();
        if (disposing && Completion.IsCompleted) Completion.GetAwaiter().GetResult();
    }

    // 렌더 함수의 기존 Memory 인자로 동일 주소를 전달합니다.
    public static implicit operator Memory<byte>(NativePixelBuffer buffer) => buffer.Memory;
    // 재생·내보내기에는 같은 저장소의 읽기 전용 보기를 전달합니다.
    public static implicit operator ReadOnlyMemory<byte>(NativePixelBuffer buffer) => buffer.Memory;

    // 모든 독립 소유 핸들이 공유하는 단 한 번의 반환 알림을 보관합니다.
    private sealed class Lifetime(Action? released)
    {
        private Action? _released = released;
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Completion => _completion.Task;

        // 마지막 네이티브 해제만 실제 예산과 호스트 할당량을 반환합니다.
        internal void Complete()
        {
            try { Interlocked.Exchange(ref _released, null)?.Invoke(); _completion.TrySetResult(); }
            catch (Exception error) { _completion.TrySetException(error); }
        }

        // SafeHandle 해제 경계 밖으로 예외를 던지지 않고 완료 작업에 기록합니다.
        internal void Fail(int status) => _completion.TrySetException(new InvalidOperationException($"픽셀 버퍼 해제 실패: {status}"));
    }

    // Rust 소유권과 마지막 반환 알림을 같은 SafeHandle 수명에 연결합니다.
    private sealed class StorageHandle(Lifetime lifetime) : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        // 새로 받은 불투명 소유 포인터를 SafeHandle에 연결합니다.
        internal void Initialize(nint pointer) => SetHandle(pointer);
        // 동시 반환에서도 Rust가 확인한 마지막 소유자만 완료를 알립니다.
        protected override bool ReleaseHandle()
        {
            var status = ReleaseNative(handle, out var freed);
            if (status != 0) lifetime.Fail(status);
            else if (freed != 0) lifetime.Complete();
            return status == 0;
        }
    }

    // 고정한 호출마다 독립적인 네이티브 소유권을 보관합니다.
    private sealed class PinOwner(StorageHandle storage) : IPinnable
    {
        private StorageHandle? _storage = storage;
        // 고정 토큰을 다시 고정하는 호출은 지원하지 않습니다.
        public MemoryHandle Pin(int elementIndex) => throw new NotSupportedException();
        // 복사된 MemoryHandle이 중복 반환되어도 소유권을 한 번만 해제합니다.
        public void Unpin() => Interlocked.Exchange(ref _storage, null)?.Dispose();
    }

    // 네이티브 저장소와 고정 픽셀 주소를 동시에 받습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_pixel_buffer_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(nuint length, out nint storage, out nint pixels);
    // 현재 소유권이 살아 있는 동안 독립 고정 소유권을 만듭니다.
    [LibraryImport(Library, EntryPoint = "ezshot_pixel_buffer_clone")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CloneNative(StorageHandle storage, out nint clone);
    // 마지막 해제로 실제 저장소가 반환되었는지 함께 받습니다.
    [LibraryImport(Library, EntryPoint = "ezshot_pixel_buffer_release")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int ReleaseNative(nint storage, out uint freed);
    // 읽기 고정이 남아 있어 쓰기 재사용을 보류해야 하는지 조회합니다.
    [LibraryImport(Library, EntryPoint = "ezshot_pixel_buffer_is_pinned")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int IsPinnedNative(StorageHandle storage, out uint pinned);
}
