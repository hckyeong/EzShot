using System.Diagnostics;
using EzShot.NativeBridge;

internal static partial class Program
{
    private sealed record RenderMeasurement(string Engine,double FirstFrameMs,double TotalMs,int Frames);

    // 같은 4K 미리보기에서 제품의 단일 디코더 설정과 자동 병렬 설정을 분리해 교차 측정합니다.
    private static async Task BenchmarkRenderedSourceAsync(string root,string ffmpeg)
    {
        string path=Path.Combine(root,"seek-2160-h264.mkv");
        var reference=new List<byte[]>();
        await MeasureReferenceRenderAsync(ffmpeg,path,reference,1);
        await MeasureNativeRenderAsync(path,reference);
        Results.Add(new {Stage="지속 영상 변환 검증",Frames=reference.Count,Width=960,Height=540,Fps=10});
        reference.Clear();
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
        for(int iteration=0;iteration<7;iteration++)
        {
            foreach(int engine in iteration%2==0 ? new[]{-1,1,0} : new[]{0,1,-1})
            {
                RenderMeasurement measurement=engine<0 ? await MeasureNativeRenderAsync(path,null) : await MeasureReferenceRenderAsync(ffmpeg,path,null,engine);
                Results.Add(new {Stage="단일 원본 미리보기 측정",Iteration=iteration,Warmup=iteration==0,Measurement=measurement});
                Console.WriteLine($"원본 미리보기 {measurement.Engine}, 반복 {iteration}: 첫 영상 {measurement.FirstFrameMs:F2} ms, 전체 {measurement.TotalMs:F2} ms, {measurement.Frames} 프레임");
            }
        }
    }

    // Rust 전용 디코더에서 최종 크기의 프레임만 받아 복사·작업 전달 비용까지 측정합니다.
    private static async Task<RenderMeasurement> MeasureNativeRenderAsync(string path,IReadOnlyList<byte[]>? reference)
    {
        byte[] pixels=new byte[960*540*4];
        var clock=Stopwatch.StartNew();
        using var reader=await NativeVideoReader.OpenAsync(path);
        var transform=new NativeRasterTransform(960,540);
        var request=new NativeFrameRequest{Speed=1,FrameRateNumerator=10,FrameRateDenominator=1};
        double first=0,maximumMean=0;int count=0,maximumDifference=0;
        while(await reader.RenderFrameAsync(pixels,request,transform) is not null)
        {
            if(count==0)first=clock.Elapsed.TotalMilliseconds;
            if(reference is not null)
            {
                Require(count<reference.Count,"Rust 변환 프레임이 기준보다 많습니다.");
                var difference=Difference(pixels,reference[count]);
                maximumMean=Math.Max(maximumMean,difference.MeanAbsoluteRgb);
                maximumDifference=Math.Max(maximumDifference,difference.Maximum);
                Require(difference.Maximum<=3 && difference.MeanAbsoluteRgb<1,$"연속 변환 차이: 프레임 {count}, {difference}");
            }
            count++;request.Frame=count;
            Require(count<=60,"검사 영상의 출력 길이를 초과했습니다.");
        }
        double elapsed=clock.Elapsed.TotalMilliseconds;
        Require(count==50 && (reference is null||count==reference.Count),"변환 프레임 수가 다릅니다.");
        if(reference is not null)Results.Add(new{Stage="4K 지속 변환 출력 비교",Frames=count,Maximum=maximumDifference,Mean=maximumMean});
        return new("Rust",first,elapsed,count);
    }

    // 필터 작업자는 하나로 고정하고 입력 디코더의 제품값 1과 자동값 0을 별도 측정합니다.
    private static async Task<RenderMeasurement> MeasureReferenceRenderAsync(string ffmpeg,string path,List<byte[]>? retain,int decoderThreads)
    {
        byte[] pixels=new byte[960*540*4];
        var start=new ProcessStartInfo(ffmpeg){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        const string filter="[0:v]settb=AVTB,setpts=PTS,fps=10:start_time=0:eof_action=pass,scale=960:540:flags=bilinear,setsar=1,format=bgra[v]";
        foreach(string value in new[]{"-hide_banner","-loglevel","error","-nostdin","-copyts","-start_at_zero","-filter_complex_threads","1","-threads",decoderThreads.ToString(System.Globalization.CultureInfo.InvariantCulture),"-i",path,
            "-filter_complex",filter,"-map","[v]","-an","-pix_fmt","bgra","-f","rawvideo","pipe:1"})start.ArgumentList.Add(value);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var clock=Stopwatch.StartNew();
        using var process=Process.Start(start)??throw new IOException("기준 미리보기 처리기를 실행하지 못했습니다.");
        Task<string> errors=process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            double first=0;int count=0;
            while(await process.StandardOutput.BaseStream.ReadAsync(pixels.AsMemory(0,1),timeout.Token)!=0)
            {
                await process.StandardOutput.BaseStream.ReadExactlyAsync(pixels.AsMemory(1),timeout.Token);
                if(count==0)first=clock.Elapsed.TotalMilliseconds;
                retain?.Add((byte[])pixels.Clone());count++;
                Require(count<=60,"기준 영상의 출력 길이를 초과했습니다.");
            }
            await process.WaitForExitAsync(timeout.Token);
            double elapsed=clock.Elapsed.TotalMilliseconds;
            string error=await errors;
            Require(process.ExitCode==0,error);Require(count==50,"기준 변환 프레임 수가 다릅니다.");
            return new(decoderThreads==1?"FFmpeg 제품 설정":"FFmpeg 자동 병렬",first,elapsed,count);
        }
        catch
        {
            if(!process.HasExited)process.Kill(entireProcessTree:true);
            await process.WaitForExitAsync();
            try{await errors;}catch(OperationCanceledException){}
            throw;
        }
    }
}
