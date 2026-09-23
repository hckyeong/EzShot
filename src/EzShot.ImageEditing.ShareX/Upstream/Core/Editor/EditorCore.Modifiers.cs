using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace ShareX.ImageEditor.Core.Editor;

public partial class EditorCore
{
    private bool _hostShift, _hostAlt;

    // 드래그 중 보조키를 저장하고 위치 보정에 사용합니다.
    public void SetHostModifiers(bool shift, bool alt) { _hostShift = shift; _hostAlt = alt; }

    // 시작점을 기준으로 각도를 45도 단위로 제한합니다.
    private static SKPoint SnapDirection(SKPoint delta)
    {
        double length = Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y);
        double angle = Math.Round(Math.Atan2(delta.Y, delta.X) / (Math.PI / 4)) * Math.PI / 4;
        return new SKPoint((float)(length * Math.Cos(angle)), (float)(length * Math.Sin(angle)));
    }

    // 대칭과 비율을 유지한 채 양 끝이 캔버스 안에 있도록 이동량을 줄입니다.
    private SKPoint FitDelta(SKPoint anchor, SKPoint delta, bool centered)
    {
        float scale = 1;
        if (delta.X != 0) scale = Math.Min(scale, (centered ? Math.Min(anchor.X, CanvasSize.Width - anchor.X) : delta.X > 0 ? CanvasSize.Width - anchor.X : anchor.X) / Math.Abs(delta.X));
        if (delta.Y != 0) scale = Math.Min(scale, (centered ? Math.Min(anchor.Y, CanvasSize.Height - anchor.Y) : delta.Y > 0 ? CanvasSize.Height - anchor.Y : anchor.Y) / Math.Abs(delta.Y));
        return new SKPoint(delta.X * Math.Max(0, scale), delta.Y * Math.Max(0, scale));
    }

    // 생성·이동·손잡이 조작에 시작 상태 기준의 보조키 제한을 적용합니다.
    public void OnHostPointerMoved(SKPoint point)
    {
        if (_isDrawing && _currentAnnotation is RectangleAnnotation and not SmartEraserAnnotation or EllipseAnnotation or LineAnnotation or ArrowAnnotation)
        {
            var delta = point - _startPoint;
            bool line = _currentAnnotation is LineAnnotation or ArrowAnnotation;
            if (_hostShift)
                delta = line ? SnapDirection(delta) : new SKPoint((delta.X < 0 ? -1 : 1) * Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y)), (delta.Y < 0 ? -1 : 1) * Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y)));
            delta = FitDelta(_startPoint, delta, _hostAlt);
            _currentAnnotation.StartPoint = _hostAlt ? _startPoint - delta : _startPoint;
            _currentAnnotation.EndPoint = _startPoint + delta;
            UpdateAnnotationState(_currentAnnotation);
            MarkContentChanged();
            InvalidateRequested?.Invoke();
            return;
        }
        if (_isDragging && _hostShift)
        {
            var delta = point - _startPoint;
            point = _startPoint + (Math.Abs(delta.X) >= Math.Abs(delta.Y) ? new SKPoint(delta.X, 0) : new SKPoint(0, delta.Y));
        }
        if (_isResizing && _selectedAnnotation != null && (_hostShift || _hostAlt || _activeHandle is HandleType.Start or HandleType.End))
        {
            if (_activeHandle == HandleType.Rotate)
            {
                float angle = (float)(Math.Atan2(point.X - _rotationCenter.X, _rotationCenter.Y - point.Y) * 180 / Math.PI);
                _selectedAnnotation.RotationAngle = _hostShift ? MathF.Round(angle / 15) * 15 : angle;
            }
            else if (_activeHandle is HandleType.Start or HandleType.End)
            {
                var original = _hostInteractionBefore?.FirstOrDefault(a => a.Id == _selectedAnnotation.Id);
                if (original == null) return;
                bool start = _activeHandle == HandleType.Start;
                var anchor = _hostAlt ? new SKPoint(original.GetBounds().MidX, original.GetBounds().MidY) : start ? original.EndPoint : original.StartPoint;
                var delta = point - anchor;
                if (_hostShift) delta = SnapDirection(delta);
                delta = FitDelta(anchor, delta, _hostAlt);
                _selectedAnnotation.StartPoint = start ? anchor + delta : _hostAlt ? anchor - delta : anchor;
                _selectedAnnotation.EndPoint = start ? _hostAlt ? anchor - delta : anchor : anchor + delta;
            }
            else
            {
                bool left = _activeHandle is HandleType.TopLeft or HandleType.MiddleLeft or HandleType.BottomLeft;
                bool right = _activeHandle is HandleType.TopRight or HandleType.MiddleRight or HandleType.BottomRight;
                bool top = _activeHandle is HandleType.TopLeft or HandleType.TopMiddle or HandleType.TopRight;
                bool bottom = _activeHandle is HandleType.BottomLeft or HandleType.BottomMiddle or HandleType.BottomRight;
                var anchor = new SKPoint(_hostAlt || !(left || right) ? _initialBounds.MidX : left ? _initialBounds.Right : _initialBounds.Left, _hostAlt || !(top || bottom) ? _initialBounds.MidY : top ? _initialBounds.Bottom : _initialBounds.Top);
                float width = left || right ? Math.Abs(point.X - anchor.X) * (_hostAlt ? 2 : 1) : _initialBounds.Width;
                float height = top || bottom ? Math.Abs(point.Y - anchor.Y) * (_hostAlt ? 2 : 1) : _initialBounds.Height;
                if (_hostShift && _initialBounds.Width > 0 && _initialBounds.Height > 0)
                {
                    float factor = left || right ? width / _initialBounds.Width : height / _initialBounds.Height;
                    if ((left || right) && (top || bottom)) factor = Math.Max(factor, height / _initialBounds.Height);
                    width = _initialBounds.Width * factor; height = _initialBounds.Height * factor;
                }
                float limitX = _hostAlt || !(left || right) ? 2 * Math.Min(anchor.X, CanvasSize.Width - anchor.X) : point.X < anchor.X ? anchor.X : CanvasSize.Width - anchor.X;
                float limitY = _hostAlt || !(top || bottom) ? 2 * Math.Min(anchor.Y, CanvasSize.Height - anchor.Y) : point.Y < anchor.Y ? anchor.Y : CanvasSize.Height - anchor.Y;
                float fit = Math.Max(0, Math.Min(1, Math.Min(width > 0 ? limitX / width : 1, height > 0 ? limitY / height : 1)));
                width *= fit; height *= fit;
                float x = _hostAlt || !(left || right) ? anchor.X - width / 2 : point.X < anchor.X ? anchor.X - width : anchor.X;
                float y = _hostAlt || !(top || bottom) ? anchor.Y - height / 2 : point.Y < anchor.Y ? anchor.Y - height : anchor.Y;
                _selectedAnnotation.StartPoint = new SKPoint(x, y);
                _selectedAnnotation.EndPoint = new SKPoint(x + width, y + height);
            }
            UpdateAnnotationState(_selectedAnnotation);
            MarkContentChanged();
            InvalidateRequested?.Invoke();
            return;
        }
        OnPointerMoved(point);
    }
}
