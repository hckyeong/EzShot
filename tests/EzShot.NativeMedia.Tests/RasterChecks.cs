using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using EzShot.NativeBridge;

internal static partial class Program
{
    // 디코딩 오차를 제외한 동일 BGRA 입력으로 자르기·회전·크기 조절을 독립 비교합니다.
    private static async Task VerifyRasterAsync(string ffmpeg)
    {
        Require(Marshal.SizeOf<NativeRasterLayout>() == 16 && Marshal.SizeOf<NativeRasterTransform>() == 48, "픽셀 변환 ABI 크기가 다릅니다.");
        const int width = 64, height = 48;
        byte[] source = new byte[width * height * 4];
        var random = new Random(3419);
        random.NextBytes(source);
        for (int i=3;i<source.Length;i+=4) source[i]=255;
        bool allCompatible = true;
        foreach (var (w,h,rotation,crop) in new (int,int,uint,bool)[] {
            (64,48,0,false),(48,64,90,false),(64,48,180,false),(48,64,270,false),
            (32,24,0,true),(24,32,90,true),(128,96,0,false),(32,24,0,false),
            (31,19,0,false),(7,5,0,false),(1,1,0,false),(1,97,0,false),(129,1,0,false),
            (29,21,270,true) })
        {
            var transform = new NativeRasterTransform(w,h,rotation,
                left:crop ? 0.25 : 0, top:crop ? 0.25 : 0, right:crop ? 0.75 : 1, bottom:crop ? 0.75 : 1);
            using var plan = new NativeRasterPlan(new(width,height,width*4,NativePixelAlpha.Opaque), transform, NativeRasterProfile.Video);
            byte[] actual = new byte[w*h*4];
            plan.Render(source,actual);
            string filter = rotation switch { 90 => "transpose=clock,", 180 => "hflip,vflip,", 270 => "transpose=cclock,", _ => "" };
            if (crop) filter += "crop=iw/2:ih/2:iw/4:ih/4:exact=1,";
            filter += $"scale={w}:{h}:flags=bilinear,format=bgra";
            byte[] expected=await RasterReferenceAsync(ffmpeg,source,width,height,w*h*4,filter);
            PixelDifference difference=Difference(actual,expected);
            Results.Add(new {Stage="픽셀 변환 비교",Width=w,Height=h,Rotation=rotation,Crop=crop,Difference=difference});
            Console.WriteLine($"픽셀 변환 {w}×{h}, 회전 {rotation}, 자르기 {crop}: 최대 {difference.Maximum}, 평균 {difference.MeanAbsoluteRgb:F4}");
            bool unscaled = !crop ? (rotation%180==0 ? (w==width&&h==height) : (w==height&&h==width)) : (rotation%180==0 ? (w==width/2&&h==height/2) : (w==height/2&&h==width/2));
            allCompatible &= unscaled ? actual.AsSpan().SequenceEqual(expected) : difference.Maximum<=3 && difference.MeanAbsoluteRgb<1;
            byte[] second=new byte[actual.Length]; plan.Render(source,second);
            Require(second.AsSpan().SequenceEqual(actual),"변환 계획 재사용 결과가 다릅니다.");
            using var cancel=new CancellationTokenSource(); cancel.Cancel();
            try { plan.Render(source,second,cancel.Token); throw new InvalidOperationException("픽셀 변환 취소가 적용되지 않았습니다."); }
            catch(OperationCanceledException) { }
            plan.Render(source,second);
            Require(second.AsSpan().SequenceEqual(actual),"취소 후 변환 결과가 다릅니다.");
        }
        Require(allCompatible, "기존 엔진과 축소 결과가 다릅니다. 제품 연결 전 호환성 해결이 필요합니다.");
    }

    // 자신이 시작한 기준 프로세스만 관리하고 프레임 하나로 입출력 메모리를 제한합니다.
    private static async Task<byte[]> RasterReferenceAsync(string ffmpeg,byte[] source,int width,int height,int outputBytes,string filter)
    {
        var start=new ProcessStartInfo(ffmpeg) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{"-hide_banner","-loglevel","error","-f","rawvideo","-pixel_format","bgra","-video_size",$"{width}x{height}","-framerate","1","-i","pipe:0","-vf",filter,"-frames:v","1","-threads","1","-f","rawvideo","-pix_fmt","bgra","pipe:1"})start.ArgumentList.Add(arg);
        using var process=Process.Start(start)??throw new IOException("기준 픽셀 처리기를 실행할 수 없습니다.");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task<string> errors=process.StandardError.ReadToEndAsync();
        byte[] result=new byte[outputBytes];
        Task read=process.StandardOutput.BaseStream.ReadExactlyAsync(result,timeout.Token).AsTask();
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(source,timeout.Token);
            process.StandardInput.Close();
            await read;
            Require(await process.StandardOutput.BaseStream.ReadAsync(new byte[1],timeout.Token)==0,"기준 출력 크기가 예상과 다릅니다.");
            await process.WaitForExitAsync(timeout.Token);
            string error=await errors;
            if(process.ExitCode!=0)throw new IOException(error);
            return result;
        }
        catch
        {
            if(!process.HasExited)process.Kill(entireProcessTree:true);
            await process.WaitForExitAsync();
            try {await read;}catch(IOException){}catch(OperationCanceledException){}
            await errors;
            throw;
        }
    }
}