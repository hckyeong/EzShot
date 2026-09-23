using ShareX.ImageEditor.Core.Annotations;

namespace ShareX.ImageEditor.Core.Editor;

public partial class EditorCore
{
    internal Guid? DeferredHostEffectId { get; set; }

    // 도구 이름 대신 현재 입력이 실제로 조작하는 주석을 호스트에 제공합니다.
    internal Annotation? HostInteractionAnnotation => _isDrawing ? _currentAnnotation :
        _isDragging || _isResizing ? _selectedAnnotation : null;

    // 호스트 표시가 계산을 맡은 대상만 비트맵 갱신을 미루며 일반 코어 호출은 보존합니다.
    private bool DeferHostAnnotationEffect(Annotation annotation)
    {
        if (DeferredHostEffectId != annotation.Id || annotation is not BaseEffectAnnotation effect) return false;
        effect.DisposeEffect();
        return true;
    }

    // 표시 작업 완료 후 확정 모델의 효과 캐시를 원본 픽셀에서 복원합니다.
    internal void RefreshHostAnnotationEffect(Annotation annotation)
    {
        if (annotation is BaseEffectAnnotation { EffectBitmap: null } effect && SourceImage != null && _annotations.Contains(annotation))
            effect.UpdateEffect(SourceImage);
    }
}
