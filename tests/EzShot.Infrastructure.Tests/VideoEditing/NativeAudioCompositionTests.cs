using EzShot.NativeBridge;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeAudioCompositionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "EzShot-native-mix-" + Guid.NewGuid().ToString("N"));

    // 검사 작업만 포함하는 독립 폴더를 만듭니다.
    public NativeAudioCompositionTests() => Directory.CreateDirectory(root);

    // 실제 서비스는 FFmpeg가 없어도 오디오를 만들고 연속 컷에서는 같은 완성 캐시를 재사용합니다.
    [Fact]
    public async Task ProductServiceRendersWithoutFfmpegAndReusesContinuousCut()
    {
        var source = WriteSource(.2f, -.1f, 4800);
        var asset = new VideoAsset { VideoPath = source, AudioKind = VideoAudioKind.Embedded, Duration = TimeSpan.FromMilliseconds(100),
            Width = 64, Height = 64, FrameRateNumerator = 30, Name = "오디오 원본" };
        var track = new VideoTimelineTrack(Guid.NewGuid(), "영상");
        var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, 64, 64);
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(64,64),
            [new(Guid.NewGuid(), asset.Id, TimeSpan.Zero, asset.Duration, TrackId: track.Id, PlacementId: placement.Id)],
            TimeSpan.Zero, 80, [track], [placement]);
        var assets = new Dictionary<Guid,VideoAsset> { [asset.Id] = asset };
        var service = new VideoTimelineMediaService(Path.Combine(root,"존재하지않는-ffmpeg.exe"),Path.Combine(root,"cache"));
        var path = (await service.EnsurePlaybackAudioAsync(project, assets))!;
        Assert.Equal(9600, (await Read(path)).Length);
        var editor = new VideoTimelineEditor(project);
        Assert.True(editor.Split(TimeSpan.FromMilliseconds(50), project.Clips[0].Id));
        Assert.Equal(path, await service.EnsurePlaybackAudioAsync(editor.Project, assets));
        Assert.Empty(Directory.GetDirectories(Path.Combine(root,"cache")));
    }

    // 선행 무음·원본 트림·끝 패딩을 실제 생성 파일의 절대 표본 시각으로 확인합니다.
    [Theory]
    [InlineData(.025)] [InlineData(-.025)] [InlineData(.2)]
    public async Task OffsetGapAndSourceEnd(double offset)
    {
        var source = WriteSource(.2f, -.1f, 4800);
        var output = Path.Combine(root, "result.wav");
        await NativeAudioComposition.RenderAsync([new(source,0,1_000_000,(long)(offset*10_000_000),1_000_000,2_000_000,1)],3_000_000,output);
        var samples = await Read(output);
        Assert.Equal(14400*2,samples.Length);
        var lead = Math.Clamp((int)Math.Round(offset*48000),0,4800);
        var available = Math.Clamp(4800-(int)Math.Round(Math.Max(0,-offset)*48000),0,4800);
        for(var n=0;n<14400;n++)
        {
            var active = n>=4800+lead && n<Math.Min(9600,4800+lead+available);
            Assert.InRange(Math.Abs(samples[n*2]-(active ? .2f : 0f)),0,1f/32768);
            Assert.InRange(Math.Abs(samples[n*2+1]-(active ? -.1f : 0f)),0,1f/32768);
        }
    }

    // 네 원본을 넘는 배치도 같은 순서로 합산하며 중간 파일과 입력 핸들을 남기지 않습니다.
    [Fact]
    public async Task NineOverlappingSourcesUseOneFinalLimiter()
    {
        var source=WriteSource(.1f,-.05f,4800);var output=Path.Combine(root,"result.wav");
        var clips=Enumerable.Range(0,9).Select(_=>new NativeAudioClip(source,0,1_000_000,0,0,1_000_000,1)).ToArray();
        await NativeAudioComposition.RenderAsync(clips,1_000_000,output);
        var samples=await Read(output);Assert.Equal(9600,samples.Length);
        for(var i=0;i<samples.Length;i+=2)
        {
            Assert.InRange(Math.Abs(samples[i]-.9f),0,1f/32768);
            Assert.InRange(Math.Abs(samples[i+1]+.45f),0,1f/32768);
        }
        Assert.Empty(Directory.GetFiles(root,"audio-pass-*.wav"));File.Delete(source);
    }

    // 원본 파일이 없거나 출력이 이미 존재하면 파일을 덮어쓰지 않고 명시적으로 실패합니다.
    [Fact]
    public async Task FailureAndCancellationPreserveFiles()
    {
        var source=WriteSource(.2f,-.1f,4800);var output=Path.Combine(root,"result.wav");
        var clip=new NativeAudioClip(source,0,1_000_000,0,0,1_000_000,1);
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>NativeAudioComposition.RenderAsync([clip],1_000_000,output,cancellation.Token));
        Assert.False(File.Exists(output));await File.WriteAllTextAsync(output,"보존");
        await Assert.ThrowsAnyAsync<Exception>(()=>NativeAudioComposition.RenderAsync([clip],1_000_000,output));
        Assert.Equal("보존",await File.ReadAllTextAsync(output));File.Delete(source);
        await Assert.ThrowsAnyAsync<Exception>(()=>NativeAudioComposition.RenderAsync([clip],1_000_000,output));
    }

    // 외부 코덱 없이 일정한 스테레오 원본을 생성합니다.
    private string WriteSource(float left,float right,int frames)
    {
        var path=Path.Combine(root,"source.wav");using var writer=new NativePcmWaveWriter(path,48000,2,3,true);
        var values=new float[frames*2];for(var n=0;n<frames;n++){values[n*2]=left;values[n*2+1]=right;}
        writer.Write(values);writer.Finish();return path;
    }

    // 완성 WAV를 네이티브 읽기로 열어 표본 수와 실제 데이터를 회수합니다.
    private static async Task<float[]> Read(string path)
    {
        using var reader=await NativeAudioReader.OpenAsync(path);var output=new float[checked((int)reader.Info.TotalFrames*2)];var offset=0;
        while(offset<output.Length){var block=await reader.ReadAsync(output.AsMemory(offset));Assert.True(block.FrameCount>0);offset+=block.FrameCount*2;}
        return output;
    }

    // 검사에서 생성한 경로만 정리합니다.
    public void Dispose()=>Directory.Delete(root,true);
}
