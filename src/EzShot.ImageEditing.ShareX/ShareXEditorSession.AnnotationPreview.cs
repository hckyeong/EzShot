using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX;

public sealed class AnnotationInteractionSnapshot
{
    public Annotation ActiveAnnotation { get; internal set; }
    public long InteractionId { get; }
    public long BackgroundVersion { get; }
    public bool IsPointerInteraction { get; }

    // 편집 대상과 정지 장면을 하나의 포인터 또는 옵션 편집 작업으로 묶습니다.
    internal AnnotationInteractionSnapshot(Annotation annotation, long id, long backgroundVersion, bool pointer)
    {
        ActiveAnnotation = annotation;
        InteractionId = id;
        BackgroundVersion = backgroundVersion;
        IsPointerInteraction = pointer;
    }
}

public sealed partial class ShareXEditorSession
{
    private bool _annotationPreviewEnabled;
    private AnnotationInteractionSnapshot? _annotationInteraction;
    private Annotation[]? _annotationOrder;
    private SKBitmap? _annotationSource;
    private long _annotationSequence;
    private long _annotationContentVersion;
    private int _annotationInputDepth;

    // UI가 별도 표시를 소유할 때만 효과의 반복 픽셀 계산을 표시 단계로 모읍니다.
    public void EnableAnnotationPreview(bool enabled = true)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_annotationPreviewEnabled == enabled) return;
            if (!enabled)
            {
                EndAnnotationOptionInteraction();
                var active = _annotationInteraction?.ActiveAnnotation;
                _annotationPreviewEnabled = false;
                ClearAnnotationInteraction();
                if (active != null) Core.RefreshHostAnnotationEffect(active);
                OnChanged();
            }
            else _annotationPreviewEnabled = true;
        }
    }

    // 현재 문서와 선택에 유효한 주석 표시 작업만 반환합니다.
    public AnnotationInteractionSnapshot? GetAnnotationInteraction()
    {
        lock (_gate)
        {
            if (_disposed) return null;
            ValidateAnnotationInteraction();
            return _annotationInteraction;
        }
    }

    // 다른 세션이나 이전 작업의 표시 결과를 현재 화면에 적용하지 못하게 합니다.
    public bool IsAnnotationInteractionCurrent(AnnotationInteractionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate) return ReferenceEquals(GetAnnotationInteraction(), snapshot);
    }

    // 선택 속성의 개별 이력은 유지하면서 연속 옵션 표시가 같은 정지 장면을 쓰게 합니다.
    public void BeginAnnotationOptionInteraction()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            ValidateAnnotationInteraction();
            if (!_annotationPreviewEnabled || _pointerActive || Core.SelectedAnnotation is not { } selected ||
                !SupportsAnnotationPreview(selected)) return;
            if (_annotationInteraction is { IsPointerInteraction: false } current && current.ActiveAnnotation.Id == selected.Id) return;
            ClearAnnotationInteraction();
            RegisterAnnotationState(selected, Core.ContentVersion, false);
        }
    }

    // 옵션 편집 표시를 끝내고 최신 확정 상태를 공통 화면으로 돌려보냅니다.
    public void EndAnnotationOptionInteraction()
    {
        lock (_gate)
        {
            if (_disposed) return;
            ValidateAnnotationInteraction();
            if (_annotationInteraction is not { IsPointerInteraction: false } current) return;
            var active = current.ActiveAnnotation;
            ClearAnnotationInteraction();
            Core.RefreshHostAnnotationEffect(active);
            OnChanged();
        }
    }

    // 새 생성과 실제 기존 객체 조작을 구분하여 시작 전 배경이 같은 작업만 등록합니다.
    private void RegisterAnnotationInteraction(long backgroundVersion, SKBitmap? source, Annotation[] before)
    {
        if (!_annotationPreviewEnabled) return;
        if (Core.HostInteractionAnnotation is not { } active)
        {
            if (!ReferenceEquals(Core.SourceImage, source) || !before.SequenceEqual(Core.Annotations, ReferenceEqualityComparer.Instance))
            {
                Core.AbandonHostInteraction();
                _pointerActive = false;
            }
            return;
        }
        if (!SupportsAnnotationPreview(active)) return;
        bool created = ReferenceEquals(Core.PendingAnnotation, active);
        bool valid = ReferenceEquals(Core.SourceImage, source) && Core.Annotations.Count == before.Length + (created ? 1 : 0);
        var expected = before.Where(annotation => !ReferenceEquals(annotation, active)).ToArray();
        var actual = Core.Annotations.Where(annotation => !ReferenceEquals(annotation, active)).ToArray();
        valid &= expected.SequenceEqual(actual, ReferenceEqualityComparer.Instance);
        if (!valid)
        {
            Core.AbandonHostInteraction();
            _pointerActive = false;
            return;
        }
        RegisterAnnotationState(active, backgroundVersion, true);
    }

    // 활성 주석의 원본·순서·버전과 효과 계산 소유자를 함께 저장합니다.
    private void RegisterAnnotationState(Annotation active, long backgroundVersion, bool pointer)
    {
        _annotationInteraction = new(active, ++_annotationSequence, backgroundVersion, pointer);
        _annotationOrder = Core.Annotations.ToArray();
        _annotationSource = Core.SourceImage;
        _annotationContentVersion = Core.ContentVersion;
        Core.DeferredHostEffectId = active.Id;
    }

    // 지원하지 않는 펜·변형 도구는 기존 표시 계약을 유지합니다.
    private static bool SupportsAnnotationPreview(Annotation annotation) => annotation is
        TextAnnotation or SpeechBalloonAnnotation or NumberAnnotation or ImageAnnotation or
        HighlightAnnotation or SmartEraserAnnotation or BlurAnnotation or PixelateAnnotation or MagnifyAnnotation or SpotlightAnnotation;

    // 자기 입력에서 바뀐 활성 객체만 허용하고 원본·순서·외부 변경은 표시를 폐기합니다.
    private void ValidateAnnotationInteraction()
    {
        if (_annotationInteraction is not { } current) return;
        var active = current.IsPointerInteraction ? Core.HostInteractionAnnotation : Core.SelectedAnnotation;
        bool valid = _annotationPreviewEnabled && (!current.IsPointerInteraction || _pointerActive) &&
            active?.Id == current.ActiveAnnotation.Id && ReferenceEquals(Core.SourceImage, _annotationSource) &&
            _annotationOrder?.Length == Core.Annotations.Count;
        if (valid)
        {
            for (int i = 0; i < _annotationOrder!.Length; i++)
            {
                if (ReferenceEquals(_annotationOrder[i], Core.Annotations[i])) continue;
                if (_annotationInputDepth > 0 && _annotationOrder[i].Id == current.ActiveAnnotation.Id &&
                    ReferenceEquals(Core.Annotations[i], active))
                {
                    _annotationOrder[i] = active!;
                    continue;
                }
                valid = false;
                break;
            }
        }
        if (!valid || (_annotationInputDepth == 0 && Core.ContentVersion != _annotationContentVersion))
        {
            bool pointer = current.IsPointerInteraction;
            var previousActive = current.ActiveAnnotation;
            ClearAnnotationInteraction();
            if (pointer)
            {
                // 외부에서 바뀐 최신 문서를 입력 시작 시점으로 되돌리지 않습니다.
                Core.AbandonHostInteraction();
                _pointerActive = false;
            }
            var surviving = Core.Annotations.FirstOrDefault(annotation => annotation.Id == previousActive.Id);
            if (surviving != null) Core.RefreshHostAnnotationEffect(surviving);
            return;
        }
        current.ActiveAnnotation = active!;
        _annotationContentVersion = Core.ContentVersion;
    }

    // 종료·취소 시 모델과 표시 사이의 대여 참조 및 지연 계산 정책을 함께 해제합니다.
    private void ClearAnnotationInteraction()
    {
        Core.DeferredHostEffectId = null;
        _annotationInteraction = null;
        _annotationOrder = null;
        _annotationSource = null;
    }
}
