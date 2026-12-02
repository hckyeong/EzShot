using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Annotations;

// 다른 편집 객체의 겹침 순서를 유지하면서 확정된 그리기 픽셀만 보관합니다.
internal sealed class RasterizedDrawingAnnotation : Annotation, IDisposable
{
    private SKBitmap? _bitmap;
    public override AnnotationCategory Category => AnnotationCategory.Shapes;
    internal SKBitmap Bitmap => _bitmap ?? throw new ObjectDisposedException(nameof(RasterizedDrawingAnnotation));

    // 픽셀 소유권을 인수하고 그림자와 외곽선을 중복 적용하지 않도록 초기화합니다.
    internal RasterizedDrawingAnnotation(SKBitmap bitmap, SKRect bounds, Guid id, int zIndex)
    {
        _bitmap = bitmap;
        StartPoint = bounds.Location;
        EndPoint = new(bounds.Right, bounds.Bottom);
        Id = id;
        ZIndex = zIndex;
        StrokeWidth = 0;
    }

    // 확정된 픽셀은 도형 선택이나 끝점 조절 대상으로 판정하지 않습니다.
    public override bool HitTest(SKPoint point, float tolerance = 10) => false;

    // 실행 취소 이력과 캔버스 이동이 각각 독립적인 픽셀 수명을 갖도록 복제합니다.
    public override Annotation Clone()
    {
        var clone = (RasterizedDrawingAnnotation)base.Clone();
        clone._bitmap = Bitmap.Copy() ?? throw new OutOfMemoryException("확정된 직선의 픽셀을 복제할 수 없습니다.");
        return clone;
    }

    // 활성 문서와 이력에서 더 이상 사용하지 않는 픽셀 메모리를 해제합니다.
    public void Dispose()
    {
        _bitmap?.Dispose();
        _bitmap = null;
    }
}