using System.Buffers.Binary;
using EzShot.NativeBridge;
using Xunit;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeAacAudioTests : IDisposable
{
    private readonly string _folder=Path.Combine(Path.GetTempPath(),"ezshot-aac-"+Guid.NewGuid().ToString("N"));

    // 검사 전용 폴더를 생성해 실제 캡처·사용자 원본과 분리합니다.
    public NativeAacAudioTests()=>Directory.CreateDirectory(_folder);

    // AAC 무음 골든 프레임으로 레이스·여러 프레임 시작 패딩·탐색·취소·파일 해제를 검증합니다.
    [Theory]
    [InlineData(0L,0L)]
    [InlineData(128000000L,3625000L)]
    [InlineData(176000000L,0L)]
    public async Task PaddingSeekCancelAndRelease(long delay,long padding)
    {
        var path=Path.Combine(_folder,"표본.mkv");
        await File.WriteAllBytesAsync(path,Document(delay,padding,false));
        var length=24*1024-(delay*8000+500000000)/1000000000-(padding*8000+500000000)/1000000000;
        using(var reader=await NativeAudioReader.OpenAsync(path))
        {
            Assert.Equal(8000u,reader.Info.SampleRate);Assert.Equal(1u,reader.Info.Channels);Assert.Equal(4u,reader.Info.ChannelMask);
            var output=new float[513];
            foreach(var target in new long[]{length-17,0,1023,1024,16383,length,length+500,11})
            {
                var block=await reader.ReadAsync(output,target);
                Assert.Equal(Math.Min(target,length),block.StartFrame);
                Assert.Equal(Math.Clamp(length-target,0,513),block.FrameCount);
                Assert.All(output.Take(block.FrameCount),sample=>Assert.Equal(0f,sample));
            }
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>reader.ReadAsync(output,0,cancelled.Token));
            var resumed=await reader.ReadAsync(output,0);Assert.Equal(513,resumed.FrameCount);
            Assert.All(output.Take(resumed.FrameCount),sample=>Assert.Equal(0f,sample));
        }
        using var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        Assert.True(exclusive.Length>0);
    }

    // PNS 잡음의 누적 상태가 새 핸들·앞뒤 탐색에서도 순차 읽기와 완전히 같아야 합니다.
    [Fact]
    public async Task NoiseStateIsStableAcrossColdAndRepeatedSeeks()
    {
        var frame=Convert.FromHexString(
            "2178CDFAE7E000A1A18D34CC1D2B8DFF592F72F35B99C6C95105DB5B9C32027E2ADE4436817F23E1D304E78A75DFCBEA95126EB5877F6B4C6359E0E8899328CE04DB199D25B6860634D37874A4FEB25EF4F5F1B9BCE09537056EA4AA9550293D544B59B82DC2485D597FCB268766659190E3C7F0255A3F0D8C1B38");
        var path=Path.Combine(_folder,"잡음상태.mkv");
        await File.WriteAllBytesAsync(path,Document(0,0,false,frame));
        using var reader=await NativeAudioReader.OpenAsync(path);
        var expected=new float[24*1024*2];
        Assert.Equal(expected.Length/2,(await reader.ReadAsync(expected)).FrameCount);
        Assert.Contains(expected,sample=>Math.Abs(sample)>0.001f);
        foreach(var target in new long[]{4801,0,8193,20479,17,8193,0})
        {
            var actual=new float[513*2];
            var block=await reader.ReadAsync(actual,target);
            Assert.Equal(target,block.StartFrame);Assert.Equal(actual.Length/2,block.FrameCount);
            Assert.Equal(expected.AsSpan((int)target*2,actual.Length).ToArray(),actual);
            using var cold=await NativeAudioReader.OpenAsync(path);
            var coldSamples=new float[513*2];
            var coldBlock=await cold.ReadAsync(coldSamples,target);
            Assert.Equal(target,coldBlock.StartFrame);Assert.Equal(coldSamples.Length/2,coldBlock.FrameCount);
            Assert.Equal(actual,coldSamples);
        }
    }

    // 코덱 설정과 다른 트랙 표본률을 거절하고 실패 후에도 파일을 반환합니다.
    [Fact]
    public async Task MismatchedRateFailsAndReleases()
    {
        var path=Path.Combine(_folder,"정보오류.mkv");await File.WriteAllBytesAsync(path,Document(0,0,true));
        await Assert.ThrowsAsync<InvalidDataException>(async()=>{using var reader=await NativeAudioReader.OpenAsync(path);});
        using var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        Assert.True(exclusive.Length>0);
    }

    // 단일 AAC 프레임을 넘는 제거 패딩을 무음·빈 성공 결과로 숨기지 않습니다.
    [Fact]
    public async Task OversizedDiscardPaddingFails()
    {
        var path=Path.Combine(_folder,"패딩오류.mkv");await File.WriteAllBytesAsync(path,Document(0,128125000,false));
        using(var reader=await NativeAudioReader.OpenAsync(path))
            await Assert.ThrowsAsync<InvalidDataException>(async()=>await reader.ReadAsync(new float[32768]));
        using var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        Assert.True(exclusive.Length>0);
    }

    // 다음 블록의 잘못된 트랙 번호로 실패해도 앞부분을 같은 핸들에서 다시 해독합니다.
    [Fact]
    public async Task FailedSequentialReadCanSeekBack()
    {
        var bytes=Document(128000000,0,false);
        var first=bytes.AsSpan().IndexOf(Convert.FromHexString("0118200701182007"));
        var next=first+8+bytes.AsSpan(first+8).IndexOf(Convert.FromHexString("0118200701182007"));
        next=next+8+bytes.AsSpan(next+8).IndexOf(Convert.FromHexString("0118200701182007"));
        bytes[next-5]=0;
        var path=Path.Combine(_folder,"중간실패.mkv");await File.WriteAllBytesAsync(path,bytes);
        using var reader=await NativeAudioReader.OpenAsync(path);var output=new float[513];
        Assert.Equal(513,(await reader.ReadAsync(output)).FrameCount);
        await Assert.ThrowsAsync<InvalidDataException>(async()=>await reader.ReadAsync(new float[8192]));
        var restored=await reader.ReadAsync(output,1024);Assert.Equal(513,restored.FrameCount);
        Assert.All(output.Take(restored.FrameCount),sample=>Assert.Equal(0f,sample));
    }

    // 외부 도구 실행 없이 검증된 AAC-LC 무음 또는 잡음 본문을 고정 레이스 MKV로 묶습니다.
    private static byte[] Document(long delay,long padding,bool wrongRate,byte[]? frame=null)
    {
        var rate=new byte[8];BinaryPrimitives.WriteInt64BigEndian(rate,BitConverter.DoubleToInt64Bits(frame is null?(wrongRate?16000:8000):48000));
        var delayBytes=new byte[8];BinaryPrimitives.WriteInt64BigEndian(delayBytes,delay);
        var track=Concat(Element(0xd7,[1]),Element(0x83,[2]),Element(0x86,"A_AAC"u8.ToArray()),
            Element(0x63a2,frame is null?[0x15,0x88]:[0x11,0x90]),Element(0x56aa,delayBytes),Element(0xe1,Concat(Element(0xb5,rate),Element(0x9f,frame is null?[1]:[2]))));
        var cluster=new List<byte>(Element(0xe7,[0]));
        for(var index=0;index<12;index++)
        {
            var block=new byte[5];block[0]=0x81;BinaryPrimitives.WriteInt16BigEndian(block.AsSpan(1),(short)(index*(frame is null?256:43)));
            block[3]=0x84;block[4]=1;
            var body=Concat(block,frame is null?Convert.FromHexString("0118200701182007"):Concat(frame,frame));
            if(index==11&&padding!=0)
            {
                body[3]=4;var bytes=new byte[8];BinaryPrimitives.WriteInt64BigEndian(bytes,padding);
                cluster.AddRange(Element(0xa0,Concat(Element(0xa1,body),Element(0x75a2,bytes))));
            }
            else cluster.AddRange(Element(0xa3,body));
        }
        var scale=new byte[4];BinaryPrimitives.WriteUInt32BigEndian(scale,1000000);
        return Concat(Element(0x1a45dfa3,Element(0x4282,"matroska"u8.ToArray())),
            Element(0x18538067,Concat(Element(0x1549a966,Element(0x2ad7b1,scale)),
                Element(0x1654ae6b,Element(0xae,track)),Element(0x1f43b675,cluster.ToArray()))));
    }

    // 짧은 골든 문서 요소에 식별자와 크기를 붙입니다.
    private static byte[] Element(uint id,byte[] bytes)
    {
        Assert.True(bytes.Length<16383);
        var identifier=new byte[4];BinaryPrimitives.WriteUInt32BigEndian(identifier,id);
        var size=new byte[2];BinaryPrimitives.WriteUInt16BigEndian(size,(ushort)(bytes.Length|0x4000));
        return Concat(identifier.SkipWhile(value=>value==0).ToArray(),size,bytes);
    }

    // 작은 검사 요소를 문서 순서대로 합칩니다.
    private static byte[] Concat(params byte[][] values)=>values.SelectMany(value=>value).ToArray();

    // 이 검사에서 독점 생성한 임시 폴더만 정리합니다.
    public void Dispose()=>Directory.Delete(_folder,true);
}
