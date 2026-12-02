using System.Diagnostics;
using System.Text.Json;
using EzShot.Core.VideoEditing;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class NativeFfv1BenchmarkTests
{
    private sealed record Measurement(string Engine,int Height,int Run,double FirstMilliseconds,double TotalMilliseconds,double CloseMilliseconds);

    // 명시적 실행에서만 실제 공급기의 원본 열기·디코딩·축소·합성·종료 시간을 비교합니다.
    [Fact]
    [Trait("Category","NativeFrameBenchmark")]
    public async Task CompareLosslessPreviewSuppliers()
    {
        if(Environment.GetEnvironmentVariable("EZSHOT_FFV1_SOURCE_BENCHMARK")!="1") return;
        var directory=new DirectoryInfo(AppContext.BaseDirectory);
        while(directory is not null && !File.Exists(Path.Combine(directory.FullName,"EzShot.sln"))) directory=directory.Parent;
        string root=directory?.FullName ?? throw new DirectoryNotFoundException();
        string samples=Environment.GetEnvironmentVariable("EZSHOT_MEDIA_SAMPLES") ?? Path.Combine(root,"artifacts/migration/media-sampling-final/samples");
        var rows=new List<Measurement>();var comparisons=new List<object>();
        foreach(int height in new[] {1080,2160})
        {
            int width=height*16/9;
            string path=Path.Combine(samples,$"ffv1-benchmark-{height}.mkv");
            Guid asset=Guid.NewGuid(),track=Guid.NewGuid(),placement=Guid.NewGuid();
            var project=new VideoTimelineProject(Guid.NewGuid(),7,new(width,height,24),
                [new(Guid.NewGuid(),asset,TimeSpan.Zero,TimeSpan.FromSeconds(.5),TrackId:track,PlacementId:placement)],
                TimeSpan.Zero,80,[new(track,"원본")],[new(placement,0,0,width,height)]);
            var paths=new Dictionary<Guid,string> {[asset]=path};
            for(int run=0;run<5;run++)
            {
                var values=new Dictionary<bool,List<byte[]>>();
                foreach(bool native in run%2==0 ? new[] {false,true}:new[] {true,false})
                {
                    var watch=Stopwatch.StartNew();
                    var source=native ? new EzShot.App.Services.VideoCompositionFrameSource(Path.Combine(root,"없는-FFmpeg.exe"),project,paths,960,540):null;
                    var reference=native ? null:new LegacyVideoCompositionFrameSource(Path.Combine(root,"third_party/ffmpeg/bin/ffmpeg.exe"),project,paths,960,540);
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    var pixels=new List<byte[]>();double first=0,total;
                    try
                    {
                        for(int frame=0;frame<12;frame++)
                        {
                            var time=TimeSpan.FromSeconds(frame/24d);
                            pixels.Add(source is null ? await reference!.RenderFrameAsync(time,timeout.Token):await source.RenderFrameAsync(time,timeout.Token));
                            if(frame==0) first=watch.Elapsed.TotalMilliseconds;
                        }
                        total=watch.Elapsed.TotalMilliseconds;
                    }
                    finally
                    {
                        watch.Restart();source?.Dispose();reference?.Dispose();
                        await (source?.Completion ?? reference!.Completion).WaitAsync(timeout.Token);
                    }
                    rows.Add(new(native?"Rust":"기존 FFmpeg 공급기",height,run,first,total,watch.Elapsed.TotalMilliseconds));
                    values[native]=pixels;
                }
                int maximum=0;long sum=0;
                for(int frame=0;frame<12;frame++)
                {
                    byte[] expected=values[false][frame],actual=values[true][frame];
                    Assert.Equal(expected.Length,actual.Length);
                    for(int i=0;i<actual.Length;i++)
                    {
                        if(i%4==3) Assert.Equal(expected[i],actual[i]);
                        int delta=Math.Abs(expected[i]-actual[i]);maximum=Math.Max(maximum,delta);sum+=delta;
                    }
                }
                double mean=sum/(12d*960*540*4);
                comparisons.Add(new {Height=height,Run=run,Maximum=maximum,Mean=mean});
                Assert.True(maximum<=3 && mean<1,$"{height}p 반복 {run}: 최대 {maximum}, 평균 {mean}");
            }
        }
        string output=Path.Combine(root,"artifacts/migration/ffv1-reference/preview-benchmark.json");
        await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new {Measurements=rows,Differences=comparisons},new JsonSerializerOptions {WriteIndented=true}));
    }
}
