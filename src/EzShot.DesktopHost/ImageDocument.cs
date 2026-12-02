using System.Globalization;
using System.Text.Json;
using EzShot.App.Views;
using EzShot.ImageEditing.ShareX;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.DesktopHost;

internal readonly record struct ImagePoint(float X, float Y)
{
    // Skia 좌표를 구조화된 작은 JSON 값으로 옮깁니다.
    internal static ImagePoint From(SKPoint p) => new(p.X, p.Y);
}
internal readonly record struct ImageRect(float X, float Y, float Width, float Height)
{
    // 엔진의 사각 영역을 DOM 위치와 크기 형태로 전달합니다.
    internal static ImageRect From(SKRect bounds) => new(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
}

internal sealed partial class ImageDocument : IDisposable
{
    private sealed record InlineText(long Version, string Tool, SKPoint Point, Guid? Id, string Content, string Family, float FontSize, bool Bold);
    private sealed class ImageMove(ImageAnnotation annotation, SKPoint point)
    {
        internal readonly Guid Id = annotation.Id;
        internal readonly SKRect Bounds = annotation.GetBounds();
        internal readonly float Rotation = annotation.RotationAngle;
        internal readonly SKPoint Start = point;
        internal SKPoint Offset;
        internal ImageAlignmentResult Guides;
        internal bool Active;
    }
    internal readonly ShareXEditorSession Session;
    internal readonly byte[] Original;
    internal readonly Guid? Id;
    internal readonly string? SourcePath;
    internal readonly bool EmptyCanvas;
    internal long StoredVersion;
    internal double Zoom { get; private set; } = 1;
    internal bool ShowOriginal { get; private set; }
    private InlineText? _inline;
    private long _inlineVersion;
    private SKPoint _last;
    private SKPoint _selectionStart;
    private bool _pointerDown;
    private bool _choosingPixels;
    private List<SKPoint>? _selection;
    private PixelSelectionTransform? _pixels;
    private ImageMove? _move;
    private bool _disposed;

    // 원본과 현재 편집본을 구분하고 엔진의 변경 주석 타일 미리보기를 활성화합니다.
    internal ImageDocument(byte[] png, byte[]? edited, bool empty, Guid? id, string? sourcePath)
    {
        Original = png; EmptyCanvas = empty; Id = id; SourcePath = sourcePath;
        Session = new(png, edited, empty);
        Session.EnableAnnotationPreview();
        Session.SetOption("color", "#FFE5484D");
        StoredVersion = Session.ContentVersion;
    }

    // 화면에 필요한 옵션·경계·손잡이와 이력 상태만 JSON으로 반환합니다.
    internal object State(long generation)
    {
        var selected = Session.Core.SelectedAnnotation;
        var propertyTool = Session.ToolId == "Select" ? Session.GetSelectedToolId() ?? "Select" : Session.ToolId;
        if (selected is not null && !_pointerDown && _inline is null && _move is null) Session.SyncSelectionOptions();
        var handles = _pixels is { } pixels
            ? pixels.GetHandles(Zoom).Select(item => ImagePoint.From(item.Point)).ToArray()
            : Session.Core.GetSelectionHandles().Select(ImagePoint.From).ToArray();
        var options = ImageToolOptions.For(propertyTool, Session.Width, Session.Height).Select(parameter => parameter.Key)
            .Concat(["color", "thickness", "fontSize"]).Distinct().ToDictionary(key => key, Session.GetOption);
        return new
        {
            generation, id = Id, name = SourcePath is null ? null : Path.GetFileName(SourcePath),
            Session.Width, Session.Height, Session.Revision, Session.ContentVersion, Session.ToolId, propertyTool, options,
            Session.CanUndo, Session.CanRedo, Session.HasChanges, Session.IsAwaitingFirstImage, ShowOriginal,
            selection = selected is not null, handles = ShowOriginal || _move?.Active == true ? Array.Empty<ImagePoint>() : handles,
            pixelSelection = _selection?.Select(ImagePoint.From).ToArray(),
            pixelTransform = _pixels is not null,
            floating = _pixels is null ? null : new { bounds = ImageRect.From(_pixels.Bounds), _pixels.Rotation },
            region = Session.PreviewSelectionRegion is { } region ? ImageRect.From(region) : (ImageRect?)null,
            inline = _inline is { } text ? new { text.Version, text.Tool, point = ImagePoint.From(text.Point), text.Content, text.Family, text.FontSize, text.Bold } : null,
            move = _move?.Active == true ? new { offset = ImagePoint.From(_move.Offset), _move.Guides.Vertical, _move.Guides.Horizontal } : null,
            originalSize = ShowOriginal ? ImageFiles.Size(Original) : new SKSizeI(Session.Width, Session.Height)
        };
    }

    // 편집 도구 전환 전에 임시 픽셀을 확정하고 호환 도구의 선택 경계만 남깁니다.
    internal void SelectTool(string tool)
    {
        if (ImageEditorUiCatalog.FindTool(tool) is null) throw new ArgumentException("알 수 없는 이미지 도구입니다.");
        CommitPixels();
        var selection = tool is "Select" or "MarqueeSelection" or "LassoSelection" or "BucketFill" ? _selection : null;
        CancelInteraction();
        _selection = selection;
        Session.SelectTool(tool);
    }

    // 상단과 효과 패널에서 변경한 옵션의 도구 키와 값 종류를 검사해 엔진에 연결합니다.
    internal void SetOption(string key, JsonElement value)
    {
        var options = ImageToolOptions.For(Session.ToolId, Session.Width, Session.Height);
        var selected = Session.GetSelectedToolId();
        var definition = options.FirstOrDefault(item => item.Key == key)
            ?? (selected is null ? null : ImageToolOptions.For(selected, Session.Width, Session.Height).FirstOrDefault(item => item.Key == key))
            ?? ImageToolOptions.Common.FirstOrDefault(item => item.Key == key);
        if (definition is null) throw new ArgumentException("알 수 없는 이미지 도구 설정입니다.");
        Session.SetOption(key, definition.Read(value));
    }

    // 선택된 효과 입력을 하나의 이력으로 합치도록 엔진에 편집의 시작과 끝을 알립니다.
    internal void OptionInteraction(bool begin)
    {
        if (begin) Session.BeginAnnotationOptionInteraction();
        else Session.EndAnnotationOptionInteraction();
    }

    // 사용자 배율을 엔진 조작 거리와 픽셀 선택 거리의 기준으로 사용합니다.
    internal void SetZoom(double zoom)
    {
        if (!double.IsFinite(zoom) || zoom is < .005 or > 32) throw new ArgumentOutOfRangeException(nameof(zoom));
        Zoom = zoom;
        Session.SetInteractionScale(zoom);
    }

    // 원본 보기로 전환하기 전에 편집 중이던 결과를 확정합니다.
    internal void ToggleOriginal(bool active)
    {
        CommitPending();
        ShowOriginal = active;
    }

    // 표본 순서를 그대로 유지하고 낡은 편집기 세대의 입력은 호출자가 차단합니다.
    internal async Task PointerAsync(JsonElement events, CancellationToken token)
    {
        if (events.ValueKind != JsonValueKind.Array || events.GetArrayLength() > 4096) throw new ArgumentException("이미지 입력 묶음이 올바르지 않습니다.");
        if (ShowOriginal) return;
        foreach (var sample in events.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            var kind = ImageInput.String(sample, "kind");
            if (kind == "cancel") { CancelInteraction(); continue; }
            var point = ImageInput.Point(sample);
            bool shift = ImageInput.Flag(sample, "shift"), alt = ImageInput.Flag(sample, "alt");
            Session.SetInputModifiers(shift, alt);
            if (kind == "down") await PressAsync(point, alt, token);
            else if (kind == "move") Move(point, shift, alt);
            else if (kind == "up") Release(point, shift, alt);
            else if (kind == "double") BeginSelectedText();
            else throw new ArgumentException("알 수 없는 캔버스 입력입니다.");
        }
    }

    // 일반 도구에 앞서 채우기·선택 픽셀·글자 입력·이미지 이동을 시작합니다.
    private async Task PressAsync(SKPoint point, bool alt, CancellationToken token)
    {
        if (_inline is not null) return;
        if (Session.ToolId == "BucketFill")
        {
            if (alt) return;
            var key = Convert.ToString(Session.GetOption("BucketFill.color"), CultureInfo.InvariantCulture) ?? "#FFFFFFFF";
            var tolerance = (int)NumberOption("BucketFill.tolerance", 32);
            var opacity = NumberOption("BucketFill.opacity", 100);
            var contiguous = Convert.ToString(Session.GetOption("BucketFill.region"), CultureInfo.InvariantCulture) != "같은 색 전체";
            await Session.FillPixelsAsync(point, SKColor.Parse(key), tolerance, opacity, contiguous, _selection, token);
            return;
        }
        if (_pixels is { } pixels)
        {
            pixels.BeginDrag(point, Zoom);
            return;
        }
        if (Session.ToolId == "Select" && _selection is { Count: >= 3 })
        {
            using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
            path.AddPoly(_selection.ToArray(), true);
            if (path.Contains(point.X, point.Y))
            {
                BeginPixelTransform();
                _pixels?.BeginDrag(point, Zoom);
            }
            else ClearPixels();
            return;
        }
        if (Session.ToolId is "MarqueeSelection" or "LassoSelection")
        {
            Session.Core.Deselect();
            _selectionStart = Clamp(point);
            _selection = [_selectionStart];
            _choosingPixels = true;
            return;
        }
        if (Session.ToolId is "Text" or "SpeechBalloon" && !Session.CanInteractWithSelection(point))
        {
            BeginText(Clamp(point), null);
            return;
        }
        if (Session.ToolId == "Select" && Session.Core.GetImageMoveTarget(point) is { } image)
        {
            Session.Core.Select(image);
            _move = new(image, point);
            return;
        }
        _last = point;
        _pointerDown = true;
        Session.PointerPressed(point);
    }

    // 일반 주석·사각형과 올가미·픽셀 변형·이미지 정렬 미리보기를 각각 갱신합니다.
    private void Move(SKPoint point, bool shift, bool alt)
    {
        if (_move is { } moving)
        {
            var delta = point - moving.Start;
            if (!moving.Active && (Math.Abs(delta.X) + Math.Abs(delta.Y)) * Zoom < 6) return;
            moving.Active = true;
            if (shift) delta = Math.Abs(delta.X) >= Math.Abs(delta.Y) ? new(delta.X, 0) : new(0, delta.Y);
            var bounds = moving.Bounds;
            bounds.Offset(delta);
            var rotated = SKMatrix.CreateRotationDegrees(moving.Rotation, bounds.MidX, bounds.MidY).MapRect(bounds);
            moving.Guides = alt ? default : ImageAlignmentSnap.Snap(rotated, Session.GetImageAlignmentBounds(moving.Id), Zoom,
                !shift || delta.X != 0, !shift || delta.Y != 0);
            moving.Offset = delta + moving.Guides.Offset;
            return;
        }
        if (_pixels is { IsDragging: true } transform)
        {
            transform.UpdateDrag(point, shift, alt);
            return;
        }
        if (_choosingPixels)
        {
            point = Clamp(point);
            if (Session.ToolId == "MarqueeSelection")
            {
                var start = _selectionStart;
                var delta = point - start;
                if (shift)
                {
                    var edge = Math.Min(Math.Abs(delta.X), Math.Abs(delta.Y));
                    delta = new(Math.Sign(delta.X) * edge, Math.Sign(delta.Y) * edge);
                }
                if (alt) start = Clamp(start - delta);
                var end = Clamp(_selectionStart + delta);
                _selection = [start, new(end.X, start.Y), end, new(start.X, end.Y)];
            }
            else if (_selection is { Count: < 65535 } selection && (point - selection[^1]).Length >= 1 / Zoom) selection.Add(point);
            return;
        }
        if (_pointerDown) { _last = point; Session.PointerMoved(point); }
    }

    // 놓은 시점에만 이미지 자동 맞춤과 일반 그리기를 각각 한 이력으로 확정합니다.
    private void Release(SKPoint point, bool shift, bool alt)
    {
        Move(point, shift, alt);
        if (_move is { } moving)
        {
            _move = null;
            if (moving.Active) Session.MoveImage(moving.Id, new SKPoint(moving.Bounds.Left, moving.Bounds.Top) + moving.Offset);
        }
        if (_choosingPixels)
        {
            _choosingPixels = false;
            if (_selection is { Count: < 3 }) _selection = null;
        }
        _pixels?.EndDrag();
        if (!_pointerDown) return;
        _pointerDown = false;
        Session.PointerReleased(point);
    }

    // 이미지 좌표의 선택만 캔버스 경계로 제한합니다.
    private SKPoint Clamp(SKPoint point) => new(Math.Clamp(point.X, 0, Session.Width), Math.Clamp(point.Y, 0, Session.Height));

    // 더블클릭이 선택한 글자 주석의 실제 위치·속성을 인라인 입력에 전달합니다.
    private void BeginSelectedText()
    {
        if (Session.ToolId is not ("Select" or "Text" or "SpeechBalloon")) return;
        if (Session.Core.SelectedAnnotation is TextAnnotation or SpeechBalloonAnnotation)
        {
            var selected = Session.Core.SelectedAnnotation;
            BeginText(new(selected.GetBounds().Left, selected.GetBounds().Top), selected);
        }
    }

    // 새 주석은 빈 내용으로, 재편집은 현재 텍스트와 글꼴로 열립니다.
    private void BeginText(SKPoint point, Annotation? selected)
    {
        var tool = selected switch { TextAnnotation => "Text", SpeechBalloonAnnotation => "SpeechBalloon", _ => Session.ToolId };
        var content = selected switch { TextAnnotation text => text.Text, SpeechBalloonAnnotation balloon => balloon.Text, _ => "" };
        var family = selected switch
        {
            TextAnnotation text => text.FontFamily, SpeechBalloonAnnotation balloon => balloon.FontFamily,
            _ => Convert.ToString(Session.GetOption(tool + ".fontFamily"), CultureInfo.InvariantCulture) ?? "Noto Sans KR"
        };
        var size = selected switch
        {
            TextAnnotation text => text.FontSize, SpeechBalloonAnnotation balloon => balloon.FontSize, _ => (float)NumberOption("fontSize", 24)
        };
        var bold = selected switch { TextAnnotation text => text.IsBold, SpeechBalloonAnnotation balloon => balloon.IsBold, _ => false };
        _inline = new(++_inlineVersion, tool, point, selected?.Id, content, family, size, bold);
    }

    // 텍스트를 실제 글자 바운드와 함께 확정하고 이전 입력 버전의 이벤트를 무시합니다.
    internal void CommitText(JsonElement args)
    {
        if (_inline is not { } input || ImageInput.Integer(args, "version") != input.Version) return;
        var text = ImageInput.String(args, "text", 32768);
        _inline = null;
        if (input.Tool == "Text") Session.CommitText(input.Point, text, input.Id);
        else if (input.Id is { } id && Session.Core.SelectedAnnotation?.Id == id)
            Session.SetOption("SpeechBalloon.text", text);
        else if (input.Id is null && !string.IsNullOrWhiteSpace(text))
        {
            var width = Math.Clamp(ImageInput.Number(args, "width", 120), 1, Session.Width);
            var height = Math.Clamp(ImageInput.Number(args, "height", 36), 1, Session.Height);
            Session.SetOption("SpeechBalloon.text", text);
            Session.PointerPressed(input.Point);
            Session.PointerReleased(input.Point + new SKPoint((float)width, (float)height));
        }
        Session.Core.Deselect();
        Session.EndAnnotationOptionInteraction();
    }

    // 편집 명령은 실제 엔진 메서드나 기존 도구의 변형 명령에만 연결합니다.
    internal void Execute(string action)
    {
        switch (action)
        {
            case "undo": CancelInteraction(); Session.Undo(); break;
            case "redo": CancelInteraction(); Session.Redo(); break;
            case "reset": CancelInteraction(); Session.Reset(); break;
            case "cancel": CancelInteraction(); break;
            case "deselect": Session.Core.Deselect(); break;
            case "duplicate": Session.DuplicateSelected(); break;
            case "delete": DeleteSelection(); break;
            case "forward": Session.MoveSelectedForward(); break;
            case "backward": Session.MoveSelectedBackward(); break;
            case "front": Session.MoveSelectedToFront(); break;
            case "back": Session.MoveSelectedToBack(); break;
            case "pixelTransform": BeginPixelTransform(); break;
            case "pixelApply": CommitPixels(); break;
            case "pixelCancel": ClearPixels(); break;
            case "Crop" or "CutOut" or "Rotate" or "Flip" or "Resize" or "CanvasSize" or "AutoCrop":
                CommitPixels();
                Session.Execute(action);
                break;
            default: throw new ArgumentException("알 수 없는 이미지 편집 명령입니다.");
        }
    }

    // 방향키의 픽셀 이동량을 선택한 객체 또는 분리 픽셀에 전달합니다.
    internal void Nudge(SKPoint delta)
    {
        if (_pixels is { } pixels) pixels.Nudge(delta);
        else if (Session.Core.SelectedAnnotation is ImageAnnotation image)
        {
            var bounds = image.GetBounds();
            Session.MoveImage(image.Id, new SKPoint(bounds.Left, bounds.Top) + delta);
        }
        else Session.NudgeSelected(delta);
    }

    // 선택 픽셀의 자유 변형은 ShareX가 정지 배경과 투명 전경을 분리합니다.
    private void BeginPixelTransform()
    {
        if (_pixels is not null) return;
        if (_selection is not { Count: >= 3 } points || _choosingPixels)
            throw new InvalidOperationException("사각형 선택(M) 또는 올가미(L)로 영역을 먼저 선택하세요.");
        _pixels = Session.BeginPixelTransform(points);
    }

    // 최종 이미지 저장 전에 진행 중 입력을 한 번 완료합니다.
    internal void CommitPending()
    {
        if (_pointerDown) Release(_last, false, false);
        CommitPixels();
        Session.EndAnnotationOptionInteraction();
    }

    // 픽셀 변형을 확정해 하나의 실행 취소 항목으로 기록합니다.
    private void CommitPixels()
    {
        if (_pixels is not { } transform) return;
        Session.CommitPixelTransform(transform);
        ClearPixels();
    }

    // 선택 경계와 소유 비트맵을 함께 해제합니다.
    private void ClearPixels()
    {
        _choosingPixels = false;
        _selection = null;
        _pixels?.Dispose();
        _pixels = null;
    }

    // 픽셀 변형이나 선택의 삭제를 도형 삭제보다 우선 처리합니다.
    private void DeleteSelection()
    {
        if (_pixels is { } transform) Session.DeletePixelTransform(transform);
        else if (_selection is { Count: >= 3 } points) Session.DeletePixelSelection(points);
        else Session.DeleteSelected();
        ClearPixels();
    }

    // 취소된 UI 동작에 맺힌 엔진 미리보기 자원을 해제합니다.
    private void CancelInteraction()
    {
        _inline = null;
        _move = null;
        _pointerDown = false;
        ClearPixels();
        Session.CancelInteraction();
    }

    // 선택 영역 복사와 전체 원본·합성 이미지 복사를 기존 우선순위로 처리합니다.
    internal byte[] Copy(bool all)
    {
        if (!all && !ShowOriginal)
        {
            if (_pixels is { } pixels) return pixels.CopyPixelsPng();
            if (_selection is { Count: >= 3 } points) return Session.CopyPixelSelection(points);
        }
        return Output();
    }

    // 저장 결과에는 미완성 변형을 확정하고 원본 보기의 선택을 반영합니다.
    internal byte[] Output()
    {
        CommitPending();
        return ShowOriginal ? Original : Session.RenderPng();
    }

    // 여러 원본의 가운데 배치와 확장 오프셋을 유지하고 첫 그림 자동 맞춤은 엔진이 결정합니다.
    internal void Insert(IReadOnlyList<byte[]> images, SKPoint? at)
    {
        if (ShowOriginal) throw new InvalidOperationException("원본 보기에서 벗어난 뒤 이미지를 삽입하세요.");
        if (images.Count == 0) throw new InvalidOperationException("클립보드에 붙여넣을 이미지가 없습니다.");
        var sizes = images.Select(ImageFiles.Size).ToArray();
        bool firstImage = Session.IsAwaitingFirstImage;
        int width = firstImage ? sizes[0].Width : Session.Width, height = firstImage ? sizes[0].Height : Session.Height;
        CommitPending();
        var anchor = SKPoint.Empty;
        for (int i = 0; i < images.Count; i++)
        {
            var size = sizes[i];
            var offset = (float)(24 * i / Zoom);
            var target = at ?? new SKPoint(MathF.Floor((width - size.Width) / 2f), MathF.Floor((height - size.Height) / 2f));
            var position = target + new SKPoint(offset, offset) + anchor;
            if (at.HasValue && !firstImage)
            {
                var rect = new SKRect(position.X, position.Y, position.X + size.Width, position.Y + size.Height);
                position += ImageAlignmentSnap.Snap(rect, Session.GetImageAlignmentBounds(), Zoom).Offset;
            }
            anchor += Session.InsertImage(images[i], position);
        }
        var inserted = Session.Core.SelectedAnnotation;
        SelectTool("Select");
        if (inserted is not null) Session.Core.Select(inserted);
    }

    // 현재 표시 중인 합성 결과의 알파를 포함한 원본 픽셀 색을 읽습니다.
    internal string Sample(SKPoint point)
    {
        using var bitmap = ShowOriginal ? SKBitmap.Decode(Original) : Session.Render();
        int x = (int)MathF.Floor(point.X), y = (int)MathF.Floor(point.Y);
        if (x < 0 || y < 0 || x >= bitmap.Width || y >= bitmap.Height) throw new ArgumentException("이미지 안의 색을 선택하세요.");
        var color = bitmap.GetPixel(x, y);
        return FormattableString.Invariant($"#{color.Alpha:X2}{color.Red:X2}{color.Green:X2}{color.Blue:X2}");
    }

    // 숫자가 설정되지 않은 옵션은 원래 도구의 기본값을 사용합니다.
    private double NumberOption(string key, double fallback) => Session.GetOption(key) is { } value
        ? Convert.ToDouble(value, CultureInfo.InvariantCulture) : fallback;

    // 링커에 넘긴 비트맵과 세션의 이력·픽셀 변형 자원을 해제합니다.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ClearPixels();
        ClearPreview();
        Session.Dispose();
    }
}
