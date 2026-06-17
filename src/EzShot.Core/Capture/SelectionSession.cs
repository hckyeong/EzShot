namespace EzShot.Core.Capture;

public sealed class SelectionSession
{
    private int _startX;
    private int _startY;
    private bool _isDragging;

    public ScreenRect CurrentRect { get; private set; }

    public void Begin(int x, int y)
    {
        _startX = x;
        _startY = y;
        _isDragging = true;
        CurrentRect = new ScreenRect(x, y, 0, 0);
    }

    public void Update(int x, int y)
    {
        if (!_isDragging)
        {
            return;
        }

        CurrentRect = ScreenRect.FromPoints(_startX, _startY, x, y);
    }

    public ScreenRect? Complete(int minimumPixels)
    {
        if (!_isDragging)
        {
            return null;
        }

        _isDragging = false;
        return CurrentRect.IsTooSmall(minimumPixels) ? null : CurrentRect;
    }

    public void Cancel()
    {
        _isDragging = false;
        CurrentRect = default;
    }
}
