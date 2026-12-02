using EzShot.ImageEditing.ShareX.Rendering;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace ShareX.ImageEditor.Core.Editor;

public partial class EditorCore
{
    public long ContentVersion { get; private set; }

    // 선택 표시와 별개로 합성 결과가 바뀐 시점을 기존 알림보다 먼저 기록합니다.
    internal void MarkContentChanged() => ContentVersion++;

    // 캔버스 안 이미지 이동은 픽셀 소유권을 유지하고 위치 이력 하나로 커밋합니다.
    internal void CommitHostImageMove(ImageAnnotation image, SKPoint delta)
    {
        _history.CreateImagePositionMemento(image);
        image.StartPoint += delta;
        image.EndPoint += delta;
        _selectedAnnotation = image;
        MarkContentChanged();
        HistoryChanged?.Invoke();
    }

    // 이동 이력을 복원하면서 현재 주석 인스턴스와 이미지 픽셀을 그대로 유지합니다.
    internal void RestoreHostImagePosition(ImageAnnotation image, SKPoint start, SKPoint end, Guid? selectedId)
    {
        image.StartPoint = start;
        image.EndPoint = end;
        _selectedAnnotation = _annotations.FirstOrDefault(annotation => annotation.Id == selectedId);
        MarkContentChanged();
        InvalidateRequested?.Invoke();
        AnnotationsRestored?.Invoke();
    }

    // 포인터 입력과 같은 핸들·현재 선택·겹침 우선순위로 이미지 본문만 조회합니다.
    public ImageAnnotation? GetImageMoveTarget(SKPoint point)
    {
        if (_selectedAnnotation != null)
        {
            if (GetHitHandle(point) != HandleType.None) return null;
            if (_selectedAnnotation.HitTest(point, 6f / _interactionScale)) return _selectedAnnotation as ImageAnnotation;
        }
        return ActiveTool == EditorTool.Select ? HitTest(point) as ImageAnnotation : null;
    }

    // 준비한 원본 영역·캔버스·주석을 검증한 뒤 입력 전 상태를 한 번의 이력으로 교체합니다.
    internal void CommitHostImageComposition(SKBitmap? canvas, List<Annotation> annotations, Guid? selectedId,
        SKRect? sourceContentBounds = null)
    {
        try
        {
            var source = canvas ?? SourceImage ?? throw new InvalidOperationException("편집할 원본 이미지가 없습니다.");
            foreach (var annotation in annotations)
            {
                if (annotation is SpotlightAnnotation spotlight) spotlight.CanvasSize = new SKSize(source.Width, source.Height);
                if (annotation is BaseEffectAnnotation effect) effect.UpdateEffect(source);
            }
            _annotations.EnsureCapacity(annotations.Count);
            CreateHostCompositionMemento(canvas != null);
        }
        catch
        {
            canvas?.Dispose();
            foreach (var annotation in annotations) (annotation as IDisposable)?.Dispose();
            throw;
        }

        AbandonHostInteraction();
        DisposeAnnotations();
        _annotations.AddRange(annotations);
        if (canvas != null)
        {
            SourceImage?.Dispose();
            SourceImage = canvas;
            CanvasSize = new SKSize(canvas.Width, canvas.Height);
        }
        if (sourceContentBounds is { } contentBounds) SourceContentBounds = contentBounds;
        _selectedAnnotation = _annotations.FirstOrDefault(annotation => annotation.Id == selectedId);
        SyncNumberCounterFromAnnotations();
        MarkContentChanged();
        if (canvas != null) ImageChanged?.Invoke();
        HistoryChanged?.Invoke();
    }

    // 크기 조절 중의 자동 맞춤도 조작 시작 전 주석을 캔버스와 함께 한 단계로 기록합니다.
    private void CreateHostCompositionMemento(bool canvasChanged)
    {
        var current = _hostInteractionBefore == null ? null : _annotations.ToArray();
        var selection = _selectedAnnotation;
        try
        {
            if (current != null)
            {
                _annotations.Clear();
                _annotations.AddRange(_hostInteractionBefore!);
                _selectedAnnotation = _annotations.FirstOrDefault(annotation => annotation.Id == _hostSelectedBefore);
            }
            if (canvasChanged) _history.CreateCanvasMemento();
            else _history.CreateAnnotationsMemento(force: true);
        }
        finally
        {
            if (current != null)
            {
                _annotations.Clear();
                _annotations.AddRange(current);
                _selectedAnnotation = selection;
            }
        }
    }

    // 호스트 화면 배율을 검증하여 핸들과 본문의 논리 화면 적중 거리에 적용합니다.
    public void SetInteractionScale(double scale)
    {
        if (!double.IsFinite(scale) || scale < .05 || scale > 8)
            throw new ArgumentOutOfRangeException(nameof(scale), "배율은 0.05~8 범위여야 합니다.");
        _interactionScale = (float)scale;
    }

    // 선택 상태를 바꾸지 않고 현재 선택의 핸들과 본문 적중 여부를 반환합니다.
    public bool CanInteractWithSelection(SKPoint point) => _selectedAnnotation != null &&
        (GetHitHandle(point) != HandleType.None || _selectedAnnotation.HitTest(point, 6f / _interactionScale));

    // 호스트의 보정 전 선택 좌표와 경계 안 조작 좌표를 분리해 전달합니다.
    public void OnHostPointerPressed(SKPoint point, SKPoint hitPoint) => OnPointerPressed(point, false, hitPoint);

    private List<Annotation>? _hostInteractionBefore;
    private Guid? _hostSelectedBefore;
    private long _hostContentVersionBefore;
    public Annotation? PendingAnnotation => _currentAnnotation;

    // 활성 주석 목록이 단독 소유하는 이미지와 효과 비트맵을 해제합니다.
    private void DisposeAnnotations()
    {
        foreach (var annotation in _annotations) (annotation as IDisposable)?.Dispose();
        _annotations.Clear();
    }

    // 화면 계층이 코어와 동일한 선택 핸들 위치를 표시하도록 반환합니다.
    public IReadOnlyList<SKPoint> GetSelectionHandles() => _selectedAnnotation == null
        ? Array.Empty<SKPoint>() : GetAnnotationHandles(_selectedAnnotation).Select(handle => handle.Position).ToArray();

    // 호스트 입력 시작 시 수정 전 주석을 보관하여 취소와 단일 실행 취소를 지원합니다.
    public void BeginHostInteraction()
    {
        CancelHostInteraction();
        _hostInteractionBefore = GetAnnotationsSnapshot();
        _hostSelectedBefore = _selectedAnnotation?.Id;
        _hostContentVersionBefore = ContentVersion;
    }

    // 미완성 입력을 원래 주석으로 되돌리고 포인터 상태를 해제합니다.
    public void CancelHostInteraction()
    {
        if (_hostInteractionBefore == null) return;
        foreach (var annotation in _annotations) (annotation as IDisposable)?.Dispose();
        _annotations.Clear();
        _annotations.AddRange(_hostInteractionBefore);
        _hostInteractionBefore = null;
        _selectedAnnotation = _annotations.FirstOrDefault(a => a.Id == _hostSelectedBefore);
        _currentAnnotation = null;
        _isDrawing = _isDragging = _isResizing = false;
        _activeHandle = HandleType.None;
        SyncNumberCounterFromAnnotations();
        if (ContentVersion != _hostContentVersionBefore) MarkContentChanged();
        InvalidateRequested?.Invoke();
    }

    // 외부 변경 후 현재 문서를 보존하면서 오래된 호스트 입력 스냅샷만 폐기합니다.
    internal void AbandonHostInteraction()
    {
        if (_hostInteractionBefore == null) return;
        foreach (var annotation in _hostInteractionBefore) (annotation as IDisposable)?.Dispose();
        _hostInteractionBefore = null;
        _currentAnnotation = null;
        _isDrawing = _isDragging = _isResizing = false;
        _activeHandle = HandleType.None;
    }

    // 직선은 픽셀로 확정하고 입력을 한 이력으로 저장하되 알림 중 교체된 문서는 보존합니다.
    public void CompleteHostInteraction(SKPoint point, bool changed)
    {
        if (_hostInteractionBefore == null) return;
        if (!changed || _currentAnnotation is TextAnnotation { Text: "" } ||
            _currentAnnotation is SpeechBalloonAnnotation { Text: "" })
        {
            bool selectionOnly = _currentAnnotation == null;
            Guid? selectedId = _selectedAnnotation?.Id;
            CancelHostInteraction();
            if (selectionOnly)
            {
                _selectedAnnotation = _annotations.FirstOrDefault(annotation => annotation.Id == selectedId);
                InvalidateRequested?.Invoke();
            }
            return;
        }
        var inputBefore = _hostInteractionBefore;
        var inputSource = SourceImage;
        var inputAnnotations = _annotations.ToArray();
        var completedLine = _currentAnnotation as LineAnnotation;
        OnPointerReleased(point);
        if (!ReferenceEquals(_hostInteractionBefore, inputBefore) || !ReferenceEquals(SourceImage, inputSource) ||
            !inputAnnotations.SequenceEqual(_annotations, ReferenceEqualityComparer.Instance))
        {
            if (ReferenceEquals(_hostInteractionBefore, inputBefore)) AbandonHostInteraction();
            return;
        }
        if (completedLine != null && inputSource != null)
        {
            try
            {
                var raster = ShareXSceneRenderer.RasterizeLine(inputSource, completedLine);
                _annotations[_annotations.IndexOf(completedLine)] = raster;
                _selectedAnnotation = null;
                MarkContentChanged();
            }
            catch
            {
                CancelHostInteraction();
                throw;
            }
        }
        var after = _annotations.ToList();
        var selected = _selectedAnnotation;
        _annotations.Clear();
        _annotations.AddRange(_hostInteractionBefore);
        _selectedAnnotation = _annotations.FirstOrDefault(a => a.Id == _hostSelectedBefore);
        _history.CreateAnnotationsMemento(force: true);
        foreach (var annotation in _hostInteractionBefore) (annotation as IDisposable)?.Dispose();
        _annotations.Clear();
        _annotations.AddRange(after);
        _selectedAnnotation = selected;
        _hostInteractionBefore = null;
        HistoryChanged?.Invoke();
        InvalidateRequested?.Invoke();
    }

    // 선택 주석의 속성을 변경하기 전에 원본 주석 이력을 남깁니다.
    public void ChangeSelectedAnnotation(Action<Annotation> change)
    {
        if (_selectedAnnotation == null) return;
        var previous = _selectedAnnotation;
        var updated = previous.Clone();
        try
        {
            change(updated);
            UpdateAnnotationState(updated);
        }
        catch
        {
            (updated as IDisposable)?.Dispose();
            throw;
        }
        _history.CreateAnnotationsMemento(force: true);
        _annotations[_annotations.IndexOf(previous)] = updated;
        _selectedAnnotation = updated;
        (previous as IDisposable)?.Dispose();
        MarkContentChanged();
        HistoryChanged?.Invoke();
        InvalidateRequested?.Invoke();
    }
}
