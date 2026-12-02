using EzShot.NativeBridge;
using Xunit;

namespace EzShot.Infrastructure.Tests.VideoEditing;

public sealed class NativeFlacAudioTests : IDisposable
{
    private readonly string _folder=Path.Combine(Path.GetTempPath(),"ezshot-flac-"+Guid.NewGuid().ToString("N"));
    private const string Constant="664c6143800000220100010000000000000001f400300000010000000000000000000000000000000000fff874000000ffd60030de59";

    // 검사마다 독립된 원본 폴더를 준비합니다.
    public NativeFlacAudioTests()=>Directory.CreateDirectory(_folder);

    // 반복 탐색·종료·취소 뒤에도 정확한 표본과 파일 소유권을 유지합니다.
    [Fact]
    public async Task ExactSeekCancelAndRelease()
    {
        var path=Path.Combine(_folder,"상수.flac");await File.WriteAllBytesAsync(path,Convert.FromHexString(Constant));
        using(var reader=await NativeAudioReader.OpenAsync(path))
        {
            Assert.Equal(256,reader.Info.TotalFrames);Assert.Equal(8000u,reader.Info.SampleRate);
            var output=new float[64];
            foreach(var position in new long[]{251,0,113,256,3,200})
            {
                var block=await reader.ReadAsync(output,position);
                Assert.Equal(position,block.StartFrame);Assert.Equal(Math.Min(64,256-position),block.FrameCount);
                Assert.All(output.Take(block.FrameCount),value=>Assert.Equal(.375f,value));
            }
            using var cancellation=new CancellationTokenSource();cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>reader.ReadAsync(output,0,cancellation.Token));
            var restored=await reader.ReadAsync(output,0);Assert.Equal(64,restored.FrameCount);
        }
        using var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        Assert.Equal(Constant.Length/2,exclusive.Length);
    }

    // 손상된 검사합과 잘린 오디오는 디코딩 실패로 전달하고 원본 파일을 해제합니다.
    [Theory]
    [InlineData("header")]
    [InlineData("crc")]
    [InlineData("truncated")]
    [InlineData("duration")]
    public async Task CorruptionIsNotReturnedAsSilence(string kind)
    {
        var path=Path.Combine(_folder,"손상.flac");var bytes=Convert.FromHexString(Constant);
        if(kind=="header")bytes[49]^=1;
        if(kind=="crc")bytes[^1]^=1;
        if(kind=="truncated")Array.Resize(ref bytes,bytes.Length-1);
        if(kind=="duration")bytes[25]=255;
        await File.WriteAllBytesAsync(path,bytes);
        using(var reader=await NativeAudioReader.OpenAsync(path))
            await Assert.ThrowsAsync<InvalidDataException>(async()=>{while((await reader.ReadAsync(new float[512])).FrameCount!=0){}});
        using var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        Assert.True(exclusive.Length>0);
    }

    // 검사에서 생성한 전용 폴더만 제거합니다.
    public void Dispose()=>Directory.Delete(_folder,true);
}
