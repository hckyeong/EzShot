using System.Buffers.Binary;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeMp3AudioTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EzShotMp3Tests", Guid.NewGuid().ToString("N"));
    // 사용자 원본과 분리된 검사 경로를 준비합니다.
    public NativeMp3AudioTests() => Directory.CreateDirectory(_root);

    // 표준 무음 프레임으로 패딩·끝 경계·반복 탐색·취소·파일 수명을 확인합니다.
    [Theory]
    [InlineData(576, 1152)] [InlineData(1600, 800)] [InlineData(576, 0)]
    public async Task PaddingSeekingCancellationAndRelease(int delay, int padding)
    {
        var path = Path.Combine(_root, "한글 무음.mp3");
        await File.WriteAllBytesAsync(path, Document(delay, padding));
        var length = 12 * 1152 - delay - Math.Max(529, padding);
        using (var reader = await NativeAudioReader.OpenAsync(path))
        {
            Assert.Equal(48000u, reader.Info.SampleRate); Assert.Equal(2u, reader.Info.Channels);
            Assert.Equal(length, reader.Info.TotalFrames);
            var buffer = new float[503 * 2];
            foreach (var position in new long[] { length - 17, 0, 1, 1151, 1152, 5000, length, length + 1, 7 })
            {
                var block = await reader.ReadAsync(buffer, position);
                Assert.Equal(Math.Min(position, length), block.StartFrame);
                Assert.Equal(Math.Clamp(length - position, 0, 503), block.FrameCount);
                Assert.All(buffer.Take(block.FrameCount * 2), value => Assert.Equal(0, value));
            }
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(buffer, 0, cancel.Token));
            Assert.Equal(503, (await reader.ReadAsync(buffer, 0)).FrameCount);
        }
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }

    // 잘린 프레임·개수 불일치·손상된 태그를 거절하고 실패 후 파일을 반환합니다.
    [Fact]
    public async Task InvalidIndexFailsWithoutHoldingFile()
    {
        var original = Document(576, 1152);
        var badCount = original.ToArray(); BinaryPrimitives.WriteUInt32BigEndian(badCount.AsSpan(44), 500);
        var badHeader = original.ToArray(); badHeader[384 * 5] = 0;
        byte[] badId3 = [73,68,51,4,0,0,127,127,127,127, ..original];
        var badApe = new byte[32]; "APETAGEX"u8.CopyTo(badApe);
        BinaryPrimitives.WriteUInt32LittleEndian(badApe.AsSpan(8), 2000);
        BinaryPrimitives.WriteUInt32LittleEndian(badApe.AsSpan(12), uint.MaxValue);
        foreach (var bytes in new[] { original[..^1], badCount, badHeader, badId3, [..original, ..badApe] })
        {
            var path = Path.Combine(_root, Guid.NewGuid() + ".mp3"); await File.WriteAllBytesAsync(path, bytes);
            await Assert.ThrowsAsync<InvalidDataException>(async () => { using var reader = await NativeAudioReader.OpenAsync(path); });
            using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.Equal(bytes.Length, exclusive.Length);
        }
    }

    // 음원 뒤의 APE·ID3 메타데이터를 오디오 프레임으로 읽지 않습니다.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task TrailingMetadataKeepsAudioBounds(bool headerPresent)
    {
        var audio = Document(576, 1152);
        var footer = new byte[32]; "APETAGEX"u8.CopyTo(footer);
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(8), 2000);
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(12), 32);
        BinaryPrimitives.WriteUInt32LittleEndian(footer.AsSpan(20), headerPresent ? 0x80000000u : 0u);
        var header = footer.ToArray(); BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), 0xa0000000);
        var id3 = new byte[128]; "TAG"u8.CopyTo(id3);
        var path = Path.Combine(_root, "꼬리 태그.mp3");
        await File.WriteAllBytesAsync(path, [..audio, ..(headerPresent ? header : Array.Empty<byte>()), ..footer, ..id3]);
        using var reader = await NativeAudioReader.OpenAsync(path);
        Assert.Equal(12096, reader.Info.TotalFrames);
        Assert.Equal(17, (await reader.ReadAsync(new float[100], reader.Info.TotalFrames - 17)).FrameCount);
    }

    // 비트 저장소가 없는 표준 Layer III 무음과 Xing 길이·LAME 패딩 정보를 작성합니다.
    private static byte[] Document(int delay, int padding)
    {
        var bytes = new byte[384 * 13];
        for (var frame = 0; frame < 13; frame++) BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(frame * 384), 0xfffb9400);
        "Info"u8.CopyTo(bytes.AsSpan(36)); BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(40), 1);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(44), 12); "LAME3.100"u8.CopyTo(bytes.AsSpan(48));
        bytes[69] = (byte)(delay >> 4); bytes[70] = (byte)((delay & 15) << 4 | padding >> 8); bytes[71] = (byte)padding;
        return bytes;
    }

    // 이번 검사에서 만든 고유 폴더만 정리합니다.
    public void Dispose() => Directory.Delete(_root, true);
}
