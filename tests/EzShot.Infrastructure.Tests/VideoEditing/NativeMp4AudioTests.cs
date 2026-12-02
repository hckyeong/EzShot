using EzShot.NativeBridge;
using System.Buffers.Binary;
using Xunit;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeMp4AudioTests : IDisposable
{
    private readonly string _folder=Path.Combine(Path.GetTempPath(),"ezshot-mp4-audio-"+Guid.NewGuid().ToString("N"));
    private const string Golden="AAAAGGZ0eXBpc29tAAAAAGlzb21tcDQyAAAAaG1kYXQBGCAHARggBwEYIAcBGCAHARggBwEYIAcBGCAHARggBwEYIAcBGCAHARggBwEYIAcBGCAHARggBwEYIAcBGCAHARggBwEYIAcBGCAHARggBwEYIAcBGCAHARggBwEYIAcAAAKgbW9vdgAAAGxtdmhkAAAAAAAAAAAAAAAAAAAD6AAAC4AAAQAAAQAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAgAAAix0cmFrAAAAXHRraGQAAAAHAAAAAAAAAAAAAAABAAAAAAAAC4AAAAAAAAAAAAAAAAABAAAAAAEAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAAkZWR0cwAAABxlbHN0AAAAAAAAAAEAAAuAAAAEAAABAAAAAAGkbWRpYQAAACBtZGhkAAAAAAAAAAAAAAAAAAAfQAAAYABVxAAAAAAAIWhkbHIAAAAAAAAAAHNvdW4AAAAAAAAAAAAAAAAAAAABW21pbmYAAAAQc21oZAAAAAAAAAAAAAAAJGRpbmYAAAAcZHJlZgAAAAAAAAABAAAADHVybCAAAAABAAABH3N0YmwAAABbc3RzZAAAAAAAAAABAAAAS21wNGEAAAAAAAAAAQAAAAAAAAAAAAEAEAAAAAAfQAAAAAAAJ2VzZHMAAAAAAxkAAQAEEUAVAAAAAAD6AAAA+gAFAhWIBgECAAAAGHN0dHMAAAAAAAAAAQAAABgAAAQAAAAAHHN0c2MAAAAAAAAAAQAAAAEAAAAYAAAAAQAAAHRzdHN6AAAAAAAAAAAAAAAYAAAABAAAAAQAAAAEAAAABAAAAAQAAAAEAAAABAAAAAQAAAAEAAAABAAAAAQAAAAEAAAABAAAAAQAAAAEAAAABAAAAAQAAAAEAAAABAAAAAQAAAAEAAAABAAAAAQAAAAEAAAAFHN0Y28AAAAAAAAAAQAAACA=";

    // 독립 생성한 AAC 무음·편집 목록 골든 파일을 검사 전용 경로에 준비합니다.
    public NativeMp4AudioTests()=>Directory.CreateDirectory(_folder);

    // 분할 컨테이너 검사에도 동일한 독립 AAC 본문을 제공합니다.
    internal static byte[] GoldenBytes()=>Convert.FromBase64String(Golden);

    // 새 핸들 탐색·끝 경계·취소 후 재사용과 종료 후 파일 해제를 검증합니다.
    [Fact]
    public async Task EditedAacSeekCancelAndRelease()
    {
        var path=Path.Combine(_folder,"표본.m4a");await File.WriteAllBytesAsync(path,Convert.FromBase64String(Golden));
        using(var reader=await NativeAudioReader.OpenAsync(path))
        {
            Assert.Equal(23552,reader.Info.TotalFrames);Assert.Equal(8000u,reader.Info.SampleRate);Assert.Equal(1u,reader.Info.Channels);
            var output=new float[513];
            foreach(var target in new long[]{23535,0,1023,1024,16383,23552,24052,11})
            {
                var block=await reader.ReadAsync(output,target);
                Assert.Equal(Math.Min(target,23552),block.StartFrame);Assert.Equal(Math.Clamp(23552-target,0,513),block.FrameCount);
                Assert.All(output.Take(block.FrameCount),sample=>Assert.Equal(0f,sample));
            }
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>reader.ReadAsync(output,0,cancelled.Token));
            var restored=await reader.ReadAsync(output,0);Assert.Equal(513,restored.FrameCount);
        }
        using var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Assert.True(exclusive.Length>0);
    }

    // 파일 뒷부분 읽기가 실패해도 같은 핸들로 남아 있는 앞부분을 다시 탐색할 수 있습니다.
    [Fact]
    public async Task FailedReadDoesNotReuseInvalidDecoderState()
    {
        var path=Path.Combine(_folder,"중간실패.m4a");await File.WriteAllBytesAsync(path,SparseSampleFile());
        using var reader=await NativeAudioReader.OpenAsync(path);var output=new float[513];
        Assert.Equal(513,(await reader.ReadAsync(output,0)).FrameCount);
        using(var changed=new FileStream(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete))changed.SetLength(32+10*65536);
        await Assert.ThrowsAsync<InvalidDataException>(async()=>await reader.ReadAsync(output,16000));
        var restored=await reader.ReadAsync(output,0);Assert.Equal(513,restored.FrameCount);
        Assert.All(output.Take(restored.FrameCount),sample=>Assert.Equal(0f,sample));
    }

    // 청크를 충분히 떨어뜨려 파일 절단 뒤의 실패가 이미 읽어 둔 패킷으로 가려지지 않게 합니다.
    private static byte[] SparseSampleFile()
    {
        var original=Convert.FromBase64String(Golden);
        using var stream=new MemoryStream();stream.Write(original.AsSpan(0,24));
        var media=new byte[8+24*65536];BinaryPrimitives.WriteInt32BigEndian(media,media.Length);"mdat"u8.CopyTo(media.AsSpan(4));
        for(int i=0;i<24;i++) original.AsSpan(32+i*4,4).CopyTo(media.AsSpan(8+i*65536));
        stream.Write(media);stream.Write(RewriteSampleTables(original.AsSpan(128)));return stream.ToArray();
    }

    // 독립 표본의 청크 표를 바꾸면서 상위 MP4 상자 길이도 함께 갱신합니다.
    private static byte[] RewriteSampleTables(ReadOnlySpan<byte> data)
    {
        using var result=new MemoryStream();
        while(!data.IsEmpty)
        {
            int size=BinaryPrimitives.ReadInt32BigEndian(data);var kind=data.Slice(4,4);var body=data.Slice(8,size-8).ToArray();
            if(kind.SequenceEqual("stsc"u8)) BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(12),1);
            else if(kind.SequenceEqual("stco"u8))
            {
                body=new byte[8+24*4];BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(4),24);
                for(int i=0;i<24;i++)BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(8+i*4),32+i*65536);
            }
            else if(kind.SequenceEqual("moov"u8)||kind.SequenceEqual("trak"u8)||kind.SequenceEqual("mdia"u8)||kind.SequenceEqual("minf"u8)||kind.SequenceEqual("stbl"u8))body=RewriteSampleTables(body);
            var header=new byte[8];BinaryPrimitives.WriteInt32BigEndian(header,8+body.Length);kind.CopyTo(header.AsSpan(4));
            result.Write(header);result.Write(body);data=data[size..];
        }
        return result.ToArray();
    }

    // 외부 URL 참조와 파일 밖 청크 위치를 파일을 열 때 거절합니다.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidReferencesFailAndRelease(bool outside)
    {
        var bytes=Convert.FromBase64String(Golden);
        if(outside){var index=bytes.AsSpan().IndexOf("stco"u8);bytes.AsSpan(index+12,4).Fill(255);}
        else{var index=bytes.AsSpan().IndexOf("url "u8);bytes[index+7]=0;}
        var path=Path.Combine(_folder,"잘못된참조.m4a");await File.WriteAllBytesAsync(path,bytes);
        await Assert.ThrowsAsync<InvalidDataException>(async()=>{using var reader=await NativeAudioReader.OpenAsync(path);});
        using var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Assert.True(exclusive.Length>0);
    }

    // 이 검사에서 만든 전용 임시 폴더만 정리합니다.
    public void Dispose()=>Directory.Delete(_folder,true);
}
