using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeAudioTempoTests
{
    // 관리 호출에서도 입력·출력 분할과 무관한 길이와 좌우 위상을 보존합니다.
    [Theory]
    [InlineData(.3)] [InlineData(1)] [InlineData(1.37)] [InlineData(4)]
    public void ChunkingAndLength(double speed)
    {
        var source=Enumerable.Range(0,10007).SelectMany(n=>new[]{(float)Math.Sin(n*.073)*.25f,-(float)Math.Sin(n*.073)*.25f}).ToArray();
        var whole=Convert(source,speed,10007,32768);var fragmented=Convert(source,speed,19,23);
        Assert.Equal(whole,fragmented);Assert.Equal((int)Math.Round(10007/speed,MidpointRounding.AwayFromZero)*2,whole.Length);
        if(speed==1)Assert.Equal(source,whole);
        for(var n=0;n<whole.Length;n+=2)Assert.Equal(-whole[n],whole[n+1]);
    }

    // 사전 취소·별칭·잘못된 입력과 해제한 핸들의 접근을 차단합니다.
    [Fact]
    public void CancellationAndLifetime()
    {
        var processor=new NativeAudioTempo(48000,2,1.37);var input=new float[8192];var output=new float[8192];
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>processor.Process(input,output,true,cancellation.Token));
        Assert.Throws<ArgumentException>(()=>processor.Process(input,input));
        Assert.Throws<ArgumentException>(()=>processor.Process([float.NaN,0f],output));
        var first=processor.Process(input,output,true);Assert.True(first.ProducedFrames>0);
        processor.Reset();Assert.Equal(first,processor.Process(input,output,true));processor.Dispose();
        Assert.Throws<ObjectDisposedException>(()=>processor.Process(input,output));
    }

    // 배속 처리 출력을 작은 WAV 블록으로 저장하고 다시 읽어 종료 길이와 표본을 확인합니다.
    [Fact]
    public async Task TempoFeedsNativeWaveWriter()
    {
        var path=Path.Combine(Path.GetTempPath(),"EzShot-tempo-"+Guid.NewGuid().ToString("N")+".wav");
        var source=Enumerable.Range(0,48000).SelectMany(n=>new[]{(float)Math.Sin(n*.0576)*.25f,(float)Math.Sin(n*.0864)*.125f}).ToArray();
        try
        {
            var expected=Convert(source,1.37,4096,4096);
            using(var tempo=new NativeAudioTempo(48000,2,1.37))
            using(var writer=new NativePcmWaveWriter(path,48000,2,3,true))
            {
                var output=new float[113*2];var offset=0;
                while(true)
                {
                    var end=Math.Min(offset+503*2,source.Length);
                    var p=tempo.Process(source.AsSpan(offset,end-offset),output,end==source.Length);
                    offset+=p.ConsumedFrames*2;writer.Write(output.AsSpan(0,p.ProducedFrames*2));
                    if(p.Finished)break;
                }
                Assert.Equal(expected.Length/2,writer.Finish());
            }
            using var reader=await NativeAudioReader.OpenAsync(path);Assert.Equal(expected.Length/2,reader.Info.TotalFrames);
            var actual=new float[expected.Length];var count=0;
            while(count<actual.Length){var p=await reader.ReadAsync(actual.AsMemory(count));Assert.True(p.FrameCount>0);count+=p.FrameCount*2;}
            Assert.Equal(expected,actual);
        }
        finally{File.Delete(path);}
    }

    // 소비한 입력 위치와 종료 배출을 추적해 실제 배속 표본을 회수합니다.
    private static float[] Convert(float[] source,double speed,int inputFrames,int outputFrames)
    {
        using var tempo=new NativeAudioTempo(48000,2,speed);var output=new float[outputFrames*2];var result=new List<float>();var offset=0;
        while(true)
        {
            var end=Math.Min(offset+inputFrames*2,source.Length);var p=tempo.Process(source.AsSpan(offset,end-offset),output,end==source.Length);
            offset+=p.ConsumedFrames*2;result.AddRange(output.AsSpan(0,p.ProducedFrames*2).ToArray());
            if(p.Finished)break;Assert.True(p.ConsumedFrames+p.ProducedFrames>0);
        }
        Assert.Equal(source.Length,offset);return result.ToArray();
    }
}
