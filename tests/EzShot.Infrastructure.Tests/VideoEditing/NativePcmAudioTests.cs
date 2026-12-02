using System.Diagnostics;
using System.Text;
using System.Text.Json;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Tests.Reference;
using EzShot.Infrastructure.VideoEditing;
using EzShot.Infrastructure.Recording;
using EzShot.NativeBridge;
using WasapiWaveFileWriter = EzShot.NativeBridge.NativeCaptureWaveWriter;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativePcmAudioTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "EzShot-native-audio-"+Guid.NewGuid().ToString("N"));
    // 사용자 원본과 분리된 작은 PCM 파일만 생성합니다.
    public NativePcmAudioTests() => Directory.CreateDirectory(_folder);

    // 기존 시차 필터의 순서·반올림·후행 무음까지 Rust 직접 분석과 비교합니다.
    [Theory]
    [InlineData(0, 0, .1)]
    [InlineData(.02, 0, .1)]
    [InlineData(-.02, 0, .1)]
    [InlineData(.0107107, 0, .1256789)]
    [InlineData(-.0107107, .0038883, .1256789)]
    [InlineData(.005, .1234567, .3456789)]
    [InlineData(0, 1.9921457, 2.1256789)]
    [InlineData(.005, 60, 60.1)]
    [InlineData(60.005, 60, 60.1)]
    [InlineData(-60.005, 60, 60.1)]
    public async Task WaveformOffsetsMatchPreviousFfmpeg(double offset, double start, double end)
    {
        var audio=Path.Combine(_folder,"표본.wav");
        WriteWave(audio,48000,2,100800);
        var asset=new VideoAsset {VideoPath=Path.Combine(_folder,"unused.mp4"),AudioKind=VideoAudioKind.Sidecar,AudioPath=audio,AudioOffset=TimeSpan.FromSeconds(offset)};
        var expected=new List<(long,ManagedWaveformReference.WaveAccumulator)>();
        var actual=new List<NativeWaveformRecord>();
        var processStart=new ProcessStartInfo(Ffmpeg()) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var argument in EzShot.Infrastructure.Tests.Reference.LegacyWaveformArguments.BuildDetailedWaveformArguments(asset,start,end))processStart.ArgumentList.Add(argument);
        using var process=Process.Start(processStart)??throw new InvalidOperationException("기준 오디오 처리를 시작하지 못했습니다.");
        var errors=process.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            await ManagedWaveformReference.AggregateDetailedWaveformAsync(process.StandardOutput.BaseStream,.00037,(i,s)=>expected.Add((i,s)),timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            Assert.True(process.ExitCode==0,await errors);
            await NativeWaveform.AnalyzePcmFileAsync(audio,start,end,asset.AudioOffset.TotalSeconds,.00037,records=>actual.AddRange(records.ToArray()),timeout.Token);
        }
        finally
        {
            if(!process.HasExited)process.Kill(true);
            await process.WaitForExitAsync();
        }
        Assert.Equal(expected.Count,actual.Count);
        for(var i=0;i<actual.Count;i++)
        {
            Assert.Equal(expected[i].Item1,actual[i].Index);
            Assert.Equal(BitConverter.SingleToInt32Bits(expected[i].Item2.Minimum),BitConverter.SingleToInt32Bits(actual[i].Minimum));
            Assert.Equal(BitConverter.SingleToInt32Bits(expected[i].Item2.Maximum),BitConverter.SingleToInt32Bits(actual[i].Maximum));
            Assert.Equal(BitConverter.DoubleToInt64Bits(expected[i].Item2.SquareSum),BitConverter.DoubleToInt64Bits(actual[i].SquareSum));
            Assert.Equal(expected[i].Item2.Count,actual[i].Count);
        }
    }

    // 실제 서비스의 녹화 원본 경로는 FFmpeg가 없어도 파형 타일을 생성합니다.
    [Fact]
    public async Task RecordedPcmWaveformDoesNotLaunchFfmpeg()
    {
        var path=Path.Combine(_folder,"recording.wav"); WriteWave(path,44100,2,44100);
        var video=Path.Combine(_folder,"video.dat"); await File.WriteAllTextAsync(video,"지문");
        var service=new VideoTimelineMediaService(Path.Combine(_folder,"missing-ffmpeg.exe"),Path.Combine(_folder,"cache"));
        var asset=new VideoAsset {VideoPath=video,Name="PCM",Width=100,Height=100,FrameRateNumerator=30,Duration=TimeSpan.FromSeconds(1),AudioKind=VideoAudioKind.Sidecar,AudioPath=path};
        var slice=await service.GetWaveformSliceAsync(asset,new(asset.Id,0,1,1000,true));
        Assert.Equal(1000,slice.Bins.Count);
        Assert.Contains(slice.Bins,value=>value.Maximum>.2f);
    }

    // 앞뒤 탐색·EOF·호출 전 취소·최종 해제 후 원본 파일 잠금 해제를 확인합니다.
    [Fact]
    public async Task PcmSeekCancelAndLifetime()
    {
        var path=Path.Combine(_folder,"seek.wav"); WriteWave(path,48000,6,10003);
        using(var reader=await NativeAudioReader.OpenAsync(path))
        {
            Assert.Equal(10003,reader.Info.TotalFrames);
            var output=new float[193*6];
            foreach(var position in new long[]{9999,3,10003,0,4801})
            {
                var block=await reader.ReadAsync(output,position);
                Assert.Equal(position,block.StartFrame);
                Assert.Equal((int)Math.Min(193,10003-position),block.FrameCount);
                for(var i=0;i<block.FrameCount*6;i++)Assert.Equal(Sample(position+i/6,i%6),output[i]);
            }
            using var cancellation=new CancellationTokenSource(); cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>reader.ReadAsync(output,0,cancellation.Token));
            Assert.Equal(0,(await reader.ReadAsync(output,0)).StartFrame);
        }
        using var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
    }

    // 실제 녹음 작성기의 확장 float 형식을 읽으며 운영체제 녹음 장치는 열지 않습니다.
    [Fact]
    public async Task ActualCaptureWriterFormatIsDecodedExactly()
    {
        var path=Path.Combine(_folder,"capture.wav");
        var format=new byte[40];
        BitConverter.GetBytes((ushort)0xfffe).CopyTo(format,0);BitConverter.GetBytes((ushort)2).CopyTo(format,2);
        BitConverter.GetBytes(48000).CopyTo(format,4);BitConverter.GetBytes(48000*8).CopyTo(format,8);
        BitConverter.GetBytes((ushort)8).CopyTo(format,12);BitConverter.GetBytes((ushort)32).CopyTo(format,14);
        BitConverter.GetBytes((ushort)22).CopyTo(format,16);BitConverter.GetBytes((ushort)32).CopyTo(format,18);
        BitConverter.GetBytes(3).CopyTo(format,20);new Guid("00000003-0000-0010-8000-00aa00389b71").ToByteArray().CopyTo(format,24);
        var samples=new[]{-.5f,.25f,1f,-1f,.03125f,.125f};
        var bytes=new byte[samples.Length*4];Buffer.BlockCopy(samples,0,bytes,0,bytes.Length);
        using(var writer=new WasapiWaveFileWriter(path,format)){writer.Write(bytes);writer.FinalizeHeader();}
        using var reader=await NativeAudioReader.OpenAsync(path);
        var output=new float[16];var block=await reader.ReadAsync(output);
        Assert.Equal(3,block.FrameCount);Assert.Equal(samples,output[..samples.Length]);
    }

    // 구간 결과가 나오는 도중 취소해도 원본 잠금이 풀리고 다음 작업이 정상 시작됩니다.
    [Fact]
    public async Task PcmAnalysisCancellationReleasesFile()
    {
        var path=Path.Combine(_folder,"cancel.wav");WriteWave(path,48000,2,100800);
        using var cancellation=new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>NativeWaveform.AnalyzePcmFileAsync(path,0,2.1,0,.001,
            _=>cancellation.Cancel(),cancellation.Token));
        using(var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))Assert.True(exclusive.Length>0);
        long count=0;
        await NativeWaveform.AnalyzePcmFileAsync(path,0,2.1,0,.001,records=>count+=records.Length);
        Assert.Equal(2100,count);
    }

    // 길이·프레임 정렬·채널 정보가 손상된 원본을 정상 무음으로 숨기지 않습니다.
    [Theory]
    [InlineData("length")]
    [InlineData("channels")]
    [InlineData("alignment")]
    [InlineData("truncated")]
    public async Task MalformedPcmIsRejected(string kind)
    {
        var path=Path.Combine(_folder,"broken.wav");WriteWave(path,48000,2,31);
        var bytes=await File.ReadAllBytesAsync(path);
        if(kind=="length")BitConverter.GetBytes(uint.MaxValue).CopyTo(bytes,4);
        if(kind=="channels")bytes[22]=0;
        if(kind=="alignment")bytes[32]=3;
        if(kind=="truncated")Array.Resize(ref bytes,bytes.Length-1);
        await File.WriteAllBytesAsync(path,bytes);
        await Assert.ThrowsAsync<InvalidDataException>(()=>NativeAudioReader.OpenAsync(path));
    }

    // 원본 파일 읽기·시차 필터·파형 집계까지 기존 실행 경로와 번갈아 측정합니다.
    [Fact]
    public async Task CompareFullPcmWaveformPipeline()
    {
        if(Environment.GetEnvironmentVariable("EZSHOT_PCM_BENCHMARK")!="1")return;
        var path=Path.Combine(_folder,"benchmark.wav");WriteWave(path,48000,2,48000*60);
        var asset=new VideoAsset {VideoPath=Path.Combine(_folder,"unused.mp4"),AudioKind=VideoAudioKind.Sidecar,AudioPath=path};
        var results=new List<object>();
        long? expectedEnergy=null;
        for(var run=0;run<7;run++)foreach(var native in run%2==0?new[]{false,true}:new[]{true,false})
        {
            long count=0;double energy=0;
            var timer=Stopwatch.StartNew();
            if(native)
                await NativeWaveform.AnalyzePcmFileAsync(path,0,60,0,.001,records=>{foreach(var value in records){count++;energy+=value.SquareSum;}});
            else
            {
                var start=new ProcessStartInfo(Ffmpeg()){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(var argument in EzShot.Infrastructure.Tests.Reference.LegacyWaveformArguments.BuildDetailedWaveformArguments(asset,0,60))start.ArgumentList.Add(argument);
                using var process=Process.Start(start)??throw new InvalidOperationException("기준 파형 처리를 시작하지 못했습니다.");
                var errors=process.StandardError.ReadToEndAsync();
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try
                {
                    await ManagedWaveformReference.AggregateDetailedWaveformAsync(process.StandardOutput.BaseStream,.001,(_,value)=>{count++;energy+=value.SquareSum;},timeout.Token);
                    await process.WaitForExitAsync(timeout.Token);
                    Assert.True(process.ExitCode==0,await errors);
                }
                finally{if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync();}
            }
            timer.Stop();
            Assert.Equal(60000,count);
            expectedEnergy??=BitConverter.DoubleToInt64Bits(energy);
            Assert.Equal(expectedEnergy.Value,BitConverter.DoubleToInt64Bits(energy));
            results.Add(new{Run=run,Engine=native?"Rust":"FFmpeg+CSharp",Milliseconds=timer.Elapsed.TotalMilliseconds,Bins=count,Energy=energy});
        }
        var output=Environment.GetEnvironmentVariable("EZSHOT_PCM_BENCHMARK_OUTPUT")??throw new InvalidOperationException("성능 결과 경로가 필요합니다.");
        await File.WriteAllTextAsync(output,JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));
    }

    // 채널별 값이 겹치지 않는 재현 가능한 유한 파형을 생성합니다.
    private static float Sample(long frame,int channel)=> (float)(Math.Sin((frame+channel*71)*.0311)*.3);

    // 소량 버퍼만 사용해 정수 프레임 수가 확정된 PCM 파일을 기록합니다.
    private static void WriteWave(string path,int rate,int channels,int frames)
    {
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var writer=new BinaryWriter(output,Encoding.ASCII);
        writer.Write("RIFF"u8);writer.Write(36+frames*channels*4);writer.Write("WAVEfmt "u8);writer.Write(16);
        writer.Write((short)3);writer.Write((short)channels);writer.Write(rate);writer.Write(rate*channels*4);
        writer.Write((short)(channels*4));writer.Write((short)32);writer.Write("data"u8);writer.Write(frames*channels*4);
        for(var frame=0;frame<frames;frame++)for(var channel=0;channel<channels;channel++)writer.Write(Sample(frame,channel));
    }

    // 설치된 외부 프로그램 대신 저장소의 기준 실행 파일을 찾습니다.
    private static string Ffmpeg()
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);
        while(directory is not null&&!Directory.Exists(Path.Combine(directory.FullName,"third_party")))directory=directory.Parent;
        return Path.Combine(directory?.FullName??throw new DirectoryNotFoundException("저장소를 찾을 수 없습니다."),"third_party","ffmpeg","bin","ffmpeg.exe");
    }
    // 검사에서 만든 전용 폴더만 정리합니다.
    public void Dispose()=>Directory.Delete(_folder,true);
}
