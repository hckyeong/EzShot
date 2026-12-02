using EzShot.NativeBridge;

internal static partial class Program
{
    // 실제 색 메타데이터를 가진 원본까지 RGB 자르기와 YUV 축소 경로를 구분해 비교합니다.
    private static async Task VerifyVideoRasterAsync(string root,string ffmpeg)
    {
        bool compatible=true;
        foreach(string name in new[]{"capture-h264.mkv","color-709.mp4","color-full.mp4","rotated-avc90.mp4","anamorphic.mp4","color-tagged-709.mp4","color-tagged-full.mp4"})
        {
            string path=Path.Combine(root,name);
            using var reader=await NativeVideoReader.OpenAsync(path);
            var request=new NativeFrameRequest { Frame=0,Speed=1,
                FrameRateNumerator=reader.Info.FrameRateNumerator,FrameRateDenominator=reader.Info.FrameRateDenominator };
            int sourceWidth=(int)reader.Info.Width,sourceHeight=(int)reader.Info.Height;
            int width=reader.Info.Rotation%180==0?sourceWidth:sourceHeight;
            int height=reader.Info.Rotation%180==0?sourceHeight:sourceWidth;
            var sizes=new (int Width,int Height)[]{(width,height),(width/2,height/2),(width/4,height/4),
                (width/8,height/8),(width/3|1,height/3|1),(1,1),(1,17),(17,1),(width*2,height*2)};
            foreach(bool crop in new[]{false,true})foreach(var size in sizes)
            {
                int w=size.Width,h=size.Height;
                var transform=new NativeRasterTransform(w,h,reader.Info.Rotation,
                    left:crop?0.25:0,top:crop?0.25:0,right:crop?0.75:1,bottom:crop?0.75:1);
                byte[] actual=new byte[w*h*4];
                Require(await reader.RenderFrameAsync(actual,request,transform) is not null,"변환할 첫 프레임이 없습니다.");
                string filter=crop?"format=bgra,crop=w='round(iw*0.75)-round(iw*0.25)':h='round(ih*0.75)-round(ih*0.25)':x='round(iw*0.25)':y='round(ih*0.25)':exact=1,":"";
                filter+=$"scale={w}:{h}:flags=bilinear,format=bgra";
                byte[] expected=await DecodeReferenceAsync(ffmpeg,path,0,autorotate:true,filter:filter);
                Require(actual.Length==expected.Length,"실제 영상 변환 크기가 다릅니다.");
                var difference=Difference(actual,expected);
                Results.Add(new{Stage="실제 영상 변환",Name=name,Width=w,Height=h,Crop=crop,Difference=difference});
                Console.WriteLine($"실제 영상 변환 {name}, {w}×{h}, 자르기 {(crop?"사용":"없음")}: 최대 {difference.Maximum}, 평균 {difference.MeanAbsoluteRgb:F4}");
                compatible &= difference.Maximum<=3 && difference.MeanAbsoluteRgb<1;
            }
        }
        Require(compatible,"원본 영상의 변환 경로가 기존 출력과 다릅니다.");
    }
}
