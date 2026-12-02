using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class ImageAlignmentSnapTests
{
    // 맞닿는 변과 윗변 정렬의 이동량·안내선이 이미지 좌표로 정확히 계산됩니다.
    [Fact]
    public void SnapsAdjacentEdgesAndTop()
    {
        var snap = ImageAlignmentSnap.Snap(new(103, 2, 143, 22), [new(0, 0, 100, 80)], 1);
        Assert.Equal(new SKPoint(-3, -2), snap.Offset);
        Assert.Equal(new ImageAlignmentGuide(100, 0, 80), snap.Vertical);
        Assert.Equal(new ImageAlignmentGuide(0, 0, 140), snap.Horizontal);
    }

    // 중앙끼리 정렬하며 가장자리와 중앙 사이에는 임의의 스냅을 만들지 않습니다.
    [Fact]
    public void SnapsMatchingCenters()
    {
        var snap = ImageAlignmentSnap.Snap(new(31, 32, 71, 52), [new(0, 0, 100, 80)], 1);
        Assert.Equal(new SKPoint(-1, -2), snap.Offset);
        Assert.Equal(50, snap.Vertical!.Value.Coordinate);
        Assert.Equal(40, snap.Horizontal!.Value.Coordinate);
        Assert.Null(ImageAlignmentSnap.Snap(new(51, 200, 91, 220), [new(0, 0, 100, 80)], 1).Vertical);
    }

    // 확대·축소에 관계없이 화면 8픽셀 안에서만 정렬합니다.
    [Theory]
    [InlineData(.1)]
    [InlineData(.25)]
    [InlineData(1)]
    [InlineData(2)]
    public void UsesScreenSpaceTolerance(double zoom)
    {
        var near = (float)(7 / zoom); var far = (float)(9 / zoom);
        Assert.NotNull(ImageAlignmentSnap.Snap(new(1000 + near, 0, 1500 + near, 1000), [new(0, 0, 1000, 1000)], zoom).Vertical);
        Assert.Null(ImageAlignmentSnap.Snap(new(1000 + far, 0, 1500 + far, 1000), [new(0, 0, 1000, 1000)], zoom).Vertical);
    }

    // 가장 가까운 대상을 고르고 Shift로 고정한 축은 변경하지 않습니다.
    [Fact]
    public void ChoosesNearestTargetWithoutBreakingAxisLock()
    {
        var snap = ImageAlignmentSnap.Snap(new(103, 2, 143, 22), [new(0, 0, 100, 80), new(0, 0, 105, 80)], 1, vertical: false);
        Assert.Equal(new SKPoint(2, 0), snap.Offset);
        Assert.Null(snap.Horizontal);
        Assert.Equal(105, snap.Vertical!.Value.Coordinate);
        Assert.Equal(default, ImageAlignmentSnap.Snap(new(0, 0, 20, 20), [], 1));
    }

    // 이동 사진과 빈 바탕을 제외하고 회전한 다른 사진만 정렬 대상으로 반환합니다.
    [Fact]
    public void SessionTargetsExcludeMovingImageAndEmptyBackground()
    {
        using var bitmap = new SKBitmap(100, 80); bitmap.Erase(SKColors.Transparent);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var session = new ShareXEditorSession(data.ToArray(), null, true);
        session.InsertImage(data.ToArray(), new(0, 0));
        var first = session.Core.SelectedAnnotation!.Id;
        Assert.Empty(session.GetImageAlignmentBounds(first));
        session.InsertImage(data.ToArray(), new(100, 0));
        session.Core.SelectedAnnotation!.RotationAngle = 90;
        var revision = session.Revision;
        Assert.Equal(new SKRect(110, -10, 190, 90), Assert.Single(session.GetImageAlignmentBounds(first)));
        Assert.Equal(revision, session.Revision);
    }
}
