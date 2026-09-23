using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX;

public sealed class DrawingInteractionSnapshot
{
    public Annotation PendingAnnotation { get; }
    public long InteractionId { get; }
    public long BackgroundVersion { get; }

    // 새 주석과 입력 시작 전 정지 장면을 같은 작업 식별자로 묶습니다.
    internal DrawingInteractionSnapshot(Annotation annotation, long interactionId, long backgroundVersion)
    {
        PendingAnnotation = annotation;
        InteractionId = interactionId;
        BackgroundVersion = backgroundVersion;
    }
}

public sealed partial class ShareXEditorSession
{
    private DrawingInteractionSnapshot? _drawingInteraction;
    private Annotation[]? _drawingAnnotationOrder;
    private SKBitmap? _drawingSource;
    private long _drawingSequence;
    private long _drawingContentVersion;
    private int _drawingInputDepth;

    // 실제 새 그리기만 반환하고 외부 문서 변경으로 오래된 상태는 먼저 해제합니다.
    public DrawingInteractionSnapshot? GetDrawingInteraction()
    {
        lock (_gate)
        {
            if (_disposed) return null;
            ValidateDrawingInteraction();
            return _drawingInteraction;
        }
    }

    // 다른 세션이나 이전 입력 작업의 표시 자원을 재사용하지 못하게 합니다.
    public bool IsDrawingInteractionCurrent(DrawingInteractionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        lock (_gate)
        {
            return ReferenceEquals(GetDrawingInteraction(), snapshot);
        }
    }

    // 시작 중 외부 변경이 없었던 새 주석만 등록하고 기존 선택 조작은 제외합니다.
    private void RegisterDrawingInteraction(long backgroundVersion, SKBitmap? backgroundSource, Annotation[] backgroundAnnotations)
    {
        if (Core.PendingAnnotation is SmartEraserAnnotation or not (FreehandAnnotation or RectangleAnnotation or EllipseAnnotation or LineAnnotation or ArrowAnnotation)) return;
        var pending = Core.PendingAnnotation;
        bool sameBackground = ReferenceEquals(Core.SourceImage, backgroundSource) &&
            Core.Annotations.Count == backgroundAnnotations.Length + 1;
        int backgroundIndex = 0;
        foreach (var annotation in Core.Annotations)
        {
            if (ReferenceEquals(annotation, pending)) continue;
            if (backgroundIndex >= backgroundAnnotations.Length || !ReferenceEquals(annotation, backgroundAnnotations[backgroundIndex++]))
                sameBackground = false;
        }
        if (!sameBackground)
        {
            Core.AbandonHostInteraction();
            _pointerActive = false;
            return;
        }
        _drawingInteraction = new(pending, ++_drawingSequence, backgroundVersion);
        _drawingAnnotationOrder = Core.Annotations.ToArray();
        _drawingSource = Core.SourceImage;
        _drawingContentVersion = Core.ContentVersion;
    }

    // 문서나 주석 순서의 외부 변경은 현재 주석의 정상 입력 알림과 구분합니다.
    private void ValidateDrawingInteraction()
    {
        if (_drawingInteraction is not { } drawing) return;
        bool valid = _pointerActive && ReferenceEquals(Core.PendingAnnotation, drawing.PendingAnnotation) &&
            ReferenceEquals(Core.SourceImage, _drawingSource) && _drawingAnnotationOrder?.Length == Core.Annotations.Count;
        if (valid)
        {
            for (int i = 0; i < _drawingAnnotationOrder!.Length; i++)
            {
                if (ReferenceEquals(_drawingAnnotationOrder[i], Core.Annotations[i])) continue;
                valid = false;
                break;
            }
        }
        if (!valid || (_drawingInputDepth == 0 && Core.ContentVersion != _drawingContentVersion))
        {
            ClearDrawingInteraction();
            // 외부에서 이미 바뀐 문서를 이전 입력 스냅샷으로 덮어쓰지 않습니다.
            Core.AbandonHostInteraction();
            _pointerActive = false;
            return;
        }
        _drawingContentVersion = Core.ContentVersion;
    }

    // 확정·취소 전에 표시 식별자와 정지 문서 참조를 먼저 해제합니다.
    private void ClearDrawingInteraction()
    {
        _drawingInteraction = null;
        _drawingAnnotationOrder = null;
        _drawingSource = null;
    }
}
