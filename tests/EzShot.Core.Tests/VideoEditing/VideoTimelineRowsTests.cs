using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoTimelineRowsTests
{
    // 축소된 효과와 영상의 서로 다른 높이를 혼합 행 클릭·삽입에서 동일하게 사용합니다.
    [Fact]
    public void MixedLayerDescriptorsPreserveOrderAndBoundaries()
    {
        var a = new VideoTimelineTrack(Guid.NewGuid(), "아래 영상");
        var b = new VideoTimelineTrack(Guid.NewGuid(), "위 영상");
        var x = new VideoEffectTrack(Guid.NewGuid(), "중간 효과");
        var y = new VideoEffectTrack(Guid.NewGuid(), "위 효과");
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(), [], TimeSpan.Zero, 80,
            tracks: [a, b], effectTracks: [x, y], layerOrder: [a.Id, x.Id, b.Id, y.Id]);
        var rows = new VideoTimelineRows(project, new HashSet<Guid> { b.Id });
        Assert.Equal(new[] { y.Id, b.Id, x.Id, a.Id }, rows.Items.Select(row => row.TrackId));
        Assert.Equal(new[] { 28d, 132, 28, 84 }, rows.Items.Select(row => row.Height));
        Assert.Equal(272, rows.Height);
        for (var row = 0; row < rows.Count; row++)
        {
            Assert.Equal(row, rows.Hit(rows.Top(row)));
            Assert.Equal(row, rows.Hit(rows.Top(row + 1) - .001));
            Assert.Equal(4 - row, rows.LayerBoundary(row));
            Assert.Equal(row + 1, rows.NearestBoundary(rows.Top(row + 1) - 1));
        }
        Assert.Equal(0, rows.LayerBoundary(4));
        Assert.Equal(1, rows.FindTrack(b.Id));
        Assert.Equal(-1, rows.Hit(rows.Height));
        var folded = new VideoTimelineRows(project, new HashSet<Guid> { b.Id }, true);
        Assert.Equal(3, folded.Count);
        Assert.Equal(VideoTimelineRowKind.EffectSummary, folded.Items[0].Kind);
        Assert.Equal(new[] { b.Id, a.Id }, folded.Items.Skip(1).Select(row => row.TrackId));
        Assert.Equal(244, folded.Height);
        Assert.Equal(new[] { a.Id, x.Id, b.Id, y.Id }, project.LayerOrder);
    }

    // 28 DIP 효과 행과 영상 간격을 모든 클릭·삽입 좌표에 동일하게 반영합니다.
    [Fact]
    public void EffectsAndVideosUseSeparateHitAreasWithSharedCoordinates()
    {
        var rows = new VideoTimelineRows([false, true], 3);
        Assert.Equal(84, rows.EffectHeight);
        Assert.Equal(92, rows.Top(0));
        Assert.Equal(308, rows.Height);
        for (var row = 0; row < 3; row++)
        {
            Assert.Equal(row * 28, rows.EffectTop(row));
            Assert.Equal(row, rows.EffectHit(row * 28 + 4));
            Assert.Equal(-1, rows.Hit(row * 28 + 4));
            Assert.Equal(row, rows.EffectNearestBoundary(row * 28 + 3));
            Assert.Equal(row + 1, rows.EffectNearestBoundary(row * 28 + 25));
        }
        Assert.Equal(-1, rows.EffectHit(84));
        Assert.Equal(-1, rows.Hit(88));
        Assert.Equal(0, rows.Hit(92));
        Assert.Equal(1, rows.Hit(176));
        Assert.Equal(0, rows.NearestBoundary(84));
        Assert.Equal(2, rows.NearestBoundary(308));
    }

    // 기존 묶음 API에서 효과 접기와 축소 높이가 영상 좌표와 호환되는지 확인합니다.
    [Fact]
    public void CollapsedEffectsRestoreOriginalVideoCoordinates()
    {
        var rows = new VideoTimelineRows([false, true], 3, true);
        Assert.Equal(0, rows.EffectCount);
        Assert.Equal(0, rows.Top(0));
        Assert.Equal(216, rows.Height);
        Assert.Equal(-1, rows.EffectHit(4));
        Assert.Equal(0, rows.Hit(4));
        var effectsOnly = new VideoTimelineRows([], 2);
        Assert.Equal(64, effectsOnly.Height);
        Assert.Equal(-1, effectsOnly.Hit(4));
    }

    // 접힘과 펼침이 섞인 스무 행에서 그리기·클릭·삽입 경계가 같은 누적 높이를 사용합니다.
    [Fact]
    public void MixedRowsShareHitAndInsertionCoordinates()
    {
        var expanded = Enumerable.Range(0, 20).Select(index => index % 3 == 0).ToArray();
        var rows = new VideoTimelineRows(expanded);
        double top = 0;
        for (var i = 0; i < 20; i++)
        {
            var height = expanded[i] ? 132 : 84;
            Assert.Equal(top, rows.Top(i));
            Assert.Equal(height, rows.RowHeight(i));
            Assert.Equal(i, rows.Hit(top));
            Assert.Equal(i, rows.Hit(top + height - .001));
            Assert.Equal(i, rows.NearestBoundary(top + 3));
            Assert.Equal(i + 1, rows.NearestBoundary(top + height - 3));
            top += height;
        }
        Assert.Equal(top, rows.Height);
        Assert.Equal(-1, rows.Hit(top));
        Assert.Equal(-1, rows.Hit(-1));
    }

    // 초기 접힘 높이는 84 DIP이며 음소거는 행 상태에 영향을 주지 않습니다.
    [Fact]
    public void DefaultRowsAreCompactAndStable()
    {
        var rows = new VideoTimelineRows([false, false]);
        Assert.Equal(168, rows.Height);
        Assert.Equal(84, rows.Top(1));
        Assert.Equal(2, rows.NearestBoundary(1000));
    }
}
