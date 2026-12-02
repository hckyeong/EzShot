using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EzShot.NativeBridge;

public enum NativeFileCommitMode : uint { MoveNew, MoveOverwrite, Replace, ReplaceWithBackup }

public sealed partial class NativeAtomicFile : IDisposable
{
    private readonly FileHandle _handle;
    private readonly string _path;
    private bool _disposed;

    // 같은 폴더의 임시 파일과 자원 수명은 Rust가 관리합니다.
    private unsafe NativeAtomicFile(string path, bool createDirectory, bool writeThrough)
    {
        NativeBackend.EnsureCompatible(); _path = Path.GetFullPath(path);
        fixed (char* pointer = _path)
        {
            Check(CreateNative(new(pointer, _path.Length), createDirectory ? 1u : 0u, writeThrough ? 1u : 0u, out var handle, out var error), error);
            _handle = new(handle);
        }
    }
    // 동기 직렬화도 같은 네이티브 준비·완료 경로로 전달합니다.
    public static Task<NativeAtomicFile> PrepareAsync(string path, Action<Stream> serialize, bool createDirectory = false,
        bool writeThrough = false, CancellationToken token = default) => PrepareAsync(path,
            (stream, _) => { serialize(stream); return Task.CompletedTask; }, createDirectory, writeThrough, token);

    // 기존 비동기 JSON 계약을 유지하면서 파일 호출과 직렬화를 UI 스레드에서 분리합니다.
    public static Task<NativeAtomicFile> PrepareAsync(string path, Func<Stream, CancellationToken, Task> serialize,
        bool createDirectory = false, bool writeThrough = false, CancellationToken token = default) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        var file = new NativeAtomicFile(path, createDirectory, writeThrough);
        try
        {
            using var stream = new OutputStream(file, token);
            await serialize(stream, token).ConfigureAwait(false);
            file.Finish(token);
            return file;
        }
        catch { file.Dispose(); throw; }
    }, token);

    // 원래 Windows 파일 오류 종류와 시스템 오류 코드를 유지합니다.
    private void Check(int status, uint error, CancellationToken token = default)
    {
        NativeStorageError.Check(status, error, _path, token);
    }
    // 동기 파일 호출 동안만 취소 상태를 빌려 줍니다.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsCancelled(nuint context) => ((CancellationToken)GCHandle.FromIntPtr((nint)context).Target!).IsCancellationRequested ? 1 : 0;

    // 작은 직렬화 청크를 복사 없이 네이티브 파일에 기록합니다.
    private unsafe void Write(ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this); token.ThrowIfCancellationRequested();
        var cancel = GCHandle.Alloc(token);
        try
        {
            fixed (byte* pointer = bytes)
                Check(WriteNative(_handle, new(pointer, bytes.Length), &IsCancelled, (nuint)GCHandle.ToIntPtr(cancel), out var error), error, token);
        }
        finally { cancel.Free(); }
    }
    // 디스크 동기화와 핸들 닫기가 끝나야 기존 파일 검증 단계로 진행합니다.
    private unsafe void Finish(CancellationToken token)
    {
        var cancel = GCHandle.Alloc(token);
        try { Check(FinishNative(_handle, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancel), out var error), error, token); }
        finally { cancel.Free(); }
    }
    // 파일 교체가 완료되기 전 취소는 기존 대상·백업을 변경하지 않습니다.
    public Task CommitAsync(NativeFileCommitMode mode, CancellationToken token = default) => Task.Run(() => Commit(mode, token), token);

    // 교체 호출이 성공한 후에는 늦은 취소를 저장 실패로 보고하지 않습니다.
    private unsafe void Commit(NativeFileCommitMode mode, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var cancel = GCHandle.Alloc(token);
        try { Check(CommitNative(_handle, (uint)mode, &IsCancelled, (nuint)GCHandle.ToIntPtr(cancel), out var error), error, token); }
        finally { cancel.Free(); }
    }
    // 확정되지 않은 임시 파일을 정리하고 네이티브 소유권을 반환합니다.
    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        try { Check(AbortNative(_handle, out var error), error); }
        finally { _handle.Dispose(); }
    }

    private sealed class OutputStream(NativeAtomicFile owner, CancellationToken token) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        // 직렬화기가 전달한 바이트 배열 범위를 그대로 기록합니다.
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        // 직렬화 버퍼의 수명 안에서만 Rust가 바이트를 읽도록 동기 호출합니다.
        public override void Write(ReadOnlySpan<byte> buffer) => owner.Write(buffer, token);
        // 비동기 직렬화의 배열 기록도 별도 작업 큐 없이 현재 작업 스레드에서 처리합니다.
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        // 직렬화 청크는 빌린 메모리의 수명이 끝나기 전에 기록합니다.
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested(); Write(buffer.Span); return ValueTask.CompletedTask;
        }
        // 디스크 반영은 직렬화 전체가 끝난 뒤 Finish에서 한 번 수행합니다.
        public override void Flush() => token.ThrowIfCancellationRequested();
        // 직렬화 중 비동기 플러시는 취소만 확인하고 실제 디스크 반영은 Finish에 모읍니다.
        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); Flush(); return Task.CompletedTask;
        }
        // 쓰기 전용 스트림의 읽기는 지원하지 않습니다.
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        // 순차 기록이므로 임의 위치 이동은 지원하지 않습니다.
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        // 임시 파일의 길이는 실제 기록량으로만 정합니다.
        public override void SetLength(long value) => throw new NotSupportedException();
    }
    private sealed class FileHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        // 네이티브 생성이 성공한 핸들만 소유합니다.
        internal FileHandle(nint value) : base(true) => SetHandle(value);
        // 종료 경로에서도 트랜잭션과 파일 자원을 반환합니다.
        protected override bool ReleaseHandle() => DestroyNative(handle) == 0;
    }
    // 경로와 생성 정책을 네이티브 파일 트랜잭션에 전달합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_atomic_file_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateNative(NativeTimelineRange path, uint createDirectory, uint writeThrough, out nint handle, out uint error);
    // 직렬화 청크를 기록합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_atomic_file_write")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe partial int WriteNative(FileHandle handle, NativeTimelineRange bytes, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out uint error);
    // 디스크 동기화와 기록 핸들 닫기를 요청합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_atomic_file_finish")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe partial int FinishNative(FileHandle handle, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out uint error);
    // 대상·백업의 교체 정책을 전달합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_atomic_file_commit")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe partial int CommitNative(FileHandle handle, uint mode, delegate* unmanaged[Cdecl]<nuint, int> cancel, nuint context, out uint error);
    // 미완성 파일 정리의 운영체제 결과를 받습니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_atomic_file_abort")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int AbortNative(FileHandle handle, out uint error);
    // SafeHandle의 최종 자원을 해제합니다.
    [LibraryImport("ezshot_native", EntryPoint = "ezshot_atomic_file_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int DestroyNative(nint handle);
}
