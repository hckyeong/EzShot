using SkiaSharp;
using ShareX.ImageEditor.Core.Annotations;

namespace EzShot.ImageEditing.ShareX;

public sealed partial class ShareXEditorSession
{
    // 보조키 상태를 코어에 전달하며 기존 위치 기반 API의 호환성을 유지합니다.
    public void SetInputModifiers(bool shift, bool alt)
    {
        lock (_gate) { ThrowIfDisposed(); Core.SetHostModifiers(shift, alt); }
    }

    // 선택 객체를 원본 픽셀 단위로 이동하고 이미지에는 자동 확장을 적용합니다.
    public void NudgeSelected(SKPoint delta)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_pointerActive || delta == SKPoint.Empty || Core.SelectedAnnotation is not { } selected) return;
            if (selected is ImageAnnotation)
            {
                var bounds = selected.GetBounds();
                MoveImage(selected.Id, new SKPoint(bounds.Left, bounds.Top) + delta);
            }
            else Core.ChangeSelectedAnnotation(annotation => OffsetAnnotation(annotation, delta));
        }
    }
}
