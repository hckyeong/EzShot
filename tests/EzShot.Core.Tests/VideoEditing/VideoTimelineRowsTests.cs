using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class VideoTimelineRowsTests
{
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
