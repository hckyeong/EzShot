using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPreviewFrameIndexTests
{
    // 먼 프레임도 실제 비트가 있는 페이지만 사용하고 마지막 삭제 때 반환합니다.
    [Fact]
    public void SparsePagesAreAllocatedAndReleasedOnlyForPresentFrames()
    {
        var index = new VideoPreviewFrameIndex();
        index.Add(0); index.Add(4095); index.Add(1_000_000_000);
        Assert.Equal(2, index.PageCount);
        index.Remove(0); Assert.Equal(2, index.PageCount);
        index.Remove(4095); Assert.Equal(1, index.PageCount);
        index.Remove(1_000_000_000); Assert.Equal(0, index.PageCount);
    }

    // 대량 연속 프레임에서 워드와 페이지 경계의 구멍을 정확히 찾습니다.
    [Fact]
    public void LargeIndexFindsHolesAcrossWordAndPageBoundaries()
    {
        var index = new VideoPreviewFrameIndex();
        for (long frame = 0; frame < 100_000; frame++) index.Add(frame);
        Assert.Equal(100_000, index.NextMissingFrame(0, 100_000));
        foreach (var hole in new long[] { 63, 64, 4095, 4096, 99_999 })
        {
            index.Remove(hole);
            Assert.Equal(hole, index.NextMissingFrame(0, 100_000));
            Assert.Equal(hole, index.NextMissingFrame(hole, hole + 1));
            index.Add(hole);
        }
    }

    // 복사된 비트맵은 이후 수정과 독립적이며 페이지 경계도 하나의 구간으로 병합합니다.
    [Fact]
    public void SnapshotRemainsIndependentAndMergesPageBoundaries()
    {
        var index = new VideoPreviewFrameIndex();
        foreach (var frame in new long[] { 4094, 4095, 4096, 4098, 1 }) index.Add(frame);
        var snapshot = index.Capture();
        index.Remove(4095); index.Add(4097);
        Assert.Equal(new (long, long)[] { (1, 2), (4094, 4097), (4098, 4099) }, VideoPreviewFrameIndex.Merge(snapshot));
        Assert.Equal(new (long, long)[] { (1, 2), (4094, 4095), (4096, 4099) }, VideoPreviewFrameIndex.Merge(index.Capture()));
    }
}
