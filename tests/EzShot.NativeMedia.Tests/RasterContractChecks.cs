using EzShot.NativeBridge;

internal static partial class Program
{
    // 네이티브 합성의 버퍼 경계·알파·반복 사용을 비교 도구와 독립적으로 검사합니다.
    private static void VerifyRasterContracts()
    {
        var layout = new NativeRasterLayout(3,2,15,NativePixelAlpha.Premultiplied);
        byte[] output=Enumerable.Repeat((byte)99,30).ToArray();
        NativeBackend.ClearRaster(output,layout,0xff204080);
        Require(output.AsSpan(0,4).SequenceEqual(new byte[]{128,64,32,255}) && output[12]==99,"배경·행 패딩이 잘못됐습니다.");
        byte[] source=Enumerable.Range(0,4).SelectMany(_=>new byte[]{0,0,128,128}).ToArray();
        NativeBackend.OverlayRaster(source,new(2,2,8,NativePixelAlpha.Premultiplied),output,layout,-1,1);
        Require(output.AsSpan(15,4).SequenceEqual(new byte[]{64,32,144,255}) && output[27]==99,"클리핑 또는 알파 합성이 잘못됐습니다.");
        byte[] expected=output.ToArray();
        NativeBackend.OverlayRaster(source,new(2,2,8,NativePixelAlpha.Premultiplied),output,layout,int.MaxValue,int.MinValue);
        Require(output.AsSpan().SequenceEqual(expected),"화면 밖 레이어가 출력을 변경했습니다.");
        try {NativeBackend.OverlayRaster(output,layout,output,layout,0,0);throw new InvalidOperationException("겹친 버퍼를 허용했습니다.");}
        catch(ArgumentException) {}
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        try {NativeBackend.ClearRaster(output,layout,0,cancelled.Token);throw new InvalidOperationException("배경 취소를 무시했습니다.");}
        catch(OperationCanceledException) {}
        Require(output.AsSpan().SequenceEqual(expected),"시작 전에 취소한 합성이 출력을 변경했습니다.");
        using(var alphaPlan=new NativeRasterPlan(new(2,1,8,NativePixelAlpha.Straight),new(1,1)))
        {
            byte[] alphaOutput=new byte[4];alphaPlan.Render(new byte[]{0,0,255,0,255,0,0,255},alphaOutput);
            Require(alphaOutput.AsSpan().SequenceEqual(new byte[]{128,0,0,128}),"축소 후 투명 경계의 색이 번집니다.");
        }
        var random=new Random(75491);
        byte[] pixels=new byte[31*17*4];random.NextBytes(pixels);
        for(int i=3;i<pixels.Length;i+=4)pixels[i]=255;
        foreach(var (w,h) in new[]{(1,1),(1,37),(61,1),(7,5),(13,23),(62,34)})
        {
            using var plan=new NativeRasterPlan(new(31,17,31*4,NativePixelAlpha.Opaque),new(w,h));
            byte[] actual=new byte[w*h*4];plan.Render(pixels,actual);
            byte[] reference=DirectTriangleReference(pixels,31,17,w,h);
            var difference=Difference(actual,reference);
            Require(difference.Maximum<=1,"독립 삼각 필터 수치 기준과 다릅니다.");
            plan.Render(pixels,actual);Require(Difference(actual,reference).Maximum<=1,"행 캐시 재사용 결과가 다릅니다.");
            Results.Add(new{Stage="픽셀 변환 수치 계약",Width=w,Height=h,Difference=difference});
        }
        using var released=new NativeRasterPlan(new(1,1,4,NativePixelAlpha.Opaque),new(1,1));released.Dispose();
        try {released.Render(new byte[4],new byte[4]);throw new InvalidOperationException("해제한 계획을 실행했습니다.");}
        catch(ObjectDisposedException) {}
        Results.Add(new{Stage="합성 ABI 계약",Passed=true});
        Console.WriteLine("픽셀 변환·알파·클리핑·버퍼·수명 계약 검증 완료");
    }

    // 분리형 캐시나 정수 계수 없이 원본 픽셀의 2차원 삼각 가중치를 직접 계산합니다.
    private static byte[] DirectTriangleReference(byte[] input,int width,int height,int targetWidth,int targetHeight)
    {
        byte[] output=new byte[targetWidth*targetHeight*4];
        double scaleX=(double)width/targetWidth,scaleY=(double)height/targetHeight;
        double radiusX=Math.Max(1,scaleX),radiusY=Math.Max(1,scaleY);
        for(int y=0;y<targetHeight;y++)for(int x=0;x<targetWidth;x++)
        {
            double centerX=(x+0.5)*scaleX-0.5,centerY=(y+0.5)*scaleY-0.5,total=0;
            double[] sum=new double[4];
            for(int sy=(int)Math.Floor(centerY-radiusY);sy<=Math.Ceiling(centerY+radiusY);sy++)
                for(int sx=(int)Math.Floor(centerX-radiusX);sx<=Math.Ceiling(centerX+radiusX);sx++)
                {
                    double weight=Math.Max(0,1-Math.Abs(sx-centerX)/radiusX)*Math.Max(0,1-Math.Abs(sy-centerY)/radiusY);
                    if(weight==0)continue;
                    int offset=(Math.Clamp(sy,0,height-1)*width+Math.Clamp(sx,0,width-1))*4;
                    total+=weight;for(int c=0;c<4;c++)sum[c]+=input[offset+c]*weight;
                }
            for(int c=0;c<4;c++)output[(y*targetWidth+x)*4+c]=(byte)Math.Round(sum[c]/total,MidpointRounding.AwayFromZero);
        }
        return output;
    }
}