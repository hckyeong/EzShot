using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativeSpatialGeometryTests
{
    // 소수 좌표·원본 자르기·여덟 손잡이에서 기존 좌표와 예외 계약을 대조합니다.
    [Fact]
    public void CropAndContentBoundsMatchPreviousGeometry()
    {
        var random = new Random(12012026);
        for (var i = 0; i < 200; i++)
        {
            var crop = i % 3 == 0 ? null : new VideoSourceCrop(random.NextDouble() * .3, random.NextDouble() * .3,
                .7 + random.NextDouble() * .3, .7 + random.NextDouble() * .3);
            var original = new VideoPlacement(Guid.NewGuid(), random.NextDouble() * 4000 - 2000,
                random.NextDouble() * 4000 - 2000, 2 + random.NextDouble() * 4000, 2 + random.NextDouble() * 4000,
                i % 2 == 0, i % 3 == 0, crop);
            Compare(() => ReferencePlacementCrop.GetFullBounds(original), () => VideoPlacementCrop.GetFullBounds(original));
            Compare(() => ReferenceSpatialGeometry.GetContentBounds(original, 3840, 2160),
                () => VideoTimelineLayout.GetContentBounds(original, 3840, 2160));
            var dx = random.NextDouble() * 6000 - 3000;
            var dy = random.NextDouble() * 6000 - 3000;
            Compare(() => ReferencePlacementCrop.Transform(original, i % 8, dx, dy, i % 2 == 0),
                () => VideoPlacementCrop.Transform(original, i % 8, dx, dy, i % 2 == 0));
        }
        foreach (var width in new[] { 0d, 1e-12, double.NaN, double.PositiveInfinity, double.MaxValue })
        {
            var original = new VideoPlacement(Guid.NewGuid(), 0, 0, width, 100, Crop: new(.1, .2, .9, .8));
            Compare(() => ReferencePlacementCrop.GetFullBounds(original), () => VideoPlacementCrop.GetFullBounds(original));
        }
    }

    // 사용 중인 배치만 합치되 참조되지 않은 잘못된 배치도 기존과 같이 거부합니다.
    [Fact]
    public void CanvasUnionFallbackAndValidationMatchPreviousGeometry()
    {
        var placements = new[]
        {
            new VideoPlacement(Guid.NewGuid(), -10.0000000001, -20.25, 100.0000000001, 70.2, Crop: new(.1, .2, .9, .95)),
            new VideoPlacement(Guid.NewGuid(), 91.0000000001, 30.75, 84.2, 100.25),
            new VideoPlacement(Guid.NewGuid(), -9000, -9000, 20000, 20000)
        };
        var clips = placements.Take(2).Select(p => new VideoTimelineClip(Guid.NewGuid(), Guid.NewGuid(), TimeSpan.Zero,
            TimeSpan.FromSeconds(1), PlacementId: p.Id)).ToArray();
        // 구형 스냅샷 형식은 생성 시 자동 계산을 하지 않아 검증 자체의 예외를 대조할 수 있습니다.
        VideoTimelineProject Project(IReadOnlyList<VideoPlacement> items, IReadOnlyList<VideoTimelineClip> sources) =>
            new(Guid.NewGuid(), 1, new(100, 80), sources, TimeSpan.Zero, 80, placements: items,
                retainedCanvasBounds: new(-10, -20, 200, 300));
        Compare(() => ReferenceSpatialGeometry.GetCanvasBounds(Project(placements, clips)),
            () => VideoTimelineLayout.GetCanvasBounds(Project(placements, clips)));
        Compare(() => ReferenceSpatialGeometry.GetCanvasBounds(Project([], clips)),
            () => VideoTimelineLayout.GetCanvasBounds(Project([], clips)));
        Compare(() => ReferenceSpatialGeometry.GetCanvasBounds(Project(placements, [])),
            () => VideoTimelineLayout.GetCanvasBounds(Project(placements, [])));
        foreach (var invalid in new[] { placements[2] with { Width = double.NaN }, placements[2] with { Crop = new(.5, 0, .5, 1) },
            placements[2] with { Width = -1 }, placements[2] with { X = double.MaxValue, Width = double.MaxValue } })
        {
            var items = new[] { placements[0], placements[1], invalid };
            Compare(() => ReferenceSpatialGeometry.GetCanvasBounds(Project(items, clips)),
                () => VideoTimelineLayout.GetCanvasBounds(Project(items, clips)));
        }
    }

    // 수동 해상도 반올림의 절반 경계와 입력 한계를 독립 기준값으로 확인합니다.
    [Theory]
    [InlineData(2, 2)] [InlineData(2.999999, 2)] [InlineData(3, 4)]
    [InlineData(1919, 1920)] [InlineData(8191, 8192)] [InlineData(8192, 8192)]
    public void ManualResolutionKeepsRoundingBoundaries(double input, int expected) =>
        Assert.Equal(expected, VideoCanvasResolution.EvenPixels(input));

    // 허용한 결과뿐 아니라 기존의 실패 유형까지 같은 입력에서 비교합니다.
    private static void Compare<T>(Func<T> reference, Func<T> native)
    {
        T? expected = default, actual = default;
        var before = Record.Exception(() => expected = reference());
        var after = Record.Exception(() => actual = native());
        Assert.Equal(before?.GetType(), after?.GetType());
        if (before is null) Assert.Equal(expected, actual);
    }
}
