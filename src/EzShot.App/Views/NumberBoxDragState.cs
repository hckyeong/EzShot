namespace EzShot.App.Views;

// 입력 좌표와 수치 범위만으로 드래그 방향·단계·경계를 계산합니다.
internal sealed class NumberBoxDragState
{
    internal const double PixelsPerStep = 6;
    private double _x, _y, _baseValue, _minimum, _maximum, _step;
    private bool _active, _horizontal;
    internal bool IsDragging { get; private set; }
    internal double InitialValue { get; private set; }

    // 유효한 숫자와 입력 시작점을 보관하고 이전 제스처를 초기화합니다.
    internal bool Begin(double value, double minimum, double maximum, double step, double x, double y)
    {
        Reset();
        if (!double.IsFinite(value) || !double.IsFinite(minimum) || !double.IsFinite(maximum)
            || minimum > maximum || value < minimum || value > maximum
            || !double.IsFinite(step) || step <= 0 || !double.IsFinite(x) || !double.IsFinite(y)) return false;
        InitialValue = _baseValue = value;
        _minimum = minimum;
        _maximum = maximum;
        _step = step;
        _x = x;
        _y = y;
        return _active = true;
    }

    // 처음 크게 움직인 축을 고정하고 기존 증감 단위와 최소·최대값을 적용합니다.
    internal bool TryMove(double x, double y, out double value)
    {
        value = _baseValue;
        if (!_active || !double.IsFinite(x) || !double.IsFinite(y)) return false;
        var dx = x - _x;
        var dy = _y - y;
        if (!IsDragging)
        {
            if (Math.Max(Math.Abs(dx), Math.Abs(dy)) < PixelsPerStep) return false;
            _horizontal = Math.Abs(dx) >= Math.Abs(dy);
            IsDragging = true;
        }
        var steps = Math.Truncate((_horizontal ? dx : dy) / PixelsPerStep);
        var candidate = _baseValue + steps * _step;
        value = Math.Clamp(candidate, _minimum, _maximum);
        if (candidate != value)
        {
            _baseValue = value;
            _x = x;
            _y = y;
        }
        return true;
    }

    // 클릭·놓기·취소 이후에는 다음 이동이 이전 제스처를 이어 가지 않게 합니다.
    internal void Reset()
    {
        _active = IsDragging = false;
    }
}
