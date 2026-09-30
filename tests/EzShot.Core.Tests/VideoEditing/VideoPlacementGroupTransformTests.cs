using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoPlacementGroupTransformTests
{
    // 두 개·세 개·여덟 개 선택은 시작 스냅샷에서 동일한 비율과 상대 좌표로 변환합니다.
    [Theory]
    [InlineData(2)] [InlineData(3)] [InlineData(8)]
    public void ResizesFromSnapshotAndPreservesIndividualOptions(int count)
    {
        var originals = Enumerable.Range(0, count).Select(i => new VideoPlacement(Guid.NewGuid(), i * 40 - 60, i * 20 - 30,
            30 + i, 20 + i, i % 2 == 0, i % 2 != 0)).ToArray();
        var bounds = VideoPlacementGroupTransform.GetBounds(originals);
        var target = bounds with { X = -100, Y = -50, Width = bounds.Width * 2, Height = bounds.Height * 3 };
        var result = VideoPlacementGroupTransform.Apply(originals, bounds, target, true);
        for (var i = 0; i < count; i++)
        {
            Assert.Equal(-100 + (originals[i].X - bounds.X) * 2, result[i].X);
            Assert.Equal(-50 + (originals[i].Y - bounds.Y) * 3, result[i].Y);
            Assert.Equal(originals[i].Width * 2, result[i].Width);
            Assert.Equal(originals[i].Height * 3, result[i].Height);
            Assert.Equal(originals[i].PreserveAspect, result[i].PreserveAspect);
            Assert.True(result[i].Stretch);
        }
        Assert.Equal(result.ToArray(), VideoPlacementGroupTransform.Apply(originals, bounds, target, true).ToArray());
    }

    // 이동은 개별 늘이기 옵션과 크기를 보존하고 공유 배치를 한 번만 변환합니다.
    [Fact]
    public void MovePreservesStretchAndDeduplicatesSharedPlacement()
    {
        var first = new VideoPlacement(Guid.NewGuid(), -20, 10, 40, 30, false, false);
        var second = new VideoPlacement(Guid.NewGuid(), 60, -10, 20, 50);
        var originals = new[] { first, second, first };
        var bounds = VideoPlacementGroupTransform.GetBounds(originals);
        var result = VideoPlacementGroupTransform.Apply(originals, bounds, bounds with { X = bounds.X + 10, Y = bounds.Y - 7 }, false);
        Assert.Equal(2, result.Count);
        Assert.Equal(first with { X = -10, Y = 3 }, result[0]);
        Assert.Equal(second with { X = 70, Y = -17 }, result[1]);
    }

    // 가장 작은 자식이 1픽셀이 되면 그룹 전체가 같은 배율에서 멈춥니다.
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void MinimumChildSizeKeepsWholeGroupScale(bool centered)
    {
        var originals = new[] { new VideoPlacement(Guid.NewGuid(), 0, 0, 2, 4), new VideoPlacement(Guid.NewGuid(), 40, 20, 100, 60) };
        var bounds = VideoPlacementGroupTransform.GetBounds(originals);
        var raw = VideoPlacementResize.Transform(bounds, 0, 1000, 1000, false, centered);
        var target = VideoPlacementGroupTransform.ConstrainBounds(originals, bounds, raw, 0, false, centered);
        var result = VideoPlacementGroupTransform.Apply(originals, bounds, target, true);
        Assert.Equal(1, result[0].Width);
        Assert.Equal(2, result[0].Height);
        Assert.Equal(50, result[1].Width);
        Assert.Equal(centered ? bounds.X + bounds.Width / 2 : bounds.X + bounds.Width,
            centered ? target.X + target.Width / 2 : target.X + target.Width);
    }

    // 그룹 스냅은 선택 안의 다른 배치를 대상으로 삼지 않습니다.
    [Fact]
    public void SnappingExcludesEverySelectedPlacement()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.Zero, 100, 100, 0, 0);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.Zero, 50, 50, 200, 200);
        var originals = editor.Project.Placements.ToArray();
        var bounds = VideoPlacementGroupTransform.GetBounds(originals);
        var session = new VideoPlacementSnapSession(editor.Project, bounds.Id, originals.Select(p => p.Id).ToHashSet(), TimeSpan.Zero);
        var raw = bounds with { X = 203, Y = 203 };
        var result = session.Snap(raw, 1);
        Assert.Equal(raw, result.Placement);
        Assert.Null(result.VerticalGuide);
        Assert.Null(result.HorizontalGuide);
    }
}
