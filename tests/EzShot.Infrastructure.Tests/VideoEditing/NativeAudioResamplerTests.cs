using EzShot.NativeBridge;
using Xunit;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeAudioResamplerTests
{
    // 관리 연결 계층에서도 입력·출력 블록 경계와 무관한 채널별 결과를 반환합니다.
    [Theory]
    [InlineData(44100,48000,1)] [InlineData(44100,48000,2)] [InlineData(48000,44100,6)]
    [InlineData(192000,48000,2)] [InlineData(8000,48000,2)] [InlineData(48001,48000,2)]
    public void ChunkBoundariesPreserveSamples(int inputRate,int outputRate,int channels)
    {
        var source=Enumerable.Range(0,13001*channels).Select(n=>(float)(Math.Sin(n*.071)*.25)).ToArray();
        var whole=Convert(source,inputRate,outputRate,channels,source.Length/channels,32768);
        var fragmented=Convert(source,inputRate,outputRate,channels,13,17);
        Assert.Equal(whole,fragmented);Assert.All(whole,value=>Assert.True(float.IsFinite(value)));
    }

    // 동일 표본률에서는 비트 단위 복사와 부분 소비·종료 표지를 유지합니다.
    [Fact]
    public void IdentityAndPartialConsumption()
    {
        using var resampler=new NativeAudioResampler(48000,48000,2);float[] input=[.25f,-.5f,0f,-0f,1.5f,-1.5f];var output=new float[2];
        var first=resampler.Process(input,output,true);Assert.Equal(new NativeAudioResampleProgress(1,1,false),first);Assert.Equal(input[..2],output);
        var second=resampler.Process(input.AsSpan(2),output,true);Assert.Equal(new NativeAudioResampleProgress(1,1,false),second);
        var last=resampler.Process(input.AsSpan(4),output,true);Assert.Equal(new NativeAudioResampleProgress(1,1,true),last);
        Assert.Equal(input[4..],output);Assert.True(resampler.Process([],output,true).Finished);
        Assert.Throws<ArgumentException>(()=>resampler.Process(input,output));
        resampler.Reset();Assert.Equal(first,resampler.Process(input,output,true));
    }

    // 취소된 호출·잘못된 입력·겹치는 버퍼는 기존 입력 상태를 변경하지 않습니다.
    [Fact]
    public void RejectedCallsLeaveFreshState()
    {
        using var resampler=new NativeAudioResampler(44100,48000,2);var input=new float[128];var output=new float[256];
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>resampler.Process(input,output,true,cancel.Token));
        Assert.Throws<ArgumentException>(()=>resampler.Process(input,input,true));
        Assert.Throws<ArgumentException>(()=>resampler.Process([float.NaN,0],output,true));
        Assert.Throws<ArgumentException>(()=>resampler.Process([0],output,true));
        var result=resampler.Process(input,output,true);Assert.Equal(64,result.ConsumedFrames);Assert.True(result.Finished);
        Assert.All(output.Take(result.ProducedFrames*2),sample=>Assert.Equal(0f,sample));
    }

    // 해제한 안전 핸들로 처리와 초기화를 다시 요청하지 못하게 합니다.
    [Fact]
    public void DisposedHandleRejectsAccess()
    {
        var resampler=new NativeAudioResampler(44100,48000,1);resampler.Dispose();
        Assert.Throws<ObjectDisposedException>(()=>resampler.Process([0f],new float[32],true));
        Assert.Throws<ObjectDisposedException>(resampler.Reset);
    }

    // 독립 기준에서 확인한 끝 경계 길이를 관리 호출로 다시 검증합니다.
    [Theory]
    [InlineData(16,0)] [InlineData(31,34)] [InlineData(32,35)] [InlineData(70,77)]
    public void ShortInputLengthMatchesReference(int frames,int expected)
    {
        var result=Convert(Enumerable.Repeat(.25f,frames*2).ToArray(),44100,48000,2,3,2);
        Assert.Equal(expected*2,result.Length);
    }

    // 부분 소비 위치를 유지하며 입력 종료 뒤 남은 필터 출력도 모두 수집합니다.
    private static float[] Convert(float[] source,int inputRate,int outputRate,int channels,int inputFrames,int outputFrames)
    {
        using var resampler=new NativeAudioResampler(inputRate,outputRate,channels);var output=new float[outputFrames*channels];var result=new List<float>();var offset=0;
        while(true)
        {
            var count=Math.Min(inputFrames*channels,source.Length-offset);
            var progress=resampler.Process(source.AsSpan(offset,count),output,offset+count==source.Length);
            offset+=progress.ConsumedFrames*channels;result.AddRange(output.AsSpan(0,progress.ProducedFrames*channels).ToArray());
            if(progress.Finished)break;
            Assert.True(progress.ConsumedFrames+progress.ProducedFrames>0);
        }
        Assert.Equal(source.Length,offset);return result.ToArray();
    }
}
