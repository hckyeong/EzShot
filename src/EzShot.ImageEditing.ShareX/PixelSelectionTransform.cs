using SkiaSharp;

namespace EzShot.ImageEditing.ShareX;

public enum PixelTransformHandle { None, Move, TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left, Rotate }

// 합성 픽셀을 한 번 분리하고 확정 전까지 원본 문서를 바꾸지 않는 자유 변형 작업입니다.
public sealed class PixelSelectionTransform : IDisposable
{
    internal ShareXEditorSession Owner { get; }
    internal long SourceVersion { get; }
    public SKBitmap Background { get; }
    public SKBitmap Pixels { get; }
    public SKRect Bounds { get; private set; }
    public float Rotation { get; private set; }
    public bool IsDragging => _handle != PixelTransformHandle.None;
    public bool IsChanged => Bounds != _originalBounds || Rotation != 0;
    private readonly SKRect _originalBounds;
    private SKRect _dragBounds;
    private SKPoint _dragStart;
    private float _dragRotation;
    private PixelTransformHandle _handle;
    private bool _disposed;

    // 선택 경로 안 픽셀과 구멍이 난 배경을 소유하며 정수 경계로 원래 픽셀을 보존합니다.
    internal PixelSelectionTransform(ShareXEditorSession owner, long version, SKBitmap composite, IReadOnlyList<SKPoint> points)
    {
        Owner = owner;
        SourceVersion = version;
        using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
        path.AddPoly(points.ToArray(), true);
        var clipped = SKRect.Intersect(path.Bounds, new SKRect(0, 0, composite.Width, composite.Height));
        if (clipped.Width < 1 || clipped.Height < 1) throw new ArgumentException("픽셀이 포함된 영역을 선택하세요.");
        Bounds = _originalBounds = new SKRect(MathF.Floor(clipped.Left), MathF.Floor(clipped.Top), MathF.Ceiling(clipped.Right), MathF.Ceiling(clipped.Bottom));
        ShareXEditorSession.ValidateCompositionAllocation(8L * composite.Width * composite.Height + 8L * (int)Bounds.Width * (int)Bounds.Height);
        var pixels = new SKBitmap((int)Bounds.Width, (int)Bounds.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            if (pixels.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException("선택 픽셀을 할당할 수 없습니다.");
            using (var canvas = new SKCanvas(pixels))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.Translate(-Bounds.Left, -Bounds.Top);
                canvas.ClipPath(path, SKClipOperation.Intersect, false);
                canvas.DrawBitmap(composite, 0, 0);
            }
            var bytes = pixels.GetPixelSpan();
            bool containsPixels = false;
            for (int i = 3; i < bytes.Length; i += 4)
                if (bytes[i] != 0) { containsPixels = true; break; }
            if (!containsPixels) throw new ArgumentException("선택 영역에 이동할 픽셀이 없습니다.");
            using (var canvas = new SKCanvas(composite))
            using (var clear = new SKPaint { BlendMode = SKBlendMode.Clear, IsAntialias = false })
                canvas.DrawPath(path, clear);
            Pixels = pixels;
            Background = composite;
        }
        catch { pixels.Dispose(); throw; }
    }

    // 선택 사각형의 로컬 좌표를 회전된 이미지 좌표로 바꿉니다.
    private static SKPoint RotatePoint(SKPoint point, SKPoint center, float angle)
    {
        double radians = angle * Math.PI / 180;
        var delta = point - center;
        return center + new SKPoint((float)(delta.X * Math.Cos(radians) - delta.Y * Math.Sin(radians)),
            (float)(delta.X * Math.Sin(radians) + delta.Y * Math.Cos(radians)));
    }

    // 회전된 모서리·변 중앙과 화면상 일정 거리의 회전 손잡이를 반환합니다.
    public IReadOnlyList<(PixelTransformHandle Handle, SKPoint Point)> GetHandles(double zoom)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!double.IsFinite(zoom) || zoom <= 0) throw new ArgumentOutOfRangeException(nameof(zoom));
        var b = Bounds;
        var center = new SKPoint(b.MidX, b.MidY);
        var points = new[] { new SKPoint(b.Left,b.Top), new SKPoint(b.MidX,b.Top), new SKPoint(b.Right,b.Top),
            new SKPoint(b.Right,b.MidY), new SKPoint(b.Right,b.Bottom), new SKPoint(b.MidX,b.Bottom),
            new SKPoint(b.Left,b.Bottom), new SKPoint(b.Left,b.MidY), new SKPoint(b.MidX,b.Top-(float)(24/zoom)) };
        return points.Select((point, index) => ((PixelTransformHandle)(index + 2), RotatePoint(point, center, Rotation))).ToArray();
    }

    // 손잡이·본문·테두리 바깥 회전 영역 순으로 화면 배율을 고려해 판정합니다.
    public PixelTransformHandle HitTest(SKPoint point, double zoom)
    {
        foreach (var handle in GetHandles(zoom))
            if ((handle.Point - point).Length <= 8 / zoom) return handle.Handle;
        var local = RotatePoint(point, new SKPoint(Bounds.MidX, Bounds.MidY), -Rotation);
        if (Bounds.Contains(local)) return PixelTransformHandle.Move;
        var outer = Bounds;
        outer.Inflate((float)(20 / zoom), (float)(20 / zoom));
        return outer.Contains(local) ? PixelTransformHandle.Rotate : PixelTransformHandle.None;
    }

    // 하나의 드래그 시작 기하를 보관하여 누적 오차 없이 변형합니다.
    public bool BeginDrag(SKPoint point, double zoom)
    {
        _handle = HitTest(point, zoom);
        _dragStart = point; _dragBounds = Bounds; _dragRotation = Rotation;
        return IsDragging;
    }

    // 모서리는 기본 비율 유지, Shift는 비율 해제·축 이동·15도 회전, Alt는 중앙 크기 조절에 적용합니다.
    public void UpdateDrag(SKPoint point, bool shift, bool alt)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsDragging || !float.IsFinite(point.X) || !float.IsFinite(point.Y)) return;
        var center = new SKPoint(_dragBounds.MidX, _dragBounds.MidY);
        if (_handle == PixelTransformHandle.Move)
        {
            var delta = point - _dragStart;
            if (shift) delta = Math.Abs(delta.X) >= Math.Abs(delta.Y) ? new SKPoint(delta.X, 0) : new SKPoint(0, delta.Y);
            var moved = _dragBounds;
            moved.Offset(delta); SetGeometry(moved, _dragRotation);
            return;
        }
        if (_handle == PixelTransformHandle.Rotate)
        {
            float delta = (float)((Math.Atan2(point.Y-center.Y, point.X-center.X) - Math.Atan2(_dragStart.Y-center.Y, _dragStart.X-center.X)) * 180 / Math.PI);
            float angle = _dragRotation + delta;
            SetGeometry(_dragBounds, shift ? MathF.Round(angle / 15) * 15 : angle);
            return;
        }
        bool left = _handle is PixelTransformHandle.TopLeft or PixelTransformHandle.Left or PixelTransformHandle.BottomLeft;
        bool right = _handle is PixelTransformHandle.TopRight or PixelTransformHandle.Right or PixelTransformHandle.BottomRight;
        bool top = _handle is PixelTransformHandle.TopLeft or PixelTransformHandle.Top or PixelTransformHandle.TopRight;
        bool bottom = _handle is PixelTransformHandle.BottomLeft or PixelTransformHandle.Bottom or PixelTransformHandle.BottomRight;
        var local = RotatePoint(point, center, -_dragRotation);
        var anchor = new SKPoint(alt || !(left || right) ? center.X : left ? _dragBounds.Right : _dragBounds.Left,
            alt || !(top || bottom) ? center.Y : top ? _dragBounds.Bottom : _dragBounds.Top);
        float width = left || right ? Math.Max(1, (left ? anchor.X-local.X : local.X-anchor.X) * (alt ? 2 : 1)) : _dragBounds.Width;
        float height = top || bottom ? Math.Max(1, (top ? anchor.Y-local.Y : local.Y-anchor.Y) * (alt ? 2 : 1)) : _dragBounds.Height;
        if (!shift && (left || right) && (top || bottom))
        {
            float scale = Math.Max(width/_dragBounds.Width, height/_dragBounds.Height);
            width = _dragBounds.Width*scale; height = _dragBounds.Height*scale;
        }
        var localCenter = new SKPoint(alt || !(left || right) ? anchor.X : anchor.X + (left ? -width : width)/2,
            alt || !(top || bottom) ? anchor.Y : anchor.Y + (top ? -height : height)/2);
        var worldCenter = RotatePoint(localCenter, center, _dragRotation);
        SetGeometry(new SKRect(worldCenter.X-width/2, worldCenter.Y-height/2, worldCenter.X+width/2, worldCenter.Y+height/2), _dragRotation);
    }

    // 손잡이를 놓아도 변형 모드를 유지하고 다음 조작을 기다립니다.
    public void EndDrag() => _handle = PixelTransformHandle.None;

    // 방향키 이동도 같은 변형 기하에 반영합니다.
    public void Nudge(SKPoint delta)
    {
        var bounds = Bounds; bounds.Offset(delta); SetGeometry(bounds, Rotation);
    }

    // 유한한 좌표와 지원 크기만 받아 비정상 배율로 큰 렌더를 요청하지 못하게 합니다.
    public void SetGeometry(SKRect bounds, float rotation)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!float.IsFinite(bounds.Left) || !float.IsFinite(bounds.Top) || !float.IsFinite(bounds.Right) || !float.IsFinite(bounds.Bottom) ||
            !float.IsFinite(rotation) || bounds.Width < 1 || bounds.Height < 1 || bounds.Width > 32768 || bounds.Height > 32768 ||
            Math.Abs(bounds.Left) > 65536 || Math.Abs(bounds.Top) > 65536)
            throw new ArgumentOutOfRangeException(nameof(bounds), "변형 영역은 한 변 1~32768px 범위여야 합니다.");
        Bounds = bounds; Rotation = rotation % 360;
    }

    // 현재 크기와 회전이 적용된 전경만 투명 PNG로 복사하며 배경과 변형 상태는 보존합니다.
    public byte[] CopyPixelsPng()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var corners = GetHandles(1).Where(handle => handle.Handle is PixelTransformHandle.TopLeft or PixelTransformHandle.TopRight
            or PixelTransformHandle.BottomLeft or PixelTransformHandle.BottomRight).Select(handle => handle.Point).ToArray();
        float left = MathF.Floor(corners.Min(point => point.X)), top = MathF.Floor(corners.Min(point => point.Y));
        int width = checked((int)(MathF.Ceiling(corners.Max(point => point.X)) - left));
        int height = checked((int)(MathF.Ceiling(corners.Max(point => point.Y)) - top));
        ShareXEditorSession.ValidatePixelDimensions(width, height);
        ShareXEditorSession.ValidateCompositionAllocation(8L * width * height);
        using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (bitmap.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException("선택 영역 복사 메모리를 할당할 수 없습니다.");
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(-left, -top);
            DrawPixels(canvas);
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidOperationException("선택 영역을 PNG로 변환할 수 없습니다.");
        return data.ToArray();
    }

    // 현재 전경 기하를 원본 크기에서는 정확한 픽셀로, 변형 중에는 보간해서 그립니다.
    private void DrawPixels(SKCanvas canvas)
    {
        using var image = SKImage.FromBitmap(Pixels);
        canvas.RotateDegrees(Rotation, Bounds.MidX, Bounds.MidY);
        bool exact = Rotation == 0 && Bounds.Width == Pixels.Width && Bounds.Height == Pixels.Height && Bounds.Left == MathF.Floor(Bounds.Left) && Bounds.Top == MathF.Floor(Bounds.Top);
        canvas.DrawImage(image, Bounds, exact ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKCubicResampler.Mitchell));
    }

    // 삭제는 구멍 배경만 반환하고 일반 확정은 전경을 현재 캔버스 범위에 합성합니다.
    internal SKBitmap Render(bool includePixels = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var result = Background.Copy() ?? throw new OutOfMemoryException("변형 결과를 할당할 수 없습니다.");
        if (!includePixels) return result;
        try
        {
            using var canvas = new SKCanvas(result);
            DrawPixels(canvas);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    // 확정·취소·창 종료 시 작업의 두 비트맵을 한 번만 해제합니다.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; Background.Dispose(); Pixels.Dispose();
    }
}
