using System.Buffers.Binary;
using EzShot.NativeBridge;
using Xunit;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeMatroskaAudioTests : IDisposable
{
    private readonly string _folder=Path.Combine(Path.GetTempPath(),"ezshot-mkv-audio-"+Guid.NewGuid().ToString("N"));
    private const string Constant="664c6143800000220100010000000000000001f400300000010000000000000000000000000000000000fff874000000ffd60030de59";

    // 검사 전용 폴더를 독립 생성해 실제 사용자 원본에 접근하지 않습니다.
    public NativeMatroskaAudioTests()=>Directory.CreateDirectory(_folder);

    // 끝 탐색·레이스 내부 복원·취소 후 재사용과 종료 뒤 파일 해제를 검증합니다.
    [Fact]
    public async Task LacedFlacSeekCancelAndRelease()
    {
        var path=Path.Combine(_folder,"레이스.mkv");await File.WriteAllBytesAsync(path,Document("valid"));
        using(var reader=await NativeAudioReader.OpenAsync(path))
        {
            Assert.Equal(8000u,reader.Info.SampleRate);Assert.Equal(1u,reader.Info.Channels);
            var output=new float[513];
            foreach(var target in new long[]{4891,0,257,5120,113,4099,19})
            {
                var block=await reader.ReadAsync(output,target);
                Assert.Equal(target,block.StartFrame);Assert.Equal(Math.Min(513,5120-target),block.FrameCount);
                Assert.All(output.Take(block.FrameCount),sample=>Assert.Equal(.375f,sample));
            }
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>reader.ReadAsync(output,0,cancelled.Token));
            var restored=await reader.ReadAsync(output,0);Assert.Equal(513,restored.FrameCount);
        }
        using var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        Assert.True(exclusive.Length>0);
    }

    // 손상된 패킷은 무음으로 숨기지 않고 오류를 반환한 뒤 파일을 해제합니다.
    [Theory]
    [InlineData("crc")]
    [InlineData("truncated")]
    public async Task DamagedFrameFailsAndReleases(string kind)
    {
        var path=Path.Combine(_folder,"손상.mkv");await File.WriteAllBytesAsync(path,Document(kind));
        using(var reader=await NativeAudioReader.OpenAsync(path))
            await Assert.ThrowsAsync<InvalidDataException>(async()=>await reader.ReadAsync(new float[1024]));
        using var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        Assert.True(exclusive.Length>0);
    }

    // 코덱 설정·트랙 표본률 불일치를 디코더를 열 때 차단합니다.
    [Theory]
    [InlineData("private")]
    [InlineData("rate")]
    public async Task InvalidConfigurationFailsAtOpen(string kind)
    {
        var path=Path.Combine(_folder,"정보오류.mkv");await File.WriteAllBytesAsync(path,Document(kind));
        await Assert.ThrowsAsync<InvalidDataException>(async()=>{using var reader=await NativeAudioReader.OpenAsync(path);});
        using var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        Assert.True(exclusive.Length>0);
    }

    // 동일한 독립 FLAC 골든 프레임을 고정 레이스로 묶어 최소 MKV 문서를 만듭니다.
    private static byte[] Document(string kind)
    {
        var flac=Convert.FromHexString(Constant);var privateData=flac[..42];var frame=flac[42..];
        if(kind=="private")privateData[0]=0;
        if(kind=="crc")frame[^1]^=1;
        if(kind=="truncated")frame=frame[..^1];
        var rate=new byte[8];BinaryPrimitives.WriteInt64BigEndian(rate,BitConverter.DoubleToInt64Bits(kind=="rate"?16000:8000));
        var track=Concat(Element(0xd7,[1]),Element(0x83,[2]),Element(0x86,"A_FLAC"u8.ToArray()),
            Element(0x63a2,privateData),Element(0xe1,Concat(Element(0xb5,rate),Element(0x9f,[1]),Element(0x6264,[4]))));
        var cluster=new List<byte>(Element(0xe7,[0]));
        for(var index=0;index<10;index++)
        {
            var block=new byte[5];block[0]=0x81;BinaryPrimitives.WriteInt16BigEndian(block.AsSpan(1),checked((short)(index*64)));
            block[3]=0x84;block[4]=1;
            cluster.AddRange(Element(0xa3,Concat(block,frame,frame)));
        }
        var scale=new byte[4];BinaryPrimitives.WriteUInt32BigEndian(scale,1000000);
        return Concat(Element(0x1a45dfa3,Element(0x4282,"matroska"u8.ToArray())),
            Element(0x18538067,Concat(Element(0x1549a966,Element(0x2ad7b1,scale)),
                Element(0x1654ae6b,Element(0xae,track)),Element(0x1f43b675,cluster.ToArray()))));
    }

    // 합성 검사 요소의 식별자와 두 바이트 크기를 붙입니다.
    private static byte[] Element(uint id,byte[] bytes)
    {
        Assert.True(bytes.Length<16383);
        var identifier=new byte[4];BinaryPrimitives.WriteUInt32BigEndian(identifier,id);
        var size=new byte[2];BinaryPrimitives.WriteUInt16BigEndian(size,(ushort)(bytes.Length|0x4000));
        return Concat(identifier.SkipWhile(value=>value==0).ToArray(),size,bytes);
    }

    // 작은 검사 구성 요소만 순서대로 합칩니다.
    private static byte[] Concat(params byte[][] values)=>values.SelectMany(value=>value).ToArray();

    // 검사에서 독점 생성한 전용 폴더와 파일만 정리합니다.
    public void Dispose()=>Directory.Delete(_folder,true);
}
