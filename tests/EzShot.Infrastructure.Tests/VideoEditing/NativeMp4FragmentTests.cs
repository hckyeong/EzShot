using System.Buffers.Binary;
using System.Text;
using EzShot.NativeBridge;
using Xunit;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeMp4FragmentTests : IDisposable
{
    private readonly string _folder=Path.Combine(Path.GetTempPath(),"ezshot-mp4-fragment-"+Guid.NewGuid().ToString("N"));

    // 이 검사에서 생성하는 표본만 담을 고유 폴더를 만듭니다.
    public NativeMp4FragmentTests()=>Directory.CreateDirectory(_folder);

    // 절대·상대·암시 주소, 음수 오프셋, 복수 실행 표와 시각 상속을 같은 소리로 해독합니다.
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)]
    public async Task IndependentFragmentsPreserveEditedSamples(int mode)
    {
        var path=Path.Combine(_folder,"분할.m4a");await File.WriteAllBytesAsync(path,Build(mode));
        using(var reader=await NativeAudioReader.OpenAsync(path))
        {
            Assert.Equal(23552,reader.Info.TotalFrames);Assert.Equal(8000u,reader.Info.SampleRate);
            var output=new float[2051];
            foreach(var target in new long[]{22500,0,11263,12288,23552,7000})
            {
                var block=await reader.ReadAsync(output,target);
                Assert.Equal(target,block.StartFrame);Assert.Equal(Math.Min(2051,23552-target),block.FrameCount);
                Assert.All(output.Take(block.FrameCount),value=>Assert.Equal(0f,value));
            }
        }
        using var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        Assert.True(exclusive.Length>0);
    }

    // 샘플 주소·시간 역행·잘린 표·존재하지 않는 트랙을 열기 단계에서 거절합니다.
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task BrokenFragmentsFailAndRelease(int mutation)
    {
        var bytes=Build(0);var trun=bytes.AsSpan().IndexOf("trun"u8);
        if(mutation==0)BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(trun+12),4);
        else if(mutation==1)
        {
            var first=bytes.AsSpan().IndexOf("tfdt"u8);var second=first+4+bytes.AsSpan(first+4).IndexOf("tfdt"u8);
            BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(second+8),1);
        }
        else if(mutation==2)BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(trun+4),0x201);
        else{var tfhd=bytes.AsSpan().IndexOf("tfhd"u8);BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(tfhd+8),2);}
        var path=Path.Combine(_folder,"잘못된분할.m4a");await File.WriteAllBytesAsync(path,bytes);
        await Assert.ThrowsAsync<InvalidDataException>(async()=>{using var reader=await NativeAudioReader.OpenAsync(path);});
        using var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);Assert.True(exclusive.Length>0);
    }

    // 기존 무음 패킷을 두 조각에 나누고 검사별 주소 표를 독립 작성합니다.
    private static byte[] Build(int mode)
    {
        var original=NativeMp4AudioTests.GoldenBytes();using var stream=new MemoryStream();
        stream.Write(original.AsSpan(0,24));stream.Write(EmptyInitialization(original.AsSpan(128)));
        for(int part=0;part<2;part++)
        {
            var media=Box("mdat",original.AsSpan(32+part*48,48).ToArray());long mediaPosition=stream.Position+8;
            if(mode==3)stream.Write(media);
            long offset=stream.Position;
            var placeholder=Fragment(part,mode,0,0);
            if(mode!=3)mediaPosition=offset+placeholder.Length+8;
            var moof=Fragment(part,mode,mediaPosition,checked((int)(mediaPosition-offset)));
            stream.Write(moof);if(mode!=3)stream.Write(media);
        }
        return stream.ToArray();
    }

    // 초기 샘플 표를 비우고 조각의 기본 길이·크기를 별도 트랙 확장 상자에 기록합니다.
    private static byte[] EmptyInitialization(ReadOnlySpan<byte> data)
    {
        using var result=new MemoryStream();
        while(!data.IsEmpty)
        {
            int length=BinaryPrimitives.ReadInt32BigEndian(data);var kind=Encoding.ASCII.GetString(data.Slice(4,4));var body=data.Slice(8,length-8).ToArray();
            if(kind is "stts" or "stsc" or "stco")body=Words(0,0);
            else if(kind=="stsz")body=Words(0,0,0);
            else if(kind is "moov" or "trak" or "mdia" or "minf" or "stbl")body=EmptyInitialization(body);
            if(kind=="moov")body=body.Concat(Box("mvex",Box("trex",Words(0,1,1,1024,4,0)))).ToArray();
            result.Write(Box(kind,body));data=data[length..];
        }
        return result.ToArray();
    }

    // 두 번째 조각의 시간 생략과 연속 실행 표를 포함해 독립 조각 헤더를 만듭니다.
    private static byte[] Fragment(int part,int mode,long absolute,int relative)
    {
        byte[] tfhd=mode==1?Words(1,1,checked((int)(absolute>>32)),unchecked((int)absolute)):Words(mode==2?0:0x20000,1);
        var time=mode==5&&part==1?[]:Box("tfdt",Words(0x1000000,0,part*12*1024));
        var run=Box("trun",mode==1?Words(0,12):Words(1,mode==4?6:12,relative));
        if(mode==4)run=run.Concat(Box("trun",Words(0,6))).ToArray();
        return Box("moof",Box("mfhd",Words(0,part+1)).Concat(Box("traf",Box("tfhd",tfhd).Concat(time).Concat(run).ToArray())).ToArray());
    }

    // MP4의 정수 필드를 네트워크 바이트 순서로 기록합니다.
    private static byte[] Words(params int[] values)
    {
        var bytes=new byte[values.Length*4];for(int i=0;i<values.Length;i++)BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(i*4),values[i]);return bytes;
    }

    // 부모 길이에 의존하지 않는 완전한 MP4 상자를 구성합니다.
    private static byte[] Box(string kind,byte[] body)=>Words(body.Length+8).Concat(Encoding.ASCII.GetBytes(kind)).Concat(body).ToArray();

    // 이 검사에서 만든 폴더만 제거합니다.
    public void Dispose()=>Directory.Delete(_folder,true);
}
