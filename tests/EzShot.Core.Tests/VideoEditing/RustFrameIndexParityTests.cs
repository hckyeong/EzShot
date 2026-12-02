using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class RustFrameIndexParityTests
{
    // 등록·삭제·검색·스냅샷을 고정 난수 명령으로 재생하여 기존 페이지 인덱스와 대조합니다.
    [Fact]
    public void FrameCommandsMatchManagedReference()
    {
        var expected=new ManagedFrameIndexReference(); using var actual=new VideoPreviewFrameIndex();
        var random=new Random(3671);
        foreach(long frame in new[]{0L,1,63,64,4095,4096,long.MaxValue-63,long.MaxValue-1,long.MaxValue})
        { expected.Add(frame); actual.Add(frame); }
        for(int i=0;i<15000;i++)
        {
            long frame=random.Next(25000);
            if(i%3==0) { expected.Remove(frame); actual.Remove(frame); }
            else { expected.Add(frame); actual.Add(frame); }
            Assert.Equal(expected.PageCount,actual.PageCount);
            long end=frame+random.Next(0,10000);
            Assert.Equal(expected.NextMissingFrame(frame,end),actual.NextMissingFrame(frame,end));
            if(i%151==0) Assert.Equal(ManagedFrameIndexReference.Merge(expected.Capture()).ToArray(),VideoPreviewFrameIndex.Merge(actual.Capture()).ToArray());
        }
        Assert.Equal(expected.NextMissingFrame(long.MaxValue-63,long.MaxValue),actual.NextMissingFrame(long.MaxValue-63,long.MaxValue));
        Assert.Equal(ManagedFrameIndexReference.Merge(expected.Capture()).ToArray(),VideoPreviewFrameIndex.Merge(actual.Capture()).ToArray());
    }

    // 빈 구간·가득 찬 워드·폐기 후 호출의 경계를 검증합니다.
    [Fact]
    public void FullWordsAndLifetimeAreSafe()
    {
        using var index=new VideoPreviewFrameIndex();
        for(int frame=0;frame<8192;frame++) index.Add(frame);
        Assert.Equal(8192,index.NextMissingFrame(0,9000));
        Assert.Equal(new[]{(0L,8192L)},VideoPreviewFrameIndex.Merge(index.Capture()));
        var snapshot=index.Capture();
        for(int frame=0;frame<8192;frame++) index.Remove(frame);
        Assert.Equal(0,index.PageCount);
        Assert.Equal(new[]{(0L,8192L)},VideoPreviewFrameIndex.Merge(snapshot));
        Assert.Throws<ArgumentOutOfRangeException>(()=>index.Add(-1));
        index.Dispose(); index.Dispose();
        Assert.Throws<ObjectDisposedException>(()=>index.Add(1));
    }
}