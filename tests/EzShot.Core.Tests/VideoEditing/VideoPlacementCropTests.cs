using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPlacementCropTests
{
    // 모든 손잡이가 배율과 원본 위치를 유지하며 영역만 줄이고 다시 전체로 복원합니다.
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)]
    public void CropAndRestoreKeepOriginalScale(int handle)
    {
        var original = new VideoPlacement(Guid.NewGuid(), -100, 30, 400, 200);
        var (x, y) = VideoPlacementResize.GetDirection(handle);
        var cropped = VideoPlacementCrop.Transform(original, handle, -50 * x, -30 * y);
        Assert.Equal(x == 0 ? 400 : 350, cropped.Width);
        Assert.Equal(y == 0 ? 200 : 170, cropped.Height);
        Assert.Equal(original, VideoPlacementCrop.GetFullBounds(cropped));
        var restored = VideoPlacementCrop.Transform(cropped, handle, 1000 * x, 1000 * y);
        Assert.Equal(original, restored);
    }

    // 자른 뒤 재차 자르거나 확대해도 원본 좌표 비율과 영상 위치가 일관됩니다.
    [Fact]
    public void RepeatedCropAndResizeKeepSourceRegion()
    {
        var original = new VideoPlacement(Guid.NewGuid(), 0, 0, 400, 200);
        var first = VideoPlacementCrop.Transform(original, 4, 100, 0);
        var second = VideoPlacementCrop.Transform(first, 7, 0, -100);
        Assert.Equal(new VideoSourceCrop(.25, 0, 1, .5), second.Crop);
        Assert.Equal(original, VideoPlacementCrop.GetFullBounds(second));
        var scaled = VideoPlacementResize.Transform(second, 5, 300, 0, false, false);
        Assert.Equal(second.Crop, scaled.Crop);
        var full = VideoPlacementCrop.GetFullBounds(scaled);
        Assert.Equal(800, full.Width);
        Assert.Equal(200, full.Height);
        Assert.Equal(-100, full.X);
    }

    // 반대 경계를 넘어도 뒤집히지 않고 원본 범위 안의 최소 영역이 남습니다.
    [Theory]
    [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)]
    public void CrossingHandleKeepsOnePixel(int handle)
    {
        var original = new VideoPlacement(Guid.NewGuid(), 0, 0, 400, 200);
        var (x, y) = VideoPlacementResize.GetDirection(handle);
        var crop = VideoPlacementCrop.Transform(original, handle, -1000 * x, -1000 * y);
        Assert.Equal(x == 0 ? 400 : 1, crop.Width);
        Assert.Equal(y == 0 ? 200 : 1, crop.Height);
        Assert.InRange(crop.X, 0, 399);
        Assert.InRange(crop.Y, 0, 199);
    }

    // 중심 기준 자르기도 원본 배율을 유지하며 비율 유지 옵션과 무관하게 작동합니다.
    [Fact]
    public void CenteredCropDoesNotScaleOrLockAspect()
    {
        var original = new VideoPlacement(Guid.NewGuid(), 0, 0, 400, 200);
        var crop = VideoPlacementCrop.Transform(original, 3, -50, -10, true);
        Assert.Equal(300, crop.Width);
        Assert.Equal(180, crop.Height);
        Assert.Equal(50, crop.X);
        Assert.Equal(10, crop.Y);
        Assert.Equal(original, VideoPlacementCrop.GetFullBounds(crop));
        Assert.Equal(original, VideoPlacementCrop.Transform(crop, 3, 50, 10, true));
        Assert.True(crop.PreserveAspect);
    }

    // 빈 영역·범위 초과·비정상 수치는 저장 또는 렌더 이전에 거부합니다.
    [Theory]
    [InlineData(-.1, 0, 1, 1)] [InlineData(0, 0, 1.1, 1)]
    [InlineData(.5, 0, .5, 1)] [InlineData(0, 1, 1, 0)]
    [InlineData(double.NaN, 0, 1, 1)] [InlineData(0, 0, double.PositiveInfinity, 1)]
    public void InvalidSourceRegionIsRejected(double left, double top, double right, double bottom) =>
        Assert.Throws<ArgumentException>(() => VideoPlacementCrop.Validate(new(left, top, right, bottom)));

    // 자르기는 공유 배치·자동 캔버스·실행 취소와 프레임 캐시의 내용 식별에 함께 반영됩니다.
    [Fact]
    public void CropChangesCanvasHistoryAndCacheIdentity()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        var asset = Guid.NewGuid();
        editor.Insert(asset, TimeSpan.FromSeconds(2), TimeSpan.Zero, 400, 200, 0, 0);
        var original = editor.Project;
        var versions = new Dictionary<Guid, string> { [asset] = "원본" };
        var before = new VideoPreviewRenderPlan(original, 100, 50, 4, versions);
        editor.Split(TimeSpan.FromSeconds(1));
        var cropped = VideoPlacementCrop.Transform(original.Placements[0], 5, -100, 0);
        Assert.True(editor.UpdatePlacement(cropped));
        Assert.Equal(300, editor.Project.CanvasBounds.Width);
        Assert.All(editor.Project.Clips, c => Assert.Equal(cropped.Id, c.PlacementId));
        var after = new VideoPreviewRenderPlan(editor.Project, 100, 50, 4, versions);
        Assert.False(after.IsValid(before.GetKey(0)));
        Assert.True(editor.Undo());
        Assert.Equal(original.Placements[0], editor.Project.Placements[0]);
        Assert.True(editor.Redo());
        Assert.Equal(cropped, editor.Project.Placements[0]);
    }

    // 캔버스 크기가 같아도 자르는 원본 영역이 달라지면 이전 캐시를 재사용하지 않습니다.
    [Fact]
    public void ChangingOnlySourceWindowInvalidatesCachedFrames()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        var asset = Guid.NewGuid();
        editor.Insert(asset, TimeSpan.FromSeconds(2), TimeSpan.Zero, 400, 200, 0, 0);
        var p = editor.Project.Placements[0];
        editor.UpdatePlacement(p with { Crop = new(0, 0, .5, 1) });
        var versions = new Dictionary<Guid, string> { [asset] = "원본" };
        var before = new VideoPreviewRenderPlan(editor.Project, 400, 200, 1, versions);
        var bounds = editor.Project.CanvasBounds;
        editor.UpdatePlacement(p with { Crop = new(.5, 0, 1, 1) });
        var after = new VideoPreviewRenderPlan(editor.Project, 400, 200, 1, versions);
        Assert.Equal(bounds, editor.Project.CanvasBounds);
        Assert.False(after.IsValid(before.GetKey(0)));
    }
}
