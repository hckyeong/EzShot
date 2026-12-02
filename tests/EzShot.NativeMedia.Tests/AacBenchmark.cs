using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using EzShot.NativeBridge;

internal static partial class Program
{
    // 기존 AAC 성능 원본과 설정을 유지하며 공통 측정에 전달합니다.
    private static Task BenchmarkAacAsync(string root,string ffmpeg,bool mp4=false)
    {
        var extension=mp4?".m4a":".mkv";
        return BenchmarkCompressedAudioAsync(root,ffmpeg,"benchmark-aac"+extension,"aac-48000-2"+extension,
            ["-c:a","aac","-aac_pns","0","-b:a","288000"],mp4);
    }

    // 같은 약 63초 MP3 원본으로 전체 처리·첫 표본·50초 탐색을 측정합니다.
    private static Task BenchmarkMp3Async(string root,string ffmpeg) => BenchmarkCompressedAudioAsync(root,ffmpeg,
        "benchmark-mp3.mp3","mp3-48000-2-cbr.mp3",["-c:a","libmp3lame","-b:a","192k"],true);

    // 두 엔진의 실행 순서를 교차하고 전체 표본 검증과 탐색을 시간 측정에서 구분합니다.
    private static async Task BenchmarkCompressedAudioAsync(string root,string ffmpeg,string name,string source,string[] encoding,bool seek)
    {
        var path=Path.Combine(root,name);
        using(var create=Process.Start(AudioProcess(ffmpeg,["-stream_loop","29","-i",Path.Combine(root,source),
            ..encoding,path],false))??throw new InvalidOperationException("오디오 성능 원본 생성 실패"))
        {
            var error=create.StandardError.ReadToEndAsync();await create.WaitForExitAsync();Require(create.ExitCode==0,await error);
        }
        long? expectedBytes=null;var digests=new Dictionary<bool,string>();
        for(var run=0;run<7;run++)
        foreach(var native in run%2==0?new[]{false,true}:new[]{true,false})
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long length=0;double first=0;var timer=Stopwatch.StartNew();
            if(native)
            {
                using var reader=await NativeAudioReader.OpenAsync(path,timeout.Token);
                var buffer=new float[8192];
                while(true)
                {
                    var block=await reader.ReadAsync(buffer,token:timeout.Token);if(block.FrameCount==0)break;
                    if(length==0)first=timer.Elapsed.TotalMilliseconds;
                    var count=checked(block.FrameCount*(int)reader.Info.Channels);
                    hash.AppendData(MemoryMarshal.AsBytes(buffer.AsSpan(0,count)));length+=count*4;
                }
            }
            else
            {
                using var process=Process.Start(AudioProcess(ffmpeg,["-i",path,"-map","0:a:0","-c:a","pcm_f32le","-f","f32le","pipe:1"],true))
                    ??throw new InvalidOperationException("오디오 기준 디코더 시작 실패");
                var errors=process.StandardError.ReadToEndAsync();var buffer=new byte[32768];
                try
                {
                    while(true)
                    {
                        var count=await process.StandardOutput.BaseStream.ReadAsync(buffer,timeout.Token);if(count==0)break;
                        if(length==0)first=timer.Elapsed.TotalMilliseconds;
                        hash.AppendData(buffer.AsSpan(0,count));length+=count;
                    }
                    await process.WaitForExitAsync(timeout.Token);Require(process.ExitCode==0,await errors);
                }
                finally{if(!process.HasExited)process.Kill(true);await process.WaitForExitAsync();}
            }
            timer.Stop();var digest=Convert.ToHexString(hash.GetHashAndReset());expectedBytes??=length;
            Require(length==expectedBytes,"오디오 성능 비교 출력의 길이가 다릅니다.");
            if(digests.TryGetValue(native,out var previous))Require(digest==previous,"같은 엔진의 반복 해독 표본이 다릅니다.");
            else digests[native]=digest;
            Results.Add(new {Run=run,Engine=native?"Rust":"FFmpeg",Milliseconds=timer.Elapsed.TotalMilliseconds,FirstMs=first,Bytes=length,Sha256=digest});
        }
        var reference=path+".f32le";
        using(var decode=Process.Start(AudioProcess(ffmpeg,["-i",path,"-map","0:a:0","-c:a","pcm_f32le","-f","f32le",reference],false))
            ??throw new InvalidOperationException("오디오 기준 표본 생성 실패"))
        {
            var errors=decode.StandardError.ReadToEndAsync();await decode.WaitForExitAsync();Require(decode.ExitCode==0,await errors);
        }
        var bytes=await File.ReadAllBytesAsync(reference);var expected=new float[bytes.Length/4];Buffer.BlockCopy(bytes,0,expected,0,bytes.Length);
        using var verify=await NativeAudioReader.OpenAsync(path);var samples=new float[8192];long offset=0;double maximum=0;
        while(true)
        {
            var block=await verify.ReadAsync(samples);if(block.FrameCount==0)break;
            var count=checked(block.FrameCount*(int)verify.Info.Channels);
            Require(block.StartFrame==offset/verify.Info.Channels&&offset+count<=expected.Length,"오디오 검증 출력의 표본 위치가 다릅니다.");
            var comparison=CompareAudio(expected.AsSpan((int)offset,count),samples.AsSpan(0,count));
            maximum=Math.Max(maximum,comparison.Maximum);offset+=count;
        }
        Require(offset==expected.Length&&maximum<=0.0001,"오디오 성능 원본의 소리가 기준과 다릅니다.");
        Results.Add(new {Stage="성능 원본 전체 표본 비교",Samples=offset,Maximum=maximum,Passed=true});
        if(seek)await BenchmarkCompressedAudioSeekAsync(path,expected);
    }

    // 50초 원본 표본을 새 핸들·재사용 핸들에서 찾아 시간을 재고 별도 전체 출력과 비교합니다.
    private static async Task BenchmarkCompressedAudioSeekAsync(string path,float[] expected)
    {
        for(var run=0;run<7;run++)
        {
            var timer=Stopwatch.StartNew();using var reader=await NativeAudioReader.OpenAsync(path);
            var target=50L*reader.Info.SampleRate;var channels=checked((int)reader.Info.Channels);var buffer=new float[4800*channels];
            var cold=await reader.ReadAsync(buffer,target);var coldMs=timer.Elapsed.TotalMilliseconds;
            var first=CompareAudio(expected.AsSpan((int)target*channels,buffer.Length),buffer);
            Require(cold.StartFrame==target&&cold.FrameCount==4800&&first.Maximum<=0.0001,"새 오디오 핸들의 탐색 표본 오류");
            await reader.ReadAsync(buffer,0);timer.Restart();var warm=await reader.ReadAsync(buffer,target);var warmMs=timer.Elapsed.TotalMilliseconds;
            var again=CompareAudio(expected.AsSpan((int)target*channels,buffer.Length),buffer);
            Require(warm.StartFrame==target&&warm.FrameCount==4800&&again.Maximum<=0.0001,"재사용 오디오 핸들의 탐색 표본 오류");
            Results.Add(new {Run=run,Stage="오디오 50초 탐색",ColdMs=coldMs,WarmMs=warmMs,Maximum=Math.Max(first.Maximum,again.Maximum)});
        }
    }
}
