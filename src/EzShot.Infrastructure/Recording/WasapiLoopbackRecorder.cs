using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace EzShot.Infrastructure.Recording;

public sealed class WasapiLoopbackRecorder
{
    private readonly IWasapiLoopbackCaptureFactory _captureFactory;

    public WasapiLoopbackRecorder()
        : this(new CoreAudioWasapiLoopbackCaptureFactory())
    {
    }

    internal WasapiLoopbackRecorder(IWasapiLoopbackCaptureFactory captureFactory)
    {
        _captureFactory = captureFactory ?? throw new ArgumentNullException(nameof(captureFactory));
    }

    public WasapiLoopbackRecordingSession StartRecording(string wavPath)
    {
        if (string.IsNullOrWhiteSpace(wavPath))
        {
            throw new ArgumentException("WAV 녹음 파일 경로는 비어 있을 수 없습니다.", nameof(wavPath));
        }

        var fullPath = Path.GetFullPath(wavPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("WAV 녹음 파일 폴더를 확인할 수 없습니다.", nameof(wavPath));
        }

        Directory.CreateDirectory(directory);
        return _captureFactory.Start(fullPath);
    }
}

public sealed class WasapiLoopbackRecordingSession : IAsyncDisposable
{
    private readonly CancellationTokenSource _stopCancellation;
    private readonly TaskCompletionSource<object?> _completion;

    private DateTimeOffset _startedAtUtc;
    private int _stopRequested;
    private long _recordedDataBytes;

    internal WasapiLoopbackRecordingSession(
        string wavPath,
        CancellationTokenSource stopCancellation,
        TaskCompletionSource<object?> completion)
    {
        WavPath = wavPath;
        _stopCancellation = stopCancellation;
        _completion = completion;
    }

    public string WavPath { get; }

    public DateTimeOffset StartedAtUtc => _startedAtUtc;

    // 정상 종료 후 실제 오디오 샘플이 기록된 WAV만 저장 입력으로 반환합니다.
    public string? GetRecordedAudioPath()
    {
        if (!_completion.Task.IsCompletedSuccessfully)
        {
            throw new InvalidOperationException("시스템 오디오 녹음이 정상적으로 종료된 후 저장 입력을 확인할 수 있습니다.");
        }

        return _recordedDataBytes > 0 ? WavPath : null;
    }

    // WAV 기록량을 확정한 뒤 중지 대기자에게 정상 종료를 알립니다.
    internal void CompleteRecording(long recordedDataBytes)
    {
        if (recordedDataBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(recordedDataBytes), "오디오 기록량은 0 이상이어야 합니다.");
        }

        _recordedDataBytes = recordedDataBytes;
        _completion.TrySetResult(null);
    }

    internal void MarkStarted(DateTimeOffset startedAtUtc)
    {
        _startedAtUtc = startedAtUtc;
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _stopRequested, 1) == 0)
        {
            _stopCancellation.Cancel();
        }

        return WaitForCompletionAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task WaitForCompletionAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (_completion.Task.IsCompleted)
            {
                _stopCancellation.Dispose();
            }
        }
    }
}

internal interface IWasapiLoopbackCaptureFactory
{
    WasapiLoopbackRecordingSession Start(string wavPath);
}

internal sealed class CoreAudioWasapiLoopbackCaptureFactory : IWasapiLoopbackCaptureFactory
{
    public WasapiLoopbackRecordingSession Start(string wavPath)
    {
        var stopCancellation = new CancellationTokenSource();
        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<WasapiLoopbackRecordingSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new WasapiLoopbackRecordingSession(wavPath, stopCancellation, completion);
        var captureThread = new Thread(() => RunCaptureThread(wavPath, stopCancellation.Token, started, completion, session))
        {
            IsBackground = true,
            Name = "EzShot WASAPI Loopback Capture"
        };
        captureThread.SetApartmentState(ApartmentState.STA);

        captureThread.Start();

        try
        {
            return started.Task.GetAwaiter().GetResult();
        }
        catch
        {
            stopCancellation.Dispose();
            throw;
        }
    }

    // 오디오 캡처와 WAV 확정을 마친 뒤 실제 기록량 또는 오류를 세션에 전달합니다.
    private static void RunCaptureThread(
        string wavPath,
        CancellationToken stopToken,
        TaskCompletionSource<WasapiLoopbackRecordingSession> started,
        TaskCompletionSource<object?> completion,
        WasapiLoopbackRecordingSession session)
    {
        Exception? error = null;
        var wasStarted = false;
        var comInitialized = false;
        var audioClientStarted = false;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? endpoint = null;
        IAudioClient? audioClient = null;
        IAudioCaptureClient? captureClient = null;
        WasapiWaveFileWriter? writer = null;
        IntPtr mixFormatPointer = IntPtr.Zero;

        try
        {
            var coInitializeResult = CoInitializeEx(IntPtr.Zero, CoInitialize.ApartmentThreaded);
            CheckHResult(coInitializeResult, "COM 초기화에 실패했습니다.");
            comInitialized = true;

            enumerator = (IMMDeviceEnumerator)(object)new MMDeviceEnumerator();
            CheckHResult(
                enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Console, out endpoint),
                "Windows 기본 출력 장치를 찾지 못했습니다.");

            var audioClientGuid = typeof(IAudioClient).GUID;
            CheckHResult(
                endpoint.Activate(ref audioClientGuid, ClsCtx.All, IntPtr.Zero, out var audioClientObject),
                "기본 출력 장치의 오디오 클라이언트를 열지 못했습니다.");
            audioClient = (IAudioClient)audioClientObject;

            CheckHResult(audioClient.GetMixFormat(out mixFormatPointer), "기본 출력 장치의 오디오 형식을 읽지 못했습니다.");
            var format = WasapiWaveFormat.FromPointer(mixFormatPointer);
            writer = new WasapiWaveFileWriter(wavPath, format.FormatBytes);

            CheckHResult(
                audioClient.Initialize(
                    AudioClientShareMode.Shared,
                    AudioClientStreamFlags.Loopback,
                    hnsBufferDuration: 10_000_000,
                    hnsPeriodicity: 0,
                    mixFormatPointer,
                    IntPtr.Zero),
                "WASAPI loopback 녹음을 초기화하지 못했습니다.");

            var captureClientGuid = typeof(IAudioCaptureClient).GUID;
            CheckHResult(
                audioClient.GetService(ref captureClientGuid, out var captureClientObject),
                "WASAPI 캡처 클라이언트를 열지 못했습니다.");
            captureClient = (IAudioCaptureClient)captureClientObject;

            CheckHResult(audioClient.Start(), "WASAPI loopback 녹음을 시작하지 못했습니다.");
            audioClientStarted = true;
            session.MarkStarted(DateTimeOffset.UtcNow);
            wasStarted = true;
            started.TrySetResult(session);

            CapturePackets(captureClient, writer, format.BlockAlign, stopToken);
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            try
            {
                if (audioClientStarted && audioClient is not null)
                {
                    CheckHResult(audioClient.Stop(), "WASAPI loopback 녹음을 중지하지 못했습니다.");
                }

                writer?.Dispose();
            }
            catch (Exception ex)
            {
                error ??= ex;
            }

            ReleaseComObject(captureClient);
            ReleaseComObject(audioClient);
            ReleaseComObject(endpoint);
            ReleaseComObject(enumerator);

            if (mixFormatPointer != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(mixFormatPointer);
            }

            if (comInitialized)
            {
                CoUninitialize();
            }
        }

        if (error is null)
        {
            session.CompleteRecording(writer?.DataBytesWritten ?? 0);
            return;
        }

        if (!wasStarted)
        {
            started.TrySetException(error);
        }

        completion.TrySetException(error);
    }

    private static void CapturePackets(
        IAudioCaptureClient captureClient,
        WasapiWaveFileWriter writer,
        ushort blockAlign,
        CancellationToken stopToken)
    {
        while (!stopToken.IsCancellationRequested)
        {
            CheckHResult(captureClient.GetNextPacketSize(out var packetFrames), "WASAPI 캡처 패킷 크기를 읽지 못했습니다.");
            if (packetFrames == 0)
            {
                Thread.Sleep(10);
                continue;
            }

            while (packetFrames > 0)
            {
                ReadPacket(captureClient, writer, blockAlign);
                CheckHResult(captureClient.GetNextPacketSize(out packetFrames), "WASAPI 캡처 패킷 크기를 읽지 못했습니다.");
            }
        }
    }

    private static void ReadPacket(
        IAudioCaptureClient captureClient,
        WasapiWaveFileWriter writer,
        ushort blockAlign)
    {
        var result = captureClient.GetBuffer(
            out var buffer,
            out var frameCount,
            out var flags,
            out _,
            out _);

        if (result == AudioClientResult.BufferEmpty)
        {
            return;
        }

        CheckHResult(result, "WASAPI 캡처 버퍼를 읽지 못했습니다.");

        try
        {
            if (frameCount == 0)
            {
                return;
            }

            var byteCount = checked((int)(frameCount * blockAlign));
            if ((flags & AudioClientBufferFlags.Silent) == AudioClientBufferFlags.Silent)
            {
                writer.WriteSilence(byteCount);
                return;
            }

            writer.Write(buffer, byteCount);
        }
        finally
        {
            CheckHResult(captureClient.ReleaseBuffer(frameCount), "WASAPI 캡처 버퍼를 해제하지 못했습니다.");
        }
    }

    private static void CheckHResult(int hresult, string message)
    {
        if (hresult >= 0)
        {
            return;
        }

        var exception = Marshal.GetExceptionForHR(hresult) ?? new COMException(message, hresult);
        throw new InvalidOperationException(message, exception);
    }

    private static void ReleaseComObject(object? comObject)
    {
        if (comObject is null)
        {
            return;
        }

        try
        {
            Marshal.FinalReleaseComObject(comObject);
        }
        catch (ArgumentException)
        {
        }
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, CoInitialize coInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private sealed class MMDeviceEnumerator
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(EDataFlow dataFlow, DeviceState stateMask, out IntPtr devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice endpoint);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(IntPtr client);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(
            ref Guid interfaceId,
            ClsCtx classContext,
            IntPtr activationParameters,
            [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);

        [PreserveSig]
        int OpenPropertyStore(int storageAccess, out IntPtr properties);

        [PreserveSig]
        int GetId(out IntPtr id);

        [PreserveSig]
        int GetState(out DeviceState state);
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig]
        int Initialize(
            AudioClientShareMode shareMode,
            AudioClientStreamFlags streamFlags,
            long hnsBufferDuration,
            long hnsPeriodicity,
            IntPtr format,
            IntPtr audioSessionGuid);

        [PreserveSig]
        int GetBufferSize(out uint bufferFrameCount);

        [PreserveSig]
        int GetStreamLatency(out long latency);

        [PreserveSig]
        int GetCurrentPadding(out uint paddingFrameCount);

        [PreserveSig]
        int IsFormatSupported(AudioClientShareMode shareMode, IntPtr format, out IntPtr closestMatch);

        [PreserveSig]
        int GetMixFormat(out IntPtr deviceFormat);

        [PreserveSig]
        int GetDevicePeriod(out long defaultDevicePeriod, out long minimumDevicePeriod);

        [PreserveSig]
        int Start();

        [PreserveSig]
        int Stop();

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int SetEventHandle(IntPtr eventHandle);

        [PreserveSig]
        int GetService(ref Guid interfaceId, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig]
        int GetBuffer(
            out IntPtr data,
            out uint frameCount,
            out AudioClientBufferFlags flags,
            out ulong devicePosition,
            out ulong qpcPosition);

        [PreserveSig]
        int ReleaseBuffer(uint frameCount);

        [PreserveSig]
        int GetNextPacketSize(out uint packetFrameCount);
    }

    private enum CoInitialize : uint
    {
        ApartmentThreaded = 2
    }

    private enum EDataFlow
    {
        Render = 0
    }

    private enum ERole
    {
        Console = 0
    }

    [Flags]
    private enum DeviceState : uint
    {
        Active = 0x00000001
    }

    [Flags]
    private enum ClsCtx : uint
    {
        All = 0x17
    }

    private enum AudioClientShareMode
    {
        Shared = 0
    }

    [Flags]
    private enum AudioClientStreamFlags : uint
    {
        Loopback = 0x00020000
    }

    [Flags]
    private enum AudioClientBufferFlags : uint
    {
        Silent = 0x00000002
    }

    private static class AudioClientResult
    {
        public const int BufferEmpty = 0x08890001;
    }
}

internal sealed class WasapiWaveFormat
{
    private const int WaveFormatExMinimumByteCount = 18;
    private const int BlockAlignOffset = 12;
    private const int ExtraSizeOffset = 16;

    private WasapiWaveFormat(byte[] formatBytes, ushort blockAlign)
    {
        FormatBytes = formatBytes;
        BlockAlign = blockAlign;
    }

    public byte[] FormatBytes { get; }

    public ushort BlockAlign { get; }

    public static WasapiWaveFormat FromPointer(IntPtr formatPointer)
    {
        if (formatPointer == IntPtr.Zero)
        {
            throw new ArgumentException("WASAPI 오디오 형식 포인터는 비어 있을 수 없습니다.", nameof(formatPointer));
        }

        var extraSize = unchecked((ushort)Marshal.ReadInt16(formatPointer, ExtraSizeOffset));
        var byteCount = checked(WaveFormatExMinimumByteCount + extraSize);
        var formatBytes = new byte[byteCount];
        Marshal.Copy(formatPointer, formatBytes, 0, byteCount);

        var blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(formatBytes.AsSpan(BlockAlignOffset, sizeof(ushort)));
        if (blockAlign == 0)
        {
            throw new InvalidOperationException("WASAPI 오디오 형식의 block align 값이 올바르지 않습니다.");
        }

        return new WasapiWaveFormat(formatBytes, blockAlign);
    }
}

internal sealed class WasapiWaveFileWriter : IDisposable
{
    private static readonly byte[] RiffChunkId = Encoding.ASCII.GetBytes("RIFF");
    private static readonly byte[] WaveChunkId = Encoding.ASCII.GetBytes("WAVE");
    private static readonly byte[] FormatChunkId = Encoding.ASCII.GetBytes("fmt ");
    private static readonly byte[] DataChunkId = Encoding.ASCII.GetBytes("data");
    private static readonly byte[] SilenceBuffer = new byte[81920];

    private readonly FileStream _stream;
    private readonly long _dataSizeOffset;

    private long _dataBytesWritten;
    private bool _finalized;
    private bool _disposed;

    public WasapiWaveFileWriter(string wavPath, ReadOnlySpan<byte> formatBytes)
    {
        if (string.IsNullOrWhiteSpace(wavPath))
        {
            throw new ArgumentException("WAV 녹음 파일 경로는 비어 있을 수 없습니다.", nameof(wavPath));
        }

        if (formatBytes.Length < 18)
        {
            throw new ArgumentException("WAV fmt 청크에 기록할 오디오 형식 정보가 올바르지 않습니다.", nameof(formatBytes));
        }

        var fullPath = Path.GetFullPath(wavPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _stream = new FileStream(fullPath, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
        WriteHeader(formatBytes);
        _dataSizeOffset = _stream.Position - sizeof(uint);
    }

    public long DataBytesWritten => _dataBytesWritten;

    public void Write(ReadOnlySpan<byte> data)
    {
        EnsureCanWrite();
        if (data.IsEmpty)
        {
            return;
        }

        _stream.Write(data);
        _dataBytesWritten = checked(_dataBytesWritten + data.Length);
    }

    public void Write(IntPtr source, int byteCount)
    {
        if (byteCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(byteCount), "기록할 byte 수는 0 이상이어야 합니다.");
        }

        if (byteCount > 0 && source == IntPtr.Zero)
        {
            throw new ArgumentException("기록할 WASAPI 캡처 버퍼 포인터는 비어 있을 수 없습니다.", nameof(source));
        }

        EnsureCanWrite();
        if (byteCount == 0)
        {
            return;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(Math.Min(byteCount, SilenceBuffer.Length));
        try
        {
            var remaining = byteCount;
            var offset = 0;
            while (remaining > 0)
            {
                var chunkSize = Math.Min(remaining, buffer.Length);
                Marshal.Copy(IntPtr.Add(source, offset), buffer, 0, chunkSize);
                Write(buffer.AsSpan(0, chunkSize));
                offset += chunkSize;
                remaining -= chunkSize;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public void WriteSilence(int byteCount)
    {
        if (byteCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(byteCount), "기록할 silent byte 수는 0 이상이어야 합니다.");
        }

        EnsureCanWrite();
        var remaining = byteCount;
        while (remaining > 0)
        {
            var chunkSize = Math.Min(remaining, SilenceBuffer.Length);
            Write(SilenceBuffer.AsSpan(0, chunkSize));
            remaining -= chunkSize;
        }
    }

    public void FinalizeHeader()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WasapiWaveFileWriter));
        }

        if (_finalized)
        {
            return;
        }

        if (_dataBytesWritten > uint.MaxValue)
        {
            throw new InvalidOperationException("WAV data 청크가 RIFF WAV 크기 제한을 초과했습니다.");
        }

        var riffSize = _stream.Length - 8;
        if (riffSize > uint.MaxValue)
        {
            throw new InvalidOperationException("WAV 파일이 RIFF WAV 크기 제한을 초과했습니다.");
        }

        var currentPosition = _stream.Position;
        _stream.Position = 4;
        WriteUInt32((uint)riffSize);
        _stream.Position = _dataSizeOffset;
        WriteUInt32((uint)_dataBytesWritten);
        _stream.Position = currentPosition;
        _stream.Flush(flushToDisk: true);
        _finalized = true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (!_finalized)
            {
                FinalizeHeader();
            }
        }
        finally
        {
            _stream.Dispose();
            _disposed = true;
        }
    }

    private void WriteHeader(ReadOnlySpan<byte> formatBytes)
    {
        _stream.Write(RiffChunkId);
        WriteUInt32(0);
        _stream.Write(WaveChunkId);
        _stream.Write(FormatChunkId);
        WriteUInt32((uint)formatBytes.Length);
        _stream.Write(formatBytes);
        _stream.Write(DataChunkId);
        WriteUInt32(0);
    }

    private void WriteUInt32(uint value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        _stream.Write(bytes);
    }

    private void EnsureCanWrite()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WasapiWaveFileWriter));
        }

        if (_finalized)
        {
            throw new InvalidOperationException("WAV header finalize 이후에는 data 청크를 추가로 기록할 수 없습니다.");
        }
    }
}
