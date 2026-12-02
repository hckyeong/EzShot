using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using EzShot.NativeBridge;

internal static partial class Program
{
    // 새 오디오 경로와 기존 디코딩 표본을 전부 비교하고 미지원 형식도 개별 결과로 기록합니다.
    private static async Task VerifyAudioAsync(string root,bool pcmOnly,bool flacOnly=false)
    {
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root,"manifest.json")));
        var failures=0;
        foreach (var item in manifest.RootElement.EnumerateArray())
        {
            var file = item.GetProperty("file").GetString()!;
            if(pcmOnly&&!file.EndsWith(".wav",StringComparison.OrdinalIgnoreCase))continue;
            if(flacOnly&&!file.EndsWith(".flac",StringComparison.OrdinalIgnoreCase))continue;
            var lossless=file.EndsWith(".wav",StringComparison.OrdinalIgnoreCase)||file.EndsWith(".flac",StringComparison.OrdinalIgnoreCase)
                ||(item.TryGetProperty("codec",out var codec)&&codec.GetString()=="flac");
            try
            {
                var expectedBytes = await File.ReadAllBytesAsync(Path.Combine(root,item.GetProperty("reference").GetString()!));
                var expected = new float[expectedBytes.Length/4];
                Buffer.BlockCopy(expectedBytes,0,expected,0,expectedBytes.Length);
                var timer=Stopwatch.StartNew();
                using var reader=await NativeAudioReader.OpenAsync(Path.Combine(root,file));
                var openMs=timer.Elapsed.TotalMilliseconds;
                var channels=checked((int)reader.Info.Channels);
                if(item.TryGetProperty("rate",out var rate))Require(reader.Info.SampleRate==rate.GetUInt32(),"원본 표본률이 다릅니다.");
                if(item.TryGetProperty("channels",out var channelCount))Require(reader.Info.Channels==channelCount.GetUInt32(),"원본 채널 수가 다릅니다.");
                var buffer=new float[4096*channels];
                var actual=new List<float>();
                var starts=new List<long>();
                long next=0;
                var discontinuities=0;
                while(true)
                {
                    var block=await reader.ReadAsync(buffer);
                    if(block.FrameCount==0)break;
                    if(block.StartFrame!=next)discontinuities++;
                    starts.Add(block.StartFrame);
                    next=block.StartFrame+block.FrameCount;
                    actual.AddRange(buffer.AsSpan(0,block.FrameCount*channels).ToArray());
                    if(actual.Count>expected.Length+48000*channels)throw new InvalidDataException("오디오 길이가 예상 범위를 초과했습니다.");
                }
                var totalMs=timer.Elapsed.TotalMilliseconds;
                var comparison=CompareAudio(expected,CollectionsMarshal.AsSpan(actual));
                var passed=comparison.LengthEqual&&(lossless?comparison.Count==comparison.Exact:comparison.Maximum<=0.0001)&&discontinuities==0;
                var actualBytes=new byte[actual.Count*4];
                Buffer.BlockCopy(actual.ToArray(),0,actualBytes,0,actualBytes.Length);
                await File.WriteAllBytesAsync(Path.Combine(root,file+".native.f32le"),actualBytes);
                var seekResults=new List<object>();
                // 순차 읽기로 학습한 위치가 없는 새 핸들에서도 탐색 표·처음부터 읽기가 맞아야 합니다.
                foreach(var target in new long[] {expected.Length/channels-113,4801})
                {
                    using var cold=await NativeAudioReader.OpenAsync(Path.Combine(root,file));
                    var block=await cold.ReadAsync(buffer,target);
                    var samples=block.FrameCount*channels;
                    var offset=checked((int)block.StartFrame*channels);
                    var referenceLength=Math.Clamp(expected.Length-offset,0,samples);
                    var difference=CompareAudio(expected.AsSpan(Math.Min(offset,expected.Length),referenceLength),buffer.AsSpan(0,samples));
                    passed&=block.StartFrame==target&&block.FrameCount==Math.Min(buffer.Length/channels,expected.Length/channels-target)
                        &&difference.LengthEqual&&(lossless?difference.Count==difference.Exact:difference.Maximum<=0.0001);
                    seekResults.Add(new {Cold=true,Target=target,block.StartFrame,block.FrameCount,Comparison=difference});
                }
                foreach(var target in new long[] {0,13,4801,reader.Info.SampleRate+31,2,expected.Length/channels-113})
                {
                    try
                    {
                    var block=await reader.ReadAsync(buffer,target);
                    var samples=block.FrameCount*channels;
                    var offset=checked((int)block.StartFrame*channels);
                    var referenceLength=Math.Clamp(expected.Length-offset,0,samples);
                    var difference=CompareAudio(expected.AsSpan(Math.Min(offset,expected.Length),referenceLength),buffer.AsSpan(0,samples));
                    passed&=block.StartFrame==target&&block.FrameCount==Math.Min(buffer.Length/channels,expected.Length/channels-target)
                        &&difference.LengthEqual&&(lossless?difference.Count==difference.Exact:difference.Maximum<=0.0001);
                    seekResults.Add(new {Target=target,block.StartFrame,block.FrameCount,Comparison=difference});
                    }
                    catch(Exception error){passed=false;seekResults.Add(new{Target=target,Error=error.ToString()});}
                }
                Results.Add(new {File=file,Info=new{reader.Info.SampleRate,reader.Info.Channels,reader.Info.ChannelMask,reader.Info.DurationTicks,reader.Info.TotalFrames},
                    OpenMs=openMs,TotalMs=totalMs,ExpectedSamples=expected.Length,ActualSamples=actual.Count,Discontinuities=discontinuities,
                    FirstStart=starts.FirstOrDefault(),Comparison=comparison,Seeks=seekResults,Passed=passed});
                if(!passed)failures++;
            }
            catch(Exception error){failures++;Results.Add(new{File=file,Error=error.ToString(),Passed=false});}
        }
        Require(failures==0,$"오디오 원본 {failures}개가 길이·표본·탐색 비교 기준을 통과하지 못했습니다.");
    }

    // 표본별 절대 오차·평균·완전 일치 개수를 계산해 길이와 소리 차이를 구분합니다.
    private static AudioComparison CompareAudio(ReadOnlySpan<float> expected,ReadOnlySpan<float> actual)
    {
        var count=Math.Min(expected.Length,actual.Length);
        double maximum=0,sum=0;
        var exact=0;
        for(var i=0;i<count;i++)
        {
            if(BitConverter.SingleToInt32Bits(expected[i])==BitConverter.SingleToInt32Bits(actual[i]))exact++;
            var delta=Math.Abs((double)expected[i]-actual[i]); maximum=Math.Max(maximum,delta);sum+=delta;
        }
        return new(count,exact,maximum,count==0?0:sum/count,expected.Length==actual.Length);
    }
    private sealed record AudioComparison(int Count,int Exact,double Maximum,double Mean,bool LengthEqual);
}
