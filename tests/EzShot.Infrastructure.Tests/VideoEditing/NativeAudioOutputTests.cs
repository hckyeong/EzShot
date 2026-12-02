using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeAudioOutputTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "EzShot-native-output-" + Guid.NewGuid().ToString("N"));

    // 각 검사에 독립된 임시 출력 경로를 준비합니다.
    public NativeAudioOutputTests() => Directory.CreateDirectory(_folder);

    // 다채널 위치와 스테레오 표본률 변환을 부분 소비·종료 배출 조건에서 비교합니다.
    [Theory]
    [InlineData(44100,1,4u)] [InlineData(44100,6,63u)] [InlineData(48000,2,3u)]
    [InlineData(96000,8,1599u)] [InlineData(48001,18,262143u)]
    [InlineData(44100,1,1u)] [InlineData(48000,1,8u)] [InlineData(96000,2,32772u)]
    public void StereoChunksPreserveSamples(int rate, int channels, uint mask)
    {
        var source = Enumerable.Range(0, 10007 * channels).Select(n => (float)(Math.Sin(n * .079) * .2)).ToArray();
        Assert.Equal(Convert(source,rate,channels,mask,10007,16384),Convert(source,rate,channels,mask,13,17));
    }

    // 핸들·버퍼 별칭·취소 및 초기화가 관리 연결 계층에서도 같은 규약을 따릅니다.
    [Fact]
    public void StereoLifetimeAndValidation()
    {
        var converter = new NativeStereoAudioConverter(48000,48000,2,3);
        var input = new float[] { .25f,-.25f,.5f,-.5f }; var output = new float[4];
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>converter.Process(input,output,true,cancellation.Token));
        Assert.Throws<ArgumentException>(()=>converter.Process(input,input));
        Assert.Throws<ArgumentException>(()=>converter.Process([float.NaN,0f],output));
        var first = converter.Process(input,output,true); Assert.Equal(input,output); Assert.True(first.Finished);
        converter.Reset(); Assert.Equal(first,converter.Process(input,output,true));
        converter.Dispose(); Assert.Throws<ObjectDisposedException>(()=>converter.Process(input,output));
    }

    // 실제 출력 파일을 독립 Rust 리더로 다시 읽어 표본 수·채널 배치·값을 확인합니다.
    [Theory]
    [InlineData(false,1,4u)] [InlineData(false,2,3u)] [InlineData(false,6,63u)]
    [InlineData(true,1,4u)] [InlineData(true,2,3u)] [InlineData(true,6,1551u)]
    public async Task WaveRoundTrip(bool floating, int channels, uint mask)
    {
        var path = Path.Combine(_folder,"한글 원본.wav");
        var source = Enumerable.Range(0,10003*channels).Select(n=>(float)(Math.Sin(n*.079)*1.25)).ToArray();
        using(var writer = new NativePcmWaveWriter(path,44100,channels,mask,floating))
        {
            for(var offset=0;offset<source.Length;offset+=37*channels)
                writer.Write(source.AsSpan(offset,Math.Min(37*channels,source.Length-offset)));
            Assert.Equal(10003,writer.Finish()); Assert.Equal(10003,writer.Finish());
            Assert.Throws<ArgumentException>(()=>writer.Write([]));
            Assert.Throws<IOException>(()=>File.Delete(path));
        }
        using(var reader = await NativeAudioReader.OpenAsync(path))
        {
            Assert.Equal(44100u,reader.Info.SampleRate); Assert.Equal((uint)channels,reader.Info.Channels);
            Assert.Equal(mask,reader.Info.ChannelMask); Assert.Equal(10003,reader.Info.TotalFrames);
            var output = new float[113*channels];var offset=0;
            while(true)
            {
                var block = await reader.ReadAsync(output);
                if(block.FrameCount==0)break;
                Assert.Equal(offset/channels,block.StartFrame);
                for(var n=0;n<block.FrameCount*channels;n++)
                {
                    var expected = floating ? source[offset+n] : Math.Clamp(MathF.Round(Math.Clamp(source[offset+n],-1,1)*32768),-32768,32767)/32768;
                    Assert.Equal(expected,output[n]);
                }
                offset+=block.FrameCount*channels;
            }
            Assert.Equal(source.Length,offset);
        }
        using var exclusive = new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
    }

    // 유효하지 않은 생성·기존 파일·취소된 생성으로 사용자 파일을 바꾸지 않습니다.
    [Fact]
    public void WaveCreationPreservesExistingFiles()
    {
        var existing=Path.Combine(_folder,"existing.wav");File.WriteAllText(existing,"기존 내용");
        Assert.Throws<IOException>(()=>new NativePcmWaveWriter(existing,48000,2,3));
        Assert.Equal("기존 내용",File.ReadAllText(existing));
        var invalid=Path.Combine(_folder,"invalid.wav");
        Assert.Throws<ArgumentException>(()=>new NativePcmWaveWriter(invalid,48000,2,4)); Assert.False(File.Exists(invalid));
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>new NativePcmWaveWriter(invalid,48000,2,3,token:cancel.Token)); Assert.False(File.Exists(invalid));
    }

    // 잘못된 블록과 사전 취소는 다음 정상 기록의 길이를 바꾸지 않습니다.
    [Fact]
    public async Task WaveRejectedCallsAndDispose()
    {
        var path=Path.Combine(_folder,"reject.wav"); var writer=new NativePcmWaveWriter(path,48000,2,3);
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        Assert.Throws<ArgumentException>(()=>writer.Write([1f]));
        Assert.Throws<ArgumentException>(()=>writer.Write([float.NaN,0f]));
        Assert.ThrowsAny<OperationCanceledException>(()=>writer.Write([0f,0f],cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(()=>writer.Finish(cancellation.Token));
        writer.Write([.5f,-.5f]);Assert.Equal(1,writer.Finish());writer.Dispose();
        Assert.Throws<ObjectDisposedException>(()=>writer.Write([0f,0f]));Assert.Throws<ObjectDisposedException>(()=>writer.Finish());
        using var reader=await NativeAudioReader.OpenAsync(path);Assert.Equal(1,reader.Info.TotalFrames);
    }

    // 원본 읽기·다채널 변환·리샘플·WAV 저장을 이어 붙여 전체 표본 수를 확인합니다.
    [Fact]
    public async Task DecoderConverterWriterPipeline()
    {
        var source=Path.Combine(_folder,"source.wav");var target=Path.Combine(_folder,"result.wav");
        var samples=Enumerable.Range(0,44100*6).Select(n=>(float)(Math.Sin(n*.017)*.125)).ToArray();
        using(var writer=new NativePcmWaveWriter(source,44100,6,63,true)){writer.Write(samples);writer.Finish();}
        using(var reader=await NativeAudioReader.OpenAsync(source))
        using(var converter=new NativeStereoAudioConverter(44100,48000,6,63))
        using(var writer=new NativePcmWaveWriter(target,48000,2,3,true))
        {
            var input=new float[503*6];var output=new float[73*2];var consumed=0;var available=0;var eof=false;
            while(true)
            {
                if(consumed==available && !eof){available=(await reader.ReadAsync(input)).FrameCount;consumed=0;eof=available==0;}
                var progress=converter.Process(input.AsSpan(consumed*6,(available-consumed)*6),output,eof);
                consumed+=progress.ConsumedFrames;writer.Write(output.AsSpan(0,progress.ProducedFrames*2));
                if(progress.Finished)break;
            }
            Assert.Equal(48000,writer.Finish());
        }
        using var final=await NativeAudioReader.OpenAsync(target);Assert.Equal(48000,final.Info.TotalFrames);Assert.Equal(2u,final.Info.Channels);
        var actual=new float[96000];var offset=0;
        while(offset<actual.Length){var block=await final.ReadAsync(actual.AsMemory(offset));if(block.FrameCount==0)break;offset+=block.FrameCount*2;}
        Assert.Equal(actual.Length,offset);Assert.Equal(Convert(samples,44100,6,63,10007,16384),actual);
    }

    // 블록별 남은 원본을 보존하며 모든 스테레오 결과를 수집합니다.
    private static float[] Convert(float[] source,int rate,int channels,uint mask,int chunk,int capacity)
    {
        using var converter=new NativeStereoAudioConverter(rate,48000,channels,mask);
        var output=new float[capacity*2];var samples=new List<float>();var offset=0;
        while(true)
        {
            var end=Math.Min(offset+chunk*channels,source.Length);
            var progress=converter.Process(source.AsSpan(offset,end-offset),output,end==source.Length);
            offset+=progress.ConsumedFrames*channels;samples.AddRange(output.AsSpan(0,progress.ProducedFrames*2).ToArray());
            if(progress.Finished)break;Assert.True(progress.ConsumedFrames+progress.ProducedFrames>0);
        }
        Assert.Equal(source.Length,offset);return samples.ToArray();
    }

    // 검사에서 만든 고유 임시 폴더만 제거합니다.
    public void Dispose()=>Directory.Delete(_folder,true);
}
