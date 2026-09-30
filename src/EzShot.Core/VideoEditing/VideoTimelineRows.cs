namespace EzShot.Core.VideoEditing;

public sealed class VideoTimelineRows
{
    private readonly double[] _tops;
    public int Count => _tops.Length - 1;
    public double Height => _tops[^1];

    // 화면 위쪽 순서로 접힘 상태를 받아 모든 입력과 표시가 공유할 누적 높이를 만듭니다.
    public VideoTimelineRows(IEnumerable<bool> expanded)
    {
        var tops = new List<double> { 0 };
        foreach (var value in expanded) tops.Add(tops[^1] + (value ? 132 : 84));
        _tops = tops.ToArray();
    }

    // 마지막 경계까지 포함한 행 시작 좌표를 반환합니다.
    public double Top(int row) => _tops[Math.Clamp(row, 0, Count)];
    // 지정 행의 영상·오디오·간격을 합한 높이를 반환합니다.
    public double RowHeight(int row) => Top(row + 1) - Top(row);
    // 경계에서는 아래 행을 선택하고 범위 밖은 선택하지 않습니다.
    public int Hit(double y)
    {
        if (y < 0 || y >= Height) return -1;
        var found = Array.BinarySearch(_tops, y);
        return found >= 0 ? found : ~found - 1;
    }
    // 포인터와 가장 가까운 삽입 경계를 반환합니다.
    public int NearestBoundary(double y)
    {
        var row = Hit(y);
        if (row < 0) return y < 0 ? 0 : Count;
        return y - Top(row) <= Top(row + 1) - y ? row : row + 1;
    }
}
