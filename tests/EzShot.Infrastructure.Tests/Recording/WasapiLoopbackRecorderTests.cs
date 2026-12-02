using System.Text;
using EzShot.Infrastructure.Recording;
using WasapiWaveFileWriter = EzShot.NativeBridge.NativeCaptureWaveWriter;

namespace EzShot.Infrastructure.Tests.Recording;

public sealed class WasapiLoopbackRecorderTests : IDisposable
{
    private readonly string _testDirectory;

    public WasapiLoopbackRecorderTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), "EzShot.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDirectory);
    }

    [Fact]
    public void Constructor_Throws_When_Capture_Factory_Is_Null()
    {
        Assert.Throws<ArgumentNullException>(() => new WasapiLoopbackRecorder(null!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void StartRecording_Throws_When_Wav_Path_Is_Blank(string? wavPath)
    {
        var recorder = new WasapiLoopbackRecorder(new ThrowingWasapiLoopbackCaptureFactory());

        Assert.Throws<ArgumentException>(() => recorder.StartRecording(wavPath!));
    }

    [Fact]
    public void WavFileWriter_Writes_Riff_Fmt_And_Finalized_Data_Chunks()
    {
        var wavPath = Path.Combine(_testDirectory, "system-audio.wav");
        var formatBytes = CreateWaveFormatExtensibleBytes(blockAlign: 4);
        var sampleBytes = new byte[] { 1, 2, 3, 4, 5, 6 };

        using (var writer = new WasapiWaveFileWriter(wavPath, formatBytes))
        {
            writer.Write(sampleBytes);
            writer.WriteSilence(4);
        }

        var bytes = File.ReadAllBytes(wavPath);
        var expectedDataSize = sampleBytes.Length + 4;

        Assert.Equal("RIFF", ReadAscii(bytes, 0, 4));
        Assert.Equal((uint)(bytes.Length - 8), ReadUInt32(bytes, 4));
        Assert.Equal("WAVE", ReadAscii(bytes, 8, 4));
        Assert.Equal("fmt ", ReadAscii(bytes, 12, 4));
        Assert.Equal((uint)formatBytes.Length, ReadUInt32(bytes, 16));
        Assert.Equal(formatBytes, bytes.Skip(20).Take(formatBytes.Length).ToArray());

        var dataChunkOffset = 20 + formatBytes.Length;
        Assert.Equal("data", ReadAscii(bytes, dataChunkOffset, 4));
        Assert.Equal((uint)expectedDataSize, ReadUInt32(bytes, dataChunkOffset + 4));
        Assert.Equal(sampleBytes, bytes.Skip(dataChunkOffset + 8).Take(sampleBytes.Length).ToArray());
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, bytes.Skip(dataChunkOffset + 8 + sampleBytes.Length).Take(4).ToArray());
    }

    [Fact]
    public void WavFileWriter_FinalizeHeader_Updates_Header_Without_Dispose()
    {
        var wavPath = Path.Combine(_testDirectory, "finalized.wav");
        var formatBytes = CreateWaveFormatExBytes(blockAlign: 2);

        using (var writer = new WasapiWaveFileWriter(wavPath, formatBytes))
        {
            writer.Write(new byte[] { 10, 20, 30, 40 });
            writer.FinalizeHeader();
        }

        var bytes = File.ReadAllBytes(wavPath);
        var dataChunkOffset = 20 + formatBytes.Length;

        Assert.Equal((uint)(bytes.Length - 8), ReadUInt32(bytes, 4));
        Assert.Equal(4u, ReadUInt32(bytes, dataChunkOffset + 4));
    }

    [Fact]
    public void WavFileWriter_Rejects_Write_After_FinalizeHeader()
    {
        var wavPath = Path.Combine(_testDirectory, "closed-data.wav");
        var formatBytes = CreateWaveFormatExBytes(blockAlign: 2);

        using var writer = new WasapiWaveFileWriter(wavPath, formatBytes);
        writer.Write(new byte[] { 10, 20, 30, 40 });
        writer.FinalizeHeader();

        Assert.Throws<InvalidOperationException>(() => writer.Write(new byte[] { 50 }));
    }

    // 헤더만 있는 WAV는 제외하고 실제 무음 샘플과 일반 오디오는 저장 입력에 남깁니다.
    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(16, 0, true)]
    [InlineData(16, 42, true)]
    public async Task CompletedSession_Uses_Recorded_Data_Instead_Of_File_Length(
        int dataLength, byte sampleValue, bool expectedAudio)
    {
        var wavPath = Path.Combine(_testDirectory, "completed.wav");
        using var cancellation = new CancellationTokenSource();
        var completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new WasapiLoopbackRecordingSession(wavPath, cancellation, completion);
        var writer = new WasapiWaveFileWriter(wavPath, CreateWaveFormatExtensibleBytes(blockAlign: 8));
        using (writer)
        {
            if (sampleValue == 0)
            {
                writer.WriteSilence(dataLength);
            }
            else
            {
                writer.Write(Enumerable.Repeat(sampleValue, dataLength).ToArray());
            }
        }

        session.CompleteRecording(writer.DataBytesWritten);
        await session.StopAsync();

        Assert.True(new FileInfo(wavPath).Length > 0);
        Assert.Equal(expectedAudio ? wavPath : null, session.GetRecordedAudioPath());
    }

    // 녹음 중의 기본 기록량을 빈 WAV로 오인해 저장하지 않도록 완료 전 조회를 거부합니다.
    [Fact]
    public void Session_Rejects_Audio_Path_Query_Before_Completion()
    {
        using var cancellation = new CancellationTokenSource();
        var completion = new TaskCompletionSource<object?>();
        var session = new WasapiLoopbackRecordingSession("pending.wav", cancellation, completion);

        Assert.Throws<InvalidOperationException>(() => session.GetRecordedAudioPath());
    }

    // 녹음 실패는 빈 오디오로 대체하지 않고 중지 호출에서 원래 오류를 전달합니다.
    [Fact]
    public async Task FailedSession_Does_Not_Return_A_Video_Only_Fallback()
    {
        using var cancellation = new CancellationTokenSource();
        var completion = new TaskCompletionSource<object?>();
        var session = new WasapiLoopbackRecordingSession("failed.wav", cancellation, completion);
        var error = new IOException("오디오 기록 실패 표본");
        completion.SetException(error);

        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => session.StopAsync()));
        Assert.Throws<InvalidOperationException>(() => session.GetRecordedAudioPath());
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }

    private static byte[] CreateWaveFormatExBytes(ushort blockAlign)
    {
        var bytes = new byte[18];
        WriteUInt16(bytes, 0, 1);
        WriteUInt16(bytes, 2, 2);
        WriteUInt32(bytes, 4, 48_000);
        WriteUInt32(bytes, 8, 48_000u * blockAlign);
        WriteUInt16(bytes, 12, blockAlign);
        WriteUInt16(bytes, 14, 16);
        WriteUInt16(bytes, 16, 0);
        return bytes;
    }

    private static byte[] CreateWaveFormatExtensibleBytes(ushort blockAlign)
    {
        var bytes = new byte[40];
        WriteUInt16(bytes, 0, 0xFFFE);
        WriteUInt16(bytes, 2, 2);
        WriteUInt32(bytes, 4, 48_000);
        WriteUInt32(bytes, 8, 48_000u * blockAlign);
        WriteUInt16(bytes, 12, blockAlign);
        WriteUInt16(bytes, 14, 32);
        WriteUInt16(bytes, 16, 22);
        WriteUInt16(bytes, 18, 32);
        WriteUInt32(bytes, 20, 3);
        var subFormat = new Guid("00000003-0000-0010-8000-00AA00389B71").ToByteArray();
        Array.Copy(subFormat, 0, bytes, 24, subFormat.Length);
        return bytes;
    }

    private static string ReadAscii(byte[] bytes, int offset, int count)
    {
        return Encoding.ASCII.GetString(bytes, offset, count);
    }

    private static uint ReadUInt32(byte[] bytes, int offset)
    {
        return BitConverter.ToUInt32(bytes, offset);
    }

    private static void WriteUInt16(byte[] bytes, int offset, ushort value)
    {
        BitConverter.GetBytes(value).CopyTo(bytes, offset);
    }

    private static void WriteUInt32(byte[] bytes, int offset, uint value)
    {
        BitConverter.GetBytes(value).CopyTo(bytes, offset);
    }

    private sealed class ThrowingWasapiLoopbackCaptureFactory : IWasapiLoopbackCaptureFactory
    {
        public WasapiLoopbackRecordingSession Start(string wavPath)
        {
            throw new InvalidOperationException($"장치 접근 테스트가 호출되면 안 됩니다. 경로: {wavPath}");
        }
    }
}
