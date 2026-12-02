using System.Diagnostics;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class NativeFfv1FrameSourceTests
{
    // 투명·고비트 원본의 합성과 앞뒤 탐색을 실제 제품 공급기끼리 비교합니다.
    [Theory]
    [InlineData("bgra", 73, 49)]
    [InlineData("bgra", 36, 24)]
    [InlineData("yuva420p", 36, 24)]
    [InlineData("gbrap16le", 36, 24)]
    [InlineData("yuva444p16le", 36, 24)]
    public async Task LosslessAlphaAndSeekMatchPreviousSupplier(string format, int width, int height)
    {
        string root=Repository();
        string samples=Environment.GetEnvironmentVariable("EZSHOT_MEDIA_SAMPLES") ?? Path.Combine(root,"artifacts/migration/media-sampling-final/samples");
        string path=Path.Combine(samples,$"ffv1-{format}-v3-c2-q1-s9-crc1.mkv");
        Guid asset=Guid.NewGuid(), track=Guid.NewGuid(), placement=Guid.NewGuid();
        var project=new VideoTimelineProject(Guid.NewGuid(),7,new(73,49,10),
            [new(Guid.NewGuid(),asset,TimeSpan.Zero,TimeSpan.FromSeconds(1),TrackId:track,PlacementId:placement)],
            TimeSpan.Zero,80,[new(track,"원본")],[new(placement,0,0,73,49)]);
        var paths=new Dictionary<Guid,string> {[asset]=path};
        using var source=new EzShot.App.Services.VideoCompositionFrameSource(Path.Combine(root,"없는-FFmpeg.exe"),project,paths,width,height);
        using var reference=new LegacyVideoCompositionFrameSource(Path.Combine(root,"third_party/ffmpeg/bin/ffmpeg.exe"),project,paths,width,height);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            foreach(int frame in new[] {0,1,2,7,8,9,3,0,6})
            {
                var time=TimeSpan.FromMilliseconds(frame*100);
                byte[] expected=await reference.RenderFrameAsync(time,timeout.Token);
                byte[] actual=await source.RenderFrameAsync(time,timeout.Token);
                Assert.Equal(expected.Length,actual.Length);
                int maximum=0;long sum=0;
                for(int i=0;i<actual.Length;i++)
                {
                    if(i%4==3) Assert.Equal(expected[i],actual[i]);
                    int delta=Math.Abs(actual[i]-expected[i]); maximum=Math.Max(maximum,delta);sum+=delta;
                }
                double mean=sum/(double)actual.Length;
                Assert.True(maximum<=3 && mean<1,$"{format} {width}×{height} 프레임 {frame}: 최대 {maximum}, 평균 {mean}");
            }
        }
        finally {source.Dispose();reference.Dispose();await Task.WhenAll(source.Completion,reference.Completion).WaitAsync(timeout.Token);}
    }

    // 기존 편집창 자르기 표본과 같은 조건에서 실제 제품 공급기의 픽셀을 비교합니다.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public async Task LosslessCropMatchesExistingPreview(int divisor)
    {
        string root = Repository();
        string samples = Environment.GetEnvironmentVariable("EZSHOT_MEDIA_SAMPLES") ?? Path.Combine(root, "artifacts/migration/media-sampling-final/samples");
        string path = Path.Combine(samples, "crop-pattern-ffv1.mkv");
        var asset = new VideoAsset { VideoPath = path, Duration = TimeSpan.FromSeconds(1), Width = 64, Height = 32, FrameRateNumerator = 30 };
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(asset.Id, asset.Duration, TimeSpan.Zero, 64, 32, 0, 0);
        var cropped = VideoPlacementCrop.FromBounds(editor.Project.Placements[0], editor.Project.Placements[0] with { X = 33, Y = 9, Width = 30, Height = 14 });
        editor.UpdatePlacement(cropped);
        var dimensions = VideoPreviewQuality.GetDimensions(30, 14, divisor);
        using var source = new EzShot.App.Services.VideoCompositionFrameSource(Path.Combine(root, "없는-FFmpeg.exe"), editor.Project,
            new Dictionary<Guid, string> { [asset.Id] = path }, dimensions.Width, dimensions.Height, new Dictionary<Guid, VideoAsset> { [asset.Id] = asset });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        byte[] actual;
        try { actual = await source.RenderFrameAsync(TimeSpan.Zero, timeout.Token); }
        finally { source.Dispose(); await source.Completion.WaitAsync(timeout.Token); }
        byte[] expected = await Reference(root, path, $"format=bgra,crop=30:14:33:9:exact=1,scale={dimensions.Width}:{dimensions.Height}:flags=bilinear,setsar=1", timeout.Token);
        Assert.Equal(expected.Length, actual.Length);
        int first = Enumerable.Range(0, actual.Length).FirstOrDefault(i => actual[i] != expected[i], -1);
        Assert.True(first == -1, $"1/{divisor}, 바이트 {first}: 실제={(first >= 0 ? actual[first] : 0)}, 기준={(first >= 0 ? expected[first] : 0)}");
    }

    // 원본 파일만 읽는 숨김 기준 프로세스의 출력·오류를 동시에 회수합니다.
    private static async Task<byte[]> Reference(string root, string path, string filter, CancellationToken cancellation)
    {
        var info = new ProcessStartInfo(Path.Combine(root, "third_party/ffmpeg/bin/ffmpeg.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string value in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-i", path, "-vf", filter, "-frames:v", "1", "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" }) info.ArgumentList.Add(value);
        using var process = Process.Start(info)!;
        using var memory = new MemoryStream();
        Task copy = process.StandardOutput.BaseStream.CopyToAsync(memory, cancellation);
        Task<string> error = process.StandardError.ReadToEndAsync(cancellation);
        try { await process.WaitForExitAsync(cancellation); await copy; }
        catch { if (!process.HasExited) process.Kill(true); throw; }
        Assert.True(process.ExitCode == 0, await error);
        return memory.ToArray();
    }

    // 검사 실행 위치와 관계없이 저장소 기준 원본을 찾습니다.
    private static string Repository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "EzShot.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("EzShot 저장소를 찾을 수 없습니다.");
    }
}
