using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using EzShot.NativeBridge;

internal static partial class Program
{
    // 독립 FLAC 또는 MKV의 같은 63초 원본을 교차 해독하며 PCM 해시·수명까지 비교합니다.
    private static async Task BenchmarkFlacAsync(string root,string ffmpeg,bool matroska=false)
    {
        var extension=matroska?".mkv":".flac";
        var path=Path.Combine(root,"benchmark"+extension);
        var create=AudioProcess(ffmpeg,["-stream_loop","29","-i",Path.Combine(root,"24-indep"+extension),"-c:a","flac",path],false);
        using(var process=Process.Start(create)??throw new InvalidOperationException("성능 원본 생성 실패"))
        {
            var error=process.StandardError.ReadToEndAsync();await process.WaitForExitAsync();Require(process.ExitCode==0,await error);
        }
        string? expectedHash=null;long? expectedBytes=null;
        for(var run=0;run<7;run++)foreach(var native in run%2==0?new[]{false,true}:new[]{true,false})
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long length=0;double first=0;var timer=Stopwatch.StartNew();
            if(native)
            {
                using var reader=await NativeAudioReader.OpenAsync(path,timeout.Token);
                var buffer=new float[16384];
                while(true)
                {
                    var block=await reader.ReadAsync(buffer,token:timeout.Token);if(block.FrameCount==0)break;
                    if(length==0)first=timer.Elapsed.TotalMilliseconds;
                    var samples=checked(block.FrameCount*(int)reader.Info.Channels);
                    hash.AppendData(MemoryMarshal.AsBytes(buffer.AsSpan(0,samples)));length+=samples*4;
                }
            }
            else
            {
                using var process=Process.Start(AudioProcess(ffmpeg,["-i",path,"-map","0:a:0","-c:a","pcm_f32le","-f","f32le","pipe:1"],true))
                    ??throw new InvalidOperationException("기준 디코더 시작 실패");
                var errors=process.StandardError.ReadToEndAsync();var buffer=new byte[65536];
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
            timer.Stop();var digest=Convert.ToHexString(hash.GetHashAndReset());
            expectedHash??=digest;expectedBytes??=length;
            Require(length==expectedBytes&&digest==expectedHash,"성능 비교 출력의 표본이 다릅니다.");
            Results.Add(new {Run=run,Engine=native?"Rust":"FFmpeg",Milliseconds=timer.Elapsed.TotalMilliseconds,FirstMs=first,Bytes=length,Sha256=digest});
        }
        if(matroska)await BenchmarkMatroskaAudioSeekAsync(path,ffmpeg);
    }

    // 50초 위치의 첫 표본을 새 핸들과 이미 읽은 핸들에서 각각 측정해 탐색 색인 비용을 드러냅니다.
    private static async Task BenchmarkMatroskaAudioSeekAsync(string path,string ffmpeg)
    {
        using var reference=Process.Start(AudioProcess(ffmpeg,["-ss","50","-i",path,"-t","0.1","-map","0:a:0","-c:a","pcm_f32le","-f","f32le","pipe:1"],true))
            ??throw new InvalidOperationException("탐색 기준 디코더 시작 실패");
        var errors=reference.StandardError.ReadToEndAsync();using var bytes=new MemoryStream();
        await reference.StandardOutput.BaseStream.CopyToAsync(bytes);await reference.WaitForExitAsync();Require(reference.ExitCode==0,await errors);
        var expected=bytes.ToArray();
        for(var run=0;run<7;run++)
        {
            var timer=Stopwatch.StartNew();
            using var reader=await NativeAudioReader.OpenAsync(path);
            var buffer=new float[checked((int)reader.Info.Channels*4800)];
            var target=50L*reader.Info.SampleRate;
            var block=await reader.ReadAsync(buffer,target);var cold=timer.Elapsed.TotalMilliseconds;
            Require(block.StartFrame==target&&block.FrameCount==4800,"새 핸들 탐색 위치 오류");
            Require(expected.AsSpan().SequenceEqual(MemoryMarshal.AsBytes(buffer.AsSpan())),"새 핸들 탐색 표본 오류");
            await reader.ReadAsync(buffer,0);
            timer.Restart();block=await reader.ReadAsync(buffer,target);var warm=timer.Elapsed.TotalMilliseconds;
            Require(block.StartFrame==target&&block.FrameCount==4800,"재사용 핸들 탐색 위치 오류");
            Require(expected.AsSpan().SequenceEqual(MemoryMarshal.AsBytes(buffer.AsSpan())),"재사용 핸들 탐색 표본 오류");
            Results.Add(new {Run=run,Stage="50초 위치 탐색",ColdMs=cold,WarmMs=warm,Bytes=expected.Length});
        }
    }

    // 입력을 쉘에 넘기지 않고 숨김 기준 프로세스의 인자와 출력 파이프를 구성합니다.
    private static ProcessStartInfo AudioProcess(string executable,string[] arguments,bool output)
    {
        var start=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=output};
        foreach(var value in new[]{"-hide_banner","-loglevel","error","-nostdin","-y"}.Concat(arguments))start.ArgumentList.Add(value);
        return start;
    }
}
