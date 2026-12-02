using System.Buffers.Binary;
using EzShot.Infrastructure.Recording;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class NativeLoopbackCaptureTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "EzShot.Tests", Guid.NewGuid().ToString("N"));

    // 녹음 검증은 사용자 파일과 분리된 임시 폴더만 사용합니다.
    public NativeLoopbackCaptureTests() => Directory.CreateDirectory(directory);

    // 시작 전 취소는 장치나 파일을 열지 않고 전달됩니다.
    [Fact]
    public void CancelledStartDoesNotCreateOutput()
    {
        var path = Path.Combine(directory, "cancelled.wav");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(() => NativeLoopbackCapture.Record(path, _ => Assert.Fail("시작되지 않아야 합니다."), stop.Token));
        Assert.False(File.Exists(path));
    }

    // 기존 파일과 잘못된 장치 형식은 녹음 초기화로 손상되지 않습니다.
    [Fact]
    public void NativeWriterPreservesExistingFileAndRejectsMalformedFormat()
    {
        var path = Path.Combine(directory, "existing.wav");
        byte[] original = [19, 42, 7];
        File.WriteAllBytes(path, original);
        Assert.Throws<IOException>(() => new NativeCaptureWaveWriter(path, PcmFormat()));
        Assert.Equal(original, File.ReadAllBytes(path));
        var invalid = PcmFormat();
        invalid[16] = 22;
        var invalidPath = Path.Combine(directory, "invalid.wav");
        Assert.Throws<ArgumentException>(() => new NativeCaptureWaveWriter(invalidPath, invalid));
        Assert.False(File.Exists(invalidPath));
    }

    // 바이트 수가 홀수인 PCM도 패딩을 데이터 길이와 구분하고 반복 종료 후 파일을 해제합니다.
    [Fact]
    public void NativeWriterPadsOddDataAndReleasesFile()
    {
        var path = Path.Combine(directory, "odd.wav");
        var writer = new NativeCaptureWaveWriter(path, PcmFormat());
        writer.Write(new byte[] { 1, 2, 3 });
        writer.Dispose();
        writer.Dispose();
        Assert.Equal(3, writer.DataBytesWritten);
        using var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        Assert.Equal(bytes.Length - 8, (long)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        Assert.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(42)));
        Assert.Equal(new byte[] { 1, 2, 3, 0 }, bytes[46..]);
    }

    // 동시 중지와 호출자 대기 취소가 실제 녹음 종료 완료를 앞당기지 않습니다.
    [Fact]
    public async Task SessionWaitCancellationDoesNotPublishUnfinishedAudio()
    {
        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        var session = new WasapiLoopbackRecordingSession("pending.wav", stop, completion);
        using var wait = new CancellationTokenSource();
        wait.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.StopAsync(wait.Token));
        Assert.True(stop.IsCancellationRequested);
        Assert.Throws<InvalidOperationException>(() => session.GetRecordedAudioPath());
        var stopped = session.StopAsync();
        Assert.False(stopped.IsCompleted);
        session.CompleteRecording(0);
        await stopped;
        await session.DisposeAsync();
        Assert.Null(session.GetRecordedAudioPath());
    }

    // 작은 모노 PCM 형식은 실제 저장 경계 검증에만 사용합니다.
    private static byte[] PcmFormat()
    {
        var value = new byte[18];
        BinaryPrimitives.WriteUInt16LittleEndian(value, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(value.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(value.AsSpan(4), 8000);
        BinaryPrimitives.WriteUInt32LittleEndian(value.AsSpan(8), 8000);
        BinaryPrimitives.WriteUInt16LittleEndian(value.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(value.AsSpan(14), 8);
        return value;
    }

    // 이 검사가 만든 녹음 표본만 제거합니다.
    public void Dispose() => Directory.Delete(directory, recursive: true);
}
