using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

internal static class NativeStorageError
{
    // 읽기·기록 모두 같은 Windows 오류 종류와 원래 시스템 코드를 전달합니다.
    internal static void Check(int status, uint error, string path, CancellationToken token)
    {
        if (status != 100) { NativeBackend.Check(status, token); return; }
        var message = $"{new Win32Exception((int)error).Message}: {path}";
        throw error switch
        {
            2 => new FileNotFoundException(message, path),
            3 => new DirectoryNotFoundException(message),
            5 => new UnauthorizedAccessException(message),
            206 => new PathTooLongException(message),
            _ => new IOException(message, unchecked((int)(0x80070000u | error)))
        };
    }
}

public static partial class NativeFileReader
{
    // 작은 동기 메타데이터 파서에도 같은 Rust 파일 소유권과 길이 정보를 제공합니다.
    public static T Read<T>(string path, Func<Stream, T> deserialize, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var stream = new InputStream(path, token);
        return deserialize(stream);
    }

    // 동기 파서도 같은 읽기 수명과 취소 경로를 사용합니다.
    public static Task<T> ReadAsync<T>(string path, Func<Stream, T> deserialize, CancellationToken token = default) =>
        ReadAsync(path, (stream, _) => new ValueTask<T>(deserialize(stream)), token);

    // 기존 비동기 파서를 유지하며 전체 파일 복사와 청크별 작업 큐 등록을 피합니다.
    public static Task<T> ReadAsync<T>(string path, Func<Stream, CancellationToken, ValueTask<T>> deserialize,
        CancellationToken token = default) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        using var stream = new InputStream(path, token);
        return await deserialize(stream, token).ConfigureAwait(false);
    }, token);

    // 읽기 호출 중에만 빌린 취소 상태를 확인합니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) => ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    private sealed class InputStream : Stream
    {
        private readonly ReaderHandle _handle;
        private readonly string _path;
        private readonly CancellationToken _token;
        private readonly long _length;
        private long _position;
        private bool _disposed;
        // Rust가 읽기 전용 파일과 길이를 소유하고 관리 측에는 스트림 계약만 제공합니다.
        internal unsafe InputStream(string path, CancellationToken token)
        {
            NativeBackend.EnsureCompatible(); _path = Path.GetFullPath(path); _token = token;
            fixed (char* pointer = _path)
            {
                NativeStorageError.Check(OpenNative(new(pointer, _path.Length), out var handle, out var length, out var error), error, _path, token);
                _handle = new(handle); _length = (long)length;
            }
        }
        public override bool CanRead => !_disposed;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        // 역직렬화기가 제공한 배열 범위를 검증하고 동일 버퍼에 직접 읽습니다.
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        // 비동기 배열 읽기는 호출자가 준 범위를 같은 네이티브 버퍼에 연결합니다.
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        // 이미 작업 스레드에서 실행되는 파서에는 직접 채운 청크를 반환합니다.
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested(); return new(Read(buffer.Span));
        }
        // 읽기 청크마다 취소를 전달하고 네이티브 버퍼를 따로 복제하지 않습니다.
        public override unsafe int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this); _token.ThrowIfCancellationRequested();
            var cancel = GCHandle.Alloc(_token);
            try
            {
                fixed (byte* pointer = buffer)
                {
                    NativeStorageError.Check(ReadNative(_handle, pointer, (nuint)buffer.Length, &IsCancelled,
                        (nuint)GCHandle.ToIntPtr(cancel), out var read, out var error), error, _path, _token);
                    _position += (long)read; return (int)read;
                }
            }
            finally { cancel.Free(); }
        }
        // 읽기 전용 스트림에는 기록할 버퍼가 없습니다.
        public override void Flush() { }
        // 순차 파싱 계약에서 임의 위치 이동은 지원하지 않습니다.
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        // 읽기 전용 파일의 길이는 변경하지 않습니다.
        public override void SetLength(long value) => throw new NotSupportedException();
        // 읽기 전용 파일에 기록하지 않습니다.
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        // 파싱 오류와 정상 종료 모두 파일 핸들을 한 번 반환합니다.
        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed) { _disposed = true; _handle.Dispose(); }
            base.Dispose(disposing);
        }
    }
    private sealed class ReaderHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        // 생성 성공 후 전달된 파일 핸들의 단독 소유권을 받습니다.
        internal ReaderHandle(nint value) : base(true) => SetHandle(value);
        // 마지막 소유자가 파일을 닫고 Rust 상태를 반환합니다.
        protected override bool ReleaseHandle() => DestroyNative(handle) == 0;
    }
    // 네이티브 파일과 길이를 가져옵니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_storage_reader_open")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int OpenNative(NativeTimelineRange path, out nint handle, out ulong length, out uint error);
    // 호출자 버퍼에 실제 읽은 바이트 수를 반환합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_storage_reader_read")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe partial int ReadNative(ReaderHandle handle, byte* buffer, nuint length,
        delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out nuint read, out uint error);
    // 읽기 파일 자원을 해제합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_storage_reader_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint handle);
}
