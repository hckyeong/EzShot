using EzShot.ImageEditing.ShareX.Rendering;
using ShareX.ImageEditor.Core.Annotations;
using ShareX.ImageEditor.Core.Editor;
using ShareX.ImageEditor.Core.ImageEffects;
using ShareX.ImageEditor.Core.ImageEffects.Drawings;
using ShareX.ImageEditor.Core.ImageEffects.Filters;
using ShareX.ImageEditor.Core.ImageEffects.Manipulations;
using SkiaSharp;
using System.Globalization;
using System.Security.Cryptography;

namespace EzShot.ImageEditing.ShareX;

public sealed partial class ShareXEditorSession : IDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _effectSlot = new(1, 1);
    private readonly SKBitmap _original;
    private readonly bool _originalIsEmptyCanvas;
    private bool _restoredEditedImage;
    private readonly byte[] _originalHash;
    private bool _sourceChanged;
    private readonly Dictionary<string, object> _options = new(StringComparer.Ordinal);
    private Annotation? _copied;
    private bool _disposed;
    private bool _pointerActive;
    private SKPoint _pressed;
    private SKPoint _last;
    private SKRect? _region;
    public EditorCore Core { get; } = new();
    public int Width => Core.SourceImage?.Width ?? 0;
    public int Height => Core.SourceImage?.Height ?? 0;
    public long Revision { get; private set; }
    // 선택 표시를 제외한 합성 내용의 캐시 무효화 버전을 반환합니다.
    public long ContentVersion => Core.ContentVersion;
    public bool CanUndo => Core.CanUndo;
    public bool CanRedo => Core.CanRedo;
    public string ToolId { get; private set; } = "Select";
    public event Action? Changed;
    public SKRect? PendingRegion => _region;
    public SKRect? SelectionRegion => _region;
    // 드래그 중과 확정 대기 중의 선택 영역을 동일한 이미지 좌표로 반환합니다.
    public SKRect? PreviewSelectionRegion => _pointerActive && Core.PendingAnnotation is { } annotation &&
        annotation is CropAnnotation or CutOutAnnotation ? GetSelectionRegion(annotation) : _region;
    public bool HasChanges => _sourceChanged || Core.Annotations.Count > 0;
    // 미편집 빈 작업만 첫 이미지에 맞추며 삭제 이력이나 복원된 편집본은 유지합니다.
    public bool IsAwaitingFirstImage => _originalIsEmptyCanvas && !_restoredEditedImage &&
        !HasChanges && !CanUndo && !Core.SourceContentBounds.IsEmpty;

    // 입력 이미지를 독립 복제하여 원본을 보존하는 편집 세션을 만듭니다.
    public ShareXEditorSession(byte[] originalPng) : this(DecodeValidatedImage(originalPng)) { }

    // 확정 이미지를 편집 시작점으로 복원하되 원본 보기와 초기화용 원본은 따로 유지합니다.
    public ShareXEditorSession(byte[] originalPng, byte[]? editedPng) : this(originalPng, editedPng, false) { }

    // 빈 작업의 투명 바탕과 보존할 원본 사진을 구분하며 확정 편집본은 전체 영역을 보존합니다.
    public ShareXEditorSession(byte[] originalPng, byte[]? editedPng, bool originalIsEmptyCanvas)
        : this(DecodeValidatedImage(originalPng), originalIsEmptyCanvas)
    {
        try
        {
            if (editedPng is not null)
            {
                Core.LoadImage(DecodeValidatedImage(editedPng));
                _restoredEditedImage = true;
                OnImageChanged();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // 검증한 비트맵을 소유하고 빈 작업도 첫 이미지가 도착하기 전까지 기본 크기를 유지합니다.
    private ShareXEditorSession(SKBitmap original, bool originalIsEmptyCanvas = false)
    {
        _original = original;
        _originalIsEmptyCanvas = originalIsEmptyCanvas;
        _originalHash = SHA256.HashData(_original.GetPixelSpan());
        Core.LoadImage(_original.Copy());
        _options["color"] = "#FFEF4444";
        _options["thickness"] = 4d;
        _options["fontSize"] = 24d;
        Core.InvalidateRequested += OnChanged;
        Core.HistoryChanged += OnChanged;
        Core.ImageChanged += OnImageChanged;
    }

    // 그리기·주석 배경의 유효성을 검사하고 코어 변경마다 결과를 구분할 버전을 올립니다.
    private void OnChanged()
    {
        ValidateDrawingInteraction();
        ValidateAnnotationInteraction();
        Revision++;
        Changed?.Invoke();
    }

    // 원본 픽셀 변경 시에만 해시를 비교하여 매 포인터 이동의 대형 이미지 복사를 피합니다.
    private void OnImageChanged()
    {
        _sourceChanged = Width != _original.Width || Height != _original.Height || Core.SourceImage == null ||
            !SHA256.HashData(Core.SourceImage.GetPixelSpan()).AsSpan().SequenceEqual(_originalHash);
    }

    // 도구 전환 전에 미완성 입력을 취소하고 원본 도구 열거형으로 연결합니다.
    public void SelectTool(string uiId)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            CancelInteraction();
            ToolId = uiId;
            Core.ActiveTool = uiId == "Pen" ? EditorTool.Freehand :
                Enum.TryParse<EditorTool>(uiId, out var tool) ? tool : EditorTool.Select;
            Core.Deselect();
        }
    }

    // 선택 속성과 글자 크기에 맞춘 텍스트 경계를 함께 갱신하고 한 단계 이력으로 기록합니다.
    public void SetOption(string key, object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        ValidateOption(key, value);
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!_pointerActive && Core.SelectedAnnotation != null) SyncSelectionOptions();
            if (_options.TryGetValue(key, out var previous) && Equals(previous, value)) return;
            _options[key] = value;
            if (key == "CutOut.direction" && ToolId == "CutOut")
            {
                bool vertical = Text("CutOut.direction", "가로 구간") == "세로 구간";
                if (Core.PendingAnnotation is CutOutAnnotation cut) cut.IsVertical = vertical;
                if (_region != null)
                    _region = GetSelectionRegion(new SKRect(_pressed.X, _pressed.Y, _last.X, _last.Y), vertical);
            }
            if (key == "Step.number") Core.NumberCounter = Integer(key, 1);
            Core.StrokeColor = Text("color", "#FFEF4444");
            Core.StrokeWidth = Number("thickness", 4);
            var selected = Core.SelectedAnnotation;
            if (!_pointerActive && selected != null &&
                (!key.Contains('.') || key.StartsWith(UiId(selected) + ".", StringComparison.Ordinal)))
            {
                ValidateAnnotationInteraction();
                _annotationInputDepth++;
                try
                {
                    Core.ChangeSelectedAnnotation(annotation =>
                    {
                        ApplyOptions(annotation);
                        if (annotation is TextAnnotation text && key is "fontSize" or "Text.fontFamily")
                            ShareXSceneRenderer.FitTextBounds(text);
                    });
                }
                catch { ClearAnnotationInteraction(); throw; }
                finally { _annotationInputDepth--; }
            }
            else OnChanged();
        }
    }

    // 호출자가 마지막 설정값을 조회하도록 옵션을 반환합니다.
    public object? GetOption(string key) => _options.GetValueOrDefault(key);

    // 화면 논리 단위의 선택 허용 거리를 유지하도록 표시 배율을 설정합니다.
    public void SetInteractionScale(double scale)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            Core.SetInteractionScale(scale);
        }
    }

    // 원래 포인터 좌표로 현재 선택의 조작 가능 여부를 상태 변경 없이 조회합니다.
    public bool CanInteractWithSelection(SKPoint point)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return Core.CanInteractWithSelection(point);
        }
    }

    // 보정 전 좌표로 선택을 판정하고 이미지 경계 안에서 입력을 시작합니다.
    public void PointerPressed(SKPoint point)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            CancelInteraction();
            if (ToolId == "Image") return;
            _pointerActive = true;
            _pressed = _last = Clamp(point);
            long backgroundVersion = Core.ContentVersion;
            var backgroundSource = Core.SourceImage;
            var backgroundAnnotations = Core.Annotations.ToArray();
            Core.BeginHostInteraction();
            try
            {
                Core.OnHostPointerPressed(_pressed, point);
                if (Core.PendingAnnotation is { } annotation)
                {
                    ApplyOptions(annotation);
                    Core.MarkContentChanged();
                }
                else SyncSelectionOptions();
                RegisterDrawingInteraction(backgroundVersion, backgroundSource, backgroundAnnotations);
                RegisterAnnotationInteraction(backgroundVersion, backgroundSource, backgroundAnnotations);
            }
            catch { CancelInteraction(); throw; }
            OnChanged();
        }
    }

    // 이미지 좌표를 제한하고 비율 옵션을 적용하여 원본 입력 상태를 갱신합니다.
    public void PointerMoved(SKPoint point)
    {
        lock (_gate)
        {
            if (!_pointerActive) return;
            ValidateDrawingInteraction();
            ValidateAnnotationInteraction();
            if (!_pointerActive) return;
            _last = Constrain(Clamp(point));
            _drawingInputDepth++;
            _annotationInputDepth++;
            try { Core.OnHostPointerMoved(_last); }
            finally { _drawingInputDepth--; _annotationInputDepth--; }
            if (Core.PendingAnnotation is CutOutAnnotation cut)
                cut.IsVertical = Text("CutOut.direction", "가로 구간") == "세로 구간";
        }
    }

    // 효과와 이미지 자동 맞춤을 한 단계로 확정하고 영역 변형은 사용자 확정 전까지 보관합니다.
    public void PointerReleased(SKPoint point)
    {
        lock (_gate)
        {
            if (!_pointerActive) return;
            PointerMoved(point);
            if (!_pointerActive) return;
            ClearDrawingInteraction();
            var previewAnnotation = _annotationInteraction?.ActiveAnnotation;
            ClearAnnotationInteraction();
            var pending = Core.PendingAnnotation;
            if (pending is CropAnnotation or CutOutAnnotation)
            {
                _region = GetSelectionRegion(pending);
                Core.CancelHostInteraction();
                _pointerActive = false;
                OnChanged();
                return;
            }
            if (pending is HighlightAnnotation or BlurAnnotation or PixelateAnnotation or MagnifyAnnotation &&
                !EffectRegionValidation.HasRenderablePixels(pending.GetBounds()))
            {
                CancelInteraction();
                return;
            }
            bool hasText = pending is TextAnnotation t && !string.IsNullOrWhiteSpace(t.Text) ||
                pending is SpeechBalloonAnnotation b && !string.IsNullOrWhiteSpace(b.Text);
            bool stamp = pending is NumberAnnotation or ImageAnnotation;
            if (pending is EmojiAnnotation or CursorAnnotation || stamp && pending != null && _last == _pressed)
                _last = pending.EndPoint = new SKPoint(_pressed.X + Number(ToolId + ".size", 48), _pressed.Y + Number(ToolId + ".size", 48));
            _pointerActive = false;
            if (pending != null || !CompleteImageCanvasFit())
                Core.CompleteHostInteraction(pending?.EndPoint ?? _last, hasText || stamp || _last != _pressed);
            if (pending == null && previewAnnotation != null) Core.RefreshHostAnnotationEffect(previewAnnotation);
            _pointerActive = false;
            SyncSelectionOptions();
        }
    }

    // 임시 선택 주석의 원래 영역과 제거 방향을 공통 영역 계산에 전달합니다.
    private SKRect GetSelectionRegion(Annotation annotation) =>
        GetSelectionRegion(annotation.GetBounds(), annotation is CutOutAnnotation cut ? cut.IsVertical : null);

    // 정규화한 선택 좌표를 구하고 구간 제거는 선택 축의 전체 이미지 띠로 확장합니다.
    private SKRect GetSelectionRegion(SKRect bounds, bool? vertical)
    {
        var region = new SKRect(Math.Min(bounds.Left, bounds.Right), Math.Min(bounds.Top, bounds.Bottom),
            Math.Max(bounds.Left, bounds.Right), Math.Max(bounds.Top, bounds.Bottom));
        return vertical is { } isVertical
            ? isVertical ? new SKRect(region.Left, 0, region.Right, Height)
                : new SKRect(0, region.Top, Width, region.Bottom)
            : region;
    }

    // 미완성 입력과 표시 상태를 정리하되 이미 기록한 옵션 변경은 유지합니다.
    public void CancelInteraction()
    {
        lock (_gate)
        {
            ValidateDrawingInteraction();
            ValidateAnnotationInteraction();
            ClearDrawingInteraction();
            var optionAnnotation = _annotationInteraction is { IsPointerInteraction: false } option ? option.ActiveAnnotation : null;
            ClearAnnotationInteraction();
            Core.CancelHostInteraction();
            if (optionAnnotation != null) Core.RefreshHostAnnotationEffect(optionAnnotation);
            _pointerActive = false;
            bool hadRegion = _region != null;
            _region = null;
            if (hadRegion || optionAnnotation != null) OnChanged();
        }
    }

    // 진행 중 입력을 취소하고 원본 코어의 직전 이력을 복원합니다.
    public void Undo() { lock (_gate) { CancelInteraction(); Core.Undo(); } }

    // 진행 중 입력을 취소하고 원본 코어의 다음 이력을 복원합니다.
    public void Redo() { lock (_gate) { CancelInteraction(); Core.Redo(); } }

    // 원본 사진 또는 빈 작업의 바탕 구분까지 되돌리고 편집 이력을 초기화합니다.
    public void Reset()
    {
        lock (_gate)
        {
            CancelInteraction();
            Core.LoadImage(_original.Copy());
            _restoredEditedImage = false;
            OnImageChanged();
            OnChanged();
        }
    }

    // 미리보기와 저장에 공통 합성기를 사용하여 모든 주석을 포함합니다.
    public SKBitmap Render()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return ShareXSceneRenderer.Render(Core.SourceImage!, Core.Annotations);
        }
    }

    // 공통 합성 결과를 무손실 PNG로 인코딩합니다.
    public byte[] RenderPng()
    {
        using var bitmap = Render();
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    // 텍스트 내용과 글자에 맞춘 경계를 한 이력으로 확정하고 선택 표시를 해제합니다.
    public bool CommitText(SKPoint position, string content, Guid? annotationId = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        lock (_gate)
        {
            ThrowIfDisposed();
            CancelInteraction();
            var text = content.Trim();
            if (annotationId is not null)
            {
                if (Core.SelectedAnnotation is not TextAnnotation selected || selected.Id != annotationId) return false;
                Core.ChangeSelectedAnnotation(annotation =>
                {
                    var updated = (TextAnnotation)annotation;
                    updated.Text = text;
                    ShareXSceneRenderer.FitTextBounds(updated);
                });
            }
            else
            {
                if (string.IsNullOrWhiteSpace(text)) return false;
                var annotation = new TextAnnotation { StartPoint = Clamp(position), EndPoint = Clamp(position), StrokeWidth = 0 };
                ApplyOptions(annotation);
                annotation.Text = text;
                ShareXSceneRenderer.FitTextBounds(annotation);
                Core.AddAnnotation(annotation);
            }
            Core.Deselect();
            return true;
        }
    }

    // 네 방향의 여백을 합성 이미지에 추가하고 한 번의 실행 취소로 복원하도록 기록합니다.
    public bool ExpandCanvas(int left, int top, int right, int bottom)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (left < 0 || top < 0 || right < 0 || bottom < 0)
                throw new ArgumentOutOfRangeException(nameof(left), "확장 여백은 0 이상이어야 합니다.");
            if ((long)Width + left + right > 32768 || (long)Height + top + bottom > 32768)
                throw new ArgumentOutOfRangeException(nameof(left), "캔버스의 한 변은 최대 32768px입니다.");
            if (left == 0 && top == 0 && right == 0 && bottom == 0) return false;
            var effect = new ResizeCanvasImageEffect { Left = left, Top = top, Right = right, Bottom = bottom };
            ValidateEffectTargetSize(effect, Width, Height);
            CancelInteraction();
            return ApplyComposite(effect.Apply);
        }
    }

    // 선택된 UI 명령을 원본 이미지 조작과 단일 합성 이력에 연결합니다.
    public bool Execute(string uiId)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_pointerActive) CancelInteraction();
            ImageEffect? effect = uiId switch
            {
                "Rotate" => Text("Rotate.angle", "오른쪽 90°") switch
                {
                    "왼쪽 90°" => new Rotate90CCWImageEffect(),
                    "180°" => new Rotate180ImageEffect(),
                    _ => new Rotate90CWImageEffect()
                },
                "Flip" => Text("Flip.direction", "좌우") == "상하" ? new FlipVerticalImageEffect() : new FlipHorizontalImageEffect(),
                "Resize" => new ResizeImageEffect { Width = Integer("Resize.width", Width), Height = Integer("Resize.height", Height), MaintainAspectRatio = Text("Resize.ratio", "원본 비율 유지") != "자유" },
                "CanvasSize" => new ResizeCanvasImageEffect { Right = Integer("CanvasSize.width", Width) - Width, Bottom = Integer("CanvasSize.height", Height) - Height },
                "AutoCrop" => new AutoCropImageEffect { Tolerance = Integer("AutoCrop.tolerance", 10) },
                "Padding" => PaddingEffect(),
                "RoundedCorners" => new RoundedCornersImageEffect { CornerRadius = Integer("RoundedCorners.radius", 16) },
                "Shadow" => new ShadowImageEffect { Size = Integer("Shadow.blur", 24), Opacity = Number("Shadow.opacity", 40) },
                _ => null
            };
            if (effect != null)
            {
                ValidateEffectTargetSize(effect, Width, Height);
                return ApplyComposite(effect.Apply);
            }
            if (uiId == "Background") return ApplyComposite(DrawBackground);
            if (uiId == "Crop" && _region is { } crop && crop.Width >= 1 && crop.Height >= 1)
                return ApplyComposite(new CropImageEffect { X = (int)crop.Left, Y = (int)crop.Top, Width = (int)crop.Width, Height = (int)crop.Height }.Apply);
            if (uiId == "CutOut" && _region is { } cut && cut.Width >= 1 && cut.Height >= 1)
                return ApplyComposite(source => CutOut(source, cut));
            return false;
        }
    }

    // 합성한 임시 이미지만 조작에 전달하고 결과를 코어 이력에 한 번 저장합니다.
    private bool ApplyComposite(Func<SKBitmap, SKBitmap> operation)
    {
        using var composite = Render();
        bool applied = Core.ApplyImageOperation(_ =>
        {
            var result = operation(composite);
            return ReferenceEquals(result, composite) ? result.Copy() : result;
        }, true);
        if (applied) _region = null;
        return applied;
    }

    // 원본의 구간 제거 연산을 임시 코어에서 실행해 현재 주석을 먼저 합성합니다.
    private SKBitmap CutOut(SKBitmap source, SKRect cut)
    {
        using var editor = new EditorCore();
        editor.LoadImage(source.Copy());
        bool vertical = Text("CutOut.direction", "가로 구간") == "세로 구간";
        if (!editor.CutOut((int)(vertical ? cut.Left : cut.Top), (int)(vertical ? cut.Right : cut.Bottom), vertical))
            throw new InvalidOperationException("제거할 구간이 유효하지 않습니다.");
        return editor.SourceImage!.Copy();
    }

    // 네 방향에 같은 여백을 더하는 원본 효과를 구성합니다.
    private ResizeCanvasImageEffect PaddingEffect()
    {
        int padding = Integer("Padding.padding", 24);
        return new ResizeCanvasImageEffect { Top = padding, Bottom = padding, Left = padding, Right = padding };
    }

    // 배경 모드에 따라 투명도 또는 단색과 선형 그라데이션을 이미지 뒤에 합성합니다.
    private SKBitmap DrawBackground(SKBitmap source)
    {
        string mode = Text("Background.background", "단색");
        if (mode == "투명") return source.Copy();
        var output = new SKBitmap(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(output);
        var color = SKColor.Parse(Text("Background.color", Text("color", "#FFFFFFFF")));
        using var paint = new SKPaint { Color = color };
        if (mode == "그라데이션")
            paint.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(source.Width, source.Height),
                [color, SKColor.Parse(Text("Background.color2", "#FFFFFFFF"))], null, SKShaderTileMode.Clamp);
        canvas.DrawRect(new SKRect(0, 0, source.Width, source.Height), paint);
        canvas.DrawBitmap(source, 0, 0);
        paint.Shader?.Dispose();
        return output;
    }

    // 기존 삽입 호출은 원래 위치에서 원본 크기를 유지하는 합성 명령으로 연결합니다.
    public void InsertImage(byte[] png) => InsertImage(png, SKPoint.Empty);

    // 선택 주석을 독립 복제하여 세션 내부 클립보드에 보관합니다.
    public bool CopySelected()
    {
        lock (_gate)
        {
            if (Core.SelectedAnnotation == null) return false;
            (_copied as IDisposable)?.Dispose();
            _copied = Core.SelectedAnnotation.Clone();
            return true;
        }
    }

    // 진행 입력을 취소한 뒤 내부 클립보드 주석을 독립 복제하여 한 단계 이력에 추가합니다.
    public bool Paste()
    {
        lock (_gate)
        {
            if (_copied == null) return false;
            CancelInteraction();
            var annotation = _copied.Clone();
            annotation.Id = Guid.NewGuid();
            OffsetAnnotation(annotation, new SKPoint(16, 16));
            Core.AddAnnotation(annotation);
            Core.Select(annotation);
            return true;
        }
    }

    // 선택 이미지 삭제는 남은 사진 영역으로 캔버스를 맞추고 다른 주석은 기존 규칙으로 삭제합니다.
    public void DeleteSelected()
    {
        lock (_gate)
        {
            CancelInteraction();
            if (Core.SelectedAnnotation is ImageAnnotation image) ComposeImage(null, image.Id);
            else Core.DeleteSelected();
        }
    }

    // 선택 주석을 복제하여 독립 편집 가능한 항목을 만듭니다.
    public void DuplicateSelected() { lock (_gate) { if (CopySelected()) Paste(); } }

    // 선택 주석을 한 단계 앞으로 옮기고 원본 이력에 기록합니다.
    public void MoveSelectedForward() { lock (_gate) { ThrowIfDisposed(); CancelInteraction(); Core.BringForward(); } }

    // 선택 주석을 한 단계 뒤로 옮기고 원본 이력에 기록합니다.
    public void MoveSelectedBackward() { lock (_gate) { ThrowIfDisposed(); CancelInteraction(); Core.SendBackward(); } }

    // 선택 주석을 맨 앞으로 옮기고 원본 이력에 기록합니다.
    public void MoveSelectedToFront() { lock (_gate) { ThrowIfDisposed(); CancelInteraction(); Core.BringToFront(); } }

    // 선택 주석을 맨 뒤로 옮기고 원본 이력에 기록합니다.
    public void MoveSelectedToBack() { lock (_gate) { ThrowIfDisposed(); CancelInteraction(); Core.SendToBack(); } }

    // 미리보기용 스냅샷에 효과를 실행하고 취소되거나 오래된 결과를 폐기합니다.
    public Task<SKBitmap?> PreviewEffectAsync(ImageEffect effect, CancellationToken token) => RunEffectAsync(effect, false, token);

    // 명령과 동일한 실행 경로를 독립 세션에 적용하고 오래된 미리보기를 폐기합니다.
    public Task<SKBitmap?> PreviewCommandAsync(string uiId, CancellationToken token)
    {
        Dictionary<string, object> options;
        lock (_gate) { ThrowIfDisposed(); options = new(_options); }
        return RunImageWorkAsync(snapshot =>
        {
            using var preview = new ShareXEditorSession(snapshot.Copy());
            foreach (var option in options) preview._options[option.Key] = option.Value;
            return preview.Execute(uiId) ? preview.Render() : null;
        }, false, token);
    }

    // 비동기 효과 결과를 버전이 같은 세션에만 단일 이력으로 적용합니다.
    public async Task<bool> ApplyEffectAsync(ImageEffect effect, CancellationToken token)
    {
        using var result = await RunEffectAsync(effect, true, token);
        return result != null;
    }

    // 효과 계산은 독립 비트맵에서 수행하고 적용 시 버전 및 취소 상태를 다시 검사합니다.
    private Task<SKBitmap?> RunEffectAsync(ImageEffect effect, bool apply, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(effect);
        return RunImageWorkAsync(bitmap => effect is ImageEffectBase contextual
            ? contextual.Apply(bitmap, new ImageEffectContext(!apply, CancellationToken: token))
            : effect.Apply(bitmap), apply, token,
            (width, height) => ValidateEffectTargetSize(effect, width, height));
    }

    // 효과 작업은 하나씩 실행하고 대기 취소·버전 변경은 큰 이미지 복제 전에 검사합니다.
    private async Task<SKBitmap?> RunImageWorkAsync(Func<SKBitmap, SKBitmap?> operation, bool apply, CancellationToken token,
        Action<int, int>? validateSize = null)
    {
        long revision;
        lock (_gate) { ThrowIfDisposed(); token.ThrowIfCancellationRequested(); revision = Revision; }
        await _effectSlot.WaitAsync(token);
        SKBitmap? snapshot = null;
        SKBitmap? result = null;
        try
        {
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                if (_disposed || Revision != revision) return null;
                validateSize?.Invoke(Width, Height);
                snapshot = Render();
            }
            result = await Task.Run(() => operation(snapshot), token);
            if (result == null) return null;
            if (ReferenceEquals(result, snapshot)) result = snapshot.Copy();
            lock (_gate)
            {
                if (_disposed || token.IsCancellationRequested || Revision != revision) { result.Dispose(); return null; }
                if (apply && !Core.ApplyImageOperation(_ => result.Copy(), true)) { result.Dispose(); return null; }
                return result;
            }
        }
        catch { result?.Dispose(); throw; }
        finally { snapshot?.Dispose(); _effectSlot.Release(); }
    }

    // 주석 종류와 UI의 식별자 차이를 맞춥니다.
    private static string UiId(Annotation annotation) => annotation.ToolType == EditorTool.Freehand ? "Pen" : annotation.ToolType.ToString();

    // 선택된 원본 주석의 종류를 화면 도구 식별자로 반환합니다.
    public string? GetSelectedToolId() => Core.SelectedAnnotation is { } annotation ? UiId(annotation) : null;

    // 선택 주석의 실제 속성을 다음 속성 편집과 화면 입력값의 기준으로 동기화합니다.
    public void SyncSelectionOptions()
    {
        if (Core.SelectedAnnotation is not { } annotation) return;
        string id = UiId(annotation);
        _options["color"] = annotation.StrokeColor;
        _options["thickness"] = (double)annotation.StrokeWidth;
        if (annotation is RectangleAnnotation or EllipseAnnotation)
            _options[id + ".fill"] = SKColor.Parse(annotation.FillColor).Alpha == 0 ? "없음" : "단색";
        if (annotation is ArrowAnnotation arrow) _options["Arrow.arrowhead"] = arrow.Style == ArrowStyle.Double ? "양쪽에 표시" : "끝에 표시";
        if (annotation is TextAnnotation text)
        {
            _options["Text.text"] = text.Text; _options["fontSize"] = (double)text.FontSize;
            _options["Text.fontFamily"] = text.FontFamily; _options["Text.alignment"] = AlignmentLabel(text.HorizontalAlignment);
        }
        if (annotation is SpeechBalloonAnnotation balloon)
        {
            _options["SpeechBalloon.text"] = balloon.Text; _options["fontSize"] = (double)balloon.FontSize;
            _options["SpeechBalloon.fontFamily"] = balloon.FontFamily; _options["SpeechBalloon.alignment"] = AlignmentLabel(balloon.HorizontalAlignment);
        }
        if (annotation is NumberAnnotation number) { _options["Step.number"] = (double)number.Number; _options["fontSize"] = (double)number.FontSize; }
        if (annotation is HighlightAnnotation highlight) _options["Highlight.opacity"] = SKColor.Parse(highlight.FillColor).Alpha / 2.55d;
        if (annotation is BlurAnnotation blur) _options["Blur.strength"] = (double)blur.Amount;
        if (annotation is PixelateAnnotation pixelate) _options["Pixelate.blockSize"] = (double)pixelate.Amount;
        if (annotation is MagnifyAnnotation magnify) _options["Magnify.scale"] = (double)magnify.Amount;
        if (annotation is SpotlightAnnotation spotlight) _options["Spotlight.darkness"] = spotlight.DarkenOpacity / 2.55d;
        if (annotation is EmojiAnnotation emoji) { _options["Emoji.emoji"] = emoji.DisplayName; _options["Emoji.size"] = (double)emoji.GetBounds().Width; }
        if (annotation is CursorAnnotation cursor)
        {
            _options["Cursor.cursor"] = cursor.CursorType switch { CursorType.Hand => "손 모양", CursorType.IBeam => "텍스트 커서", _ => "화살표" };
            _options["Cursor.size"] = (double)cursor.GetBounds().Width;
        }
    }

    // 원본 정렬 값을 화면의 한국어 선택값으로 반환합니다.
    private static string AlignmentLabel(TextHorizontalAlignment alignment) => alignment switch
    { TextHorizontalAlignment.Center => "가운데", TextHorizontalAlignment.Right => "오른쪽", _ => "왼쪽" };

    // 복제 주석의 좌표와 자유곡선 및 꼬리 제어점을 함께 옮깁니다.
    private static void OffsetAnnotation(Annotation annotation, SKPoint delta)
    {
        annotation.StartPoint += delta;
        annotation.EndPoint += delta;
        if (annotation is IPointBasedAnnotation points)
            for (int i = 0; i < points.Points.Count; i++) points.Points[i] += delta;
        if (annotation is ArrowAnnotation arrow) arrow.CurvePoint += delta;
        if (annotation is LineAnnotation line) line.CurvePoint += delta;
        if (annotation is NumberAnnotation number) number.TailPoint += delta;
        if (annotation is SpeechBalloonAnnotation balloon) balloon.TailPoint += delta;
    }

    // 옵션을 문화권과 관계없이 숫자로 해석합니다.
    private float Number(string key, float fallback) => _options.TryGetValue(key, out var value) ? Convert.ToSingle(value, CultureInfo.InvariantCulture) : fallback;

    // 정수 옵션을 반올림해 읽습니다.
    private int Integer(string key, int fallback) => checked((int)Math.Round(Number(key, fallback)));

    // 문자열 옵션을 기본값과 함께 읽습니다.
    private string Text(string key, string fallback) => _options.TryGetValue(key, out var value) ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? fallback : fallback;

    // 포인터 위치를 원본 이미지 경계 안으로 제한합니다.
    private SKPoint Clamp(SKPoint point) => new(Math.Clamp(point.X, 0, Width), Math.Clamp(point.Y, 0, Height));

    // 자르기 입력을 선택한 종횡비 안에서 원본 경계에 맞춥니다.
    private SKPoint Constrain(SKPoint point)
    {
        if (ToolId != "Crop") return point;
        float ratio = Text("Crop.ratio", "자유") switch { "원본" => Width / (float)Height, "1:1" => 1, "16:9" => 16f / 9, "4:3" => 4f / 3, _ => 0 };
        if (ratio == 0) return point;
        float dx = point.X - _pressed.X, dy = point.Y - _pressed.Y;
        float width = Math.Min(Math.Abs(dx), Math.Abs(dy) * ratio);
        return new SKPoint(_pressed.X + Math.Sign(dx) * width, _pressed.Y + Math.Sign(dy) * width / ratio);
    }

    // 표시 옵션을 반영하되 새 텍스트는 일반 굵기·외곽선 없음으로 만들고 기존 외곽선은 보존합니다.
    private void ApplyOptions(Annotation annotation)
    {
        string id = UiId(annotation);
        annotation.StrokeColor = Text("color", "#FFEF4444");
        if (annotation is not TextAnnotation) annotation.StrokeWidth = Number("thickness", 4);
        if (annotation is RectangleAnnotation or EllipseAnnotation)
            annotation.FillColor = Text(id + ".fill", "없음") == "단색" ? annotation.StrokeColor : "#00000000";
        if (annotation is ArrowAnnotation arrow) arrow.Style = Text("Arrow.arrowhead", "끝에 표시") == "양쪽에 표시" ? ArrowStyle.Double : ArrowStyle.Classic;
        if (annotation is TextAnnotation text)
        {
            text.Text = Text("Text.text", "").Trim(); text.FontSize = Number("fontSize", 24); text.TextColor = annotation.StrokeColor;
            text.FontFamily = Text("Text.fontFamily", "Noto Sans KR");
            if (ReferenceEquals(Core.PendingAnnotation, text)) { text.IsBold = false; text.StrokeWidth = 0; }
            text.HorizontalAlignment = Alignment("Text.alignment");
        }
        if (annotation is SpeechBalloonAnnotation balloon)
        {
            balloon.Text = Text("SpeechBalloon.text", "").Trim(); balloon.FontSize = Number("fontSize", 24); balloon.TextColor = annotation.StrokeColor;
            balloon.FontFamily = Text("SpeechBalloon.fontFamily", "Noto Sans KR");
            if (ReferenceEquals(Core.PendingAnnotation, balloon)) balloon.IsBold = false;
            balloon.FillColor = "#FFFFFFFF"; balloon.HorizontalAlignment = Alignment("SpeechBalloon.alignment");
        }
        if (annotation is NumberAnnotation number)
        {
            number.FontSize = Number("fontSize", 24);
            if (!ReferenceEquals(Core.PendingAnnotation, number)) number.Number = Integer("Step.number", number.Number);
            number.FillColor = annotation.StrokeColor; Core.NumberCounter = number.Number + 1;
        }
        if (annotation is EmojiAnnotation emoji)
        {
            string choice = Text("Emoji.emoji", "미소");
            emoji.DisplayName = choice;
            emoji.SetImage(ShareXStickerRenderer.CreateEmojiBitmap(choice, Integer("Emoji.size", 48)));
            emoji.EndPoint = emoji.StartPoint + new SKPoint(Integer("Emoji.size", 48), Integer("Emoji.size", 48));
        }
        else if (annotation is CursorAnnotation cursor)
        {
            string choice = Text("Cursor.cursor", "화살표");
            cursor.CursorType = choice switch { "손 모양" => CursorType.Hand, "텍스트 커서" => CursorType.IBeam, _ => CursorType.Arrow };
            cursor.SetImage(ShareXStickerRenderer.CreateCursorBitmap(choice, Integer("Cursor.size", 48)));
            cursor.EndPoint = cursor.StartPoint + new SKPoint(Integer("Cursor.size", 48), Integer("Cursor.size", 48));
        }
        if (annotation is HighlightAnnotation highlight)
        {
            var color = SKColor.Parse(annotation.StrokeColor).WithAlpha((byte)Math.Clamp(Number("Highlight.opacity", 35) * 2.55f, 0, 255));
            highlight.FillColor = color.ToString();
        }
        if (annotation is BlurAnnotation blur) blur.Amount = Number("Blur.strength", 10);
        if (annotation is PixelateAnnotation pixelate) pixelate.Amount = Number("Pixelate.blockSize", 12);
        if (annotation is MagnifyAnnotation magnify) magnify.Amount = Number("Magnify.scale", 2);
        if (annotation is SpotlightAnnotation spotlight) spotlight.DarkenOpacity = (byte)Math.Clamp(Number("Spotlight.darkness", 60) * 2.55f, 0, 255);
        if (annotation is SmartEraserAnnotation eraser) eraser.StrokeWidth = 0;
        if (annotation is CutOutAnnotation cut) cut.IsVertical = Text("CutOut.direction", "가로 구간") == "세로 구간";
    }

    // 텍스트 정렬 UI를 원본 정렬 값으로 바꿉니다.
    private TextHorizontalAlignment Alignment(string key) => Text(key, "왼쪽") switch { "가운데" => TextHorizontalAlignment.Center, "오른쪽" => TextHorizontalAlignment.Right, _ => TextHorizontalAlignment.Left };

    // 해제된 세션에서 새 이미지 처리를 시작하지 못하게 합니다.
    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    // 디코딩 전 크기를 검사하여 과도한 이미지 메모리 할당을 차단합니다.
    private static SKBitmap DecodeValidatedImage(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream) ?? throw new ArgumentException("이미지를 해석할 수 없습니다.", nameof(bytes));
        ValidatePixelDimensions(codec.Info.Width, codec.Info.Height);
        return SKBitmap.Decode(codec) ?? throw new ArgumentException("이미지 픽셀을 해석할 수 없습니다.", nameof(bytes));
    }

    // 원본 효과와 동일한 결과 치수를 계산해 확대 비트맵을 만들기 전에 화소 수를 제한합니다.
    internal static void ValidateEffectTargetSize(ImageEffect effect, int sourceWidth, int sourceHeight)
    {
        long width = sourceWidth, height = sourceHeight;
        switch (effect)
        {
            case ResizeImageEffect resize:
                var target = ResizeImageEffect.ResolveTargetSize(sourceWidth, sourceHeight, resize.Width, resize.Height,
                    resize.MaintainAspectRatio, resize.AspectRatioAnchor);
                width = target.Width; height = target.Height;
                break;
            case ResizeCanvasImageEffect canvas:
                width += (long)canvas.Left + canvas.Right;
                height += (long)canvas.Top + canvas.Bottom;
                // 원본은 비양수 결과 크기에서 원본을 복제하므로 동일하게 원본 크기를 검증합니다.
                if (width <= 0 || height <= 0) { width = sourceWidth; height = sourceHeight; }
                break;
            case ShadowImageEffect { AutoResize: true } shadow:
                width += Math.Abs((long)shadow.OffsetX) + 2L * shadow.Size;
                height += Math.Abs((long)shadow.OffsetY) + 2L * shadow.Size;
                break;
        }
        ValidatePixelDimensions(width, height);
    }

    // 디코딩과 확대 명령에 공통으로 적용할 최대 이미지 화소 수를 검증합니다.
    internal static void ValidatePixelDimensions(long width, long height)
    {
        if (width <= 0 || height <= 0 || width > int.MaxValue || height > int.MaxValue || width * height > 64_000_000)
            throw new ArgumentOutOfRangeException(nameof(width), "이미지는 최대 6,400만 화소까지 지원합니다.");
    }

    // 공개 옵션 입력의 유한값과 UI 범위를 검사해 잘못된 크기 및 강도 적용을 막습니다.
    private static void ValidateOption(string key, object value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        (double minimum, double maximum)? limits = key switch
        {
            "thickness" => (1, 128), "fontSize" => (1, 512), "Step.number" => (1, 999),
            "Emoji.size" or "Cursor.size" => (8, 256), "Highlight.opacity" => (1, 100),
            "Blur.strength" => (1, 100), "Pixelate.blockSize" => (2, 100), "Magnify.scale" => (1, 10),
            "Spotlight.darkness" or "AutoCrop.tolerance" or "Shadow.blur" or "Shadow.opacity" => (0, 100),
            "Padding.padding" => (0, 512), "RoundedCorners.radius" => (0, 256),
            "BucketFill.tolerance" => (0, 255), "BucketFill.opacity" => (0, 100),
            "Resize.width" or "Resize.height" or "CanvasSize.width" or "CanvasSize.height" => (1, 32768),
            _ => null
        };
        if (limits is { } range)
        {
            double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (!double.IsFinite(number) || number < range.minimum || number > range.maximum)
                throw new ArgumentOutOfRangeException(nameof(value), $"{key} 값은 {range.minimum}~{range.maximum} 범위여야 합니다.");
        }
        if ((key == "color" || key.EndsWith(".color", StringComparison.Ordinal) || key.EndsWith(".color2", StringComparison.Ordinal)) &&
            !SKColor.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out _))
            throw new ArgumentException("색상 형식이 올바르지 않습니다.", nameof(value));
    }

    // 원본 이미지와 내부 클립보드 및 코어의 비관리 자원을 해제합니다.
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            CancelInteraction();
            _disposed = true;
            Core.InvalidateRequested -= OnChanged;
            Core.HistoryChanged -= OnChanged;
            Core.ImageChanged -= OnImageChanged;
            (_copied as IDisposable)?.Dispose();
            Core.Dispose();
            _original.Dispose();
        }
    }
}
