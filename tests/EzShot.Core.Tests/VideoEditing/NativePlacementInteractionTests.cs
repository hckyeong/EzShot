using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativePlacementInteractionTests
{
    // 몸통 이동의 축 선택·동률과 개별 자르기·늘이기 옵션 보존을 확인합니다.
    [Theory]
    [InlineData(20, 10, true, 20, 0)] [InlineData(-10, -20, true, 0, -20)]
    [InlineData(-20, 20, true, -20, 0)] [InlineData(20, 10, false, 20, 10)]
    public void BodyMoveKeepsAxisLockAndMetadata(double dx, double dy, bool shift, double x, double y)
    {
        var original = new VideoPlacement(Guid.NewGuid(), -100.25, 30.5, 300, 200, false, false, new(.2, .1, .8, .9));
        Assert.Equal(original with { X = original.X + x, Y = original.Y + y }, VideoPlacementResize.Move(original, dx, dy, shift));
    }

    // 중복 배치와 모든 손잡이의 변형·최소 크기 결과가 이전 계산과 일치하는지 비교합니다.
    [Fact]
    public void GroupTransformMatchesPreviousImplementation()
    {
        var random = new Random(31420);
        for (var i = 0; i < 100; i++)
        {
            var placements = Enumerable.Range(0, i % 8 + 1).Select(n => new VideoPlacement(Guid.NewGuid(),
                random.NextDouble() * 1000 - 500, random.NextDouble() * 1000 - 500,
                random.NextDouble() * 500 + 1, random.NextDouble() * 500 + 1, n % 2 == 0, n % 3 == 0,
                n % 2 == 0 ? new(.1, .2, .9, 1) : null)).ToList();
            placements.Add(placements[0] with { X = placements[0].X + 10 });
            var original = ReferencePlacementGroupTransform.GetBounds(placements, i % 2 == 0);
            Assert.Equal(original, VideoPlacementGroupTransform.GetBounds(placements, i % 2 == 0));
            var raw = ManagedPlacementResizeReference.Transform(original, i % 8,
                random.NextDouble() * 2000 - 1000, random.NextDouble() * 2000 - 1000, i % 3 == 0, i % 5 == 0);
            var expected = ReferencePlacementGroupTransform.ConstrainBounds(placements, original, raw, i % 8, i % 3 == 0, i % 5 == 0);
            var actual = VideoPlacementGroupTransform.ConstrainBounds(placements, original, raw, i % 8, i % 3 == 0, i % 5 == 0);
            Assert.Equal(expected, actual);
            Assert.Equal(ReferencePlacementGroupTransform.Apply(placements, original, expected, true),
                VideoPlacementGroupTransform.Apply(placements, original, actual, true));
            var moved = original with { X = original.X + 12.5, Y = original.Y - 9.25 };
            Assert.Equal(ReferencePlacementGroupTransform.Apply(placements, original, moved, false),
                VideoPlacementGroupTransform.Apply(placements, original, moved, false));
        }
    }

    // 열거형 최소·최대의 비정상 값 취급을 원래 공개 계산과 동일하게 유지합니다.
    [Fact]
    public void GroupBoundsRetainNonFiniteAggregationBehavior()
    {
        foreach (var value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -0d })
        {
            var placements = new[] { new VideoPlacement(Guid.NewGuid(), value, 10, 40, 30), new VideoPlacement(Guid.NewGuid(), 10, value, 5, 7) };
            Assert.Equal(ReferencePlacementGroupTransform.GetBounds(placements), VideoPlacementGroupTransform.GetBounds(placements));
        }
    }

    // 연속 입력의 붙음·유지·해제·축 제한과 안내선 좌표를 같은 장면에서 비교합니다.
    [Theory]
    [InlineData(.25)] [InlineData(1)] [InlineData(8)]
    public void MoveAndResizeSequencesMatchPreviousSnapping(double zoom)
    {
        var (project, selected) = Scene();
        var excluded = new HashSet<Guid> { selected.Id, project.Placements[1].Id };
        var reference = new ReferencePlacementSnapSession(project, selected.Id, excluded, TimeSpan.FromSeconds(1));
        using var native = new VideoPlacementSnapSession(project, selected.Id, excluded, TimeSpan.FromSeconds(1));
        var random = new Random(718);
        for (var i = 0; i < 120; i++)
        {
            var offset = new[] { -11d, -6, -3, 0, 5, 9, 10, 11 }[i % 8] / zoom;
            var placement = selected with { X = 100 + offset, Y = 100 + offset / 2 };
            Assert.Equal(reference.Snap(placement, zoom, i % 7 != 0, i % 11 != 0, i % 13 == 0),
                native.Snap(placement, zoom, i % 7 != 0, i % 11 != 0, i % 13 == 0));
            var original = selected with { PreserveAspect = i % 2 == 0, Stretch = false };
            var handle = i % 8;
            var shift = i % 3 == 0;
            var centered = i % 5 == 0;
            var raw = ManagedPlacementResizeReference.Transform(original, handle,
                random.NextDouble() * 500 - 250, random.NextDouble() * 500 - 250, shift, centered)
                with { PreserveAspect = !original.PreserveAspect, Stretch = false };
            Assert.Equal(reference.SnapResize(original, raw, handle, zoom, shift, centered, i % 13 == 0),
                native.SnapResize(original, raw, handle, zoom, shift, centered, i % 13 == 0));
        }
    }

    // 종료된 세션은 다시 호출되지 않으며 반복 해제는 안전하게 처리합니다.
    [Fact]
    public void SnapSessionReleasesAndRejectsFurtherCalls()
    {
        var (project, selected) = Scene();
        var native = new VideoPlacementSnapSession(project, selected.Id, TimeSpan.Zero);
        native.Dispose(); native.Dispose();
        Assert.Throws<ObjectDisposedException>(() => native.Snap(selected, 1));
    }

    // 활성·비활성·복수 선택 제외를 함께 비교할 고정 장면을 생성합니다.
    private static (VideoTimelineProject Project, VideoPlacement Selected) Scene()
    {
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.Zero, 200, 100, 100, 100);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.Zero, 100, 80, -100.25, 260.5);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), 40, 40, 250, 260);
        editor.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(5), TimeSpan.Zero, 80, 40, 600, 500);
        return (editor.Project, editor.Project.Placements[^1]);
    }
}
