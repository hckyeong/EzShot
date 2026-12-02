using System.Text.Json;
using EzShot.Core.VideoEditing;
using EzShot.ImageEditing.ShareX.Rendering;
using EzShot.Infrastructure.VideoEditing;

namespace EzShot.DesktopHost;

internal sealed partial class DesktopVideoWorkspace
{
    private VideoPlacementSnapSession? _placementSnap;
    private Guid _placementSnapId;

    // HTML 이벤트를 기존 네이티브 타임라인 명령으로 연결합니다.
    private async Task EditAsync(JsonElement args, CancellationToken token)
    {
        var operation = String(args, "operation");
        var project = Editor.Project;
        var id = Id(args, "id");
        var at = Time(args, "at", project.Playhead);
        var primary = _selection.Primary;
        var selectedClips = _selection.SelectedClipIds;
        var selectedEffects = _selection.SelectedEffectIds;
        var changed = false;
        switch (operation)
        {
            case "select":
                var item = new TimelineSelectionItem(id, Flag(args, "effect"));
                var ordered = project.LayerOrder.Reverse().SelectMany(track =>
                    project.Clips.Where(c => c.TrackId == track).OrderBy(c => c.Start).Select(c => new TimelineSelectionItem(c.Id, false))
                    .Concat(project.Effects.Where(e => e.TrackId == track).OrderBy(e => e.Start).Select(e => new TimelineSelectionItem(e.Id, true)))).ToArray();
                if (!ordered.Contains(item)) throw new ArgumentException("선택할 타임라인 항목이 없습니다.");
                _selection.Select(item, ordered, Flag(args, "toggle"), Flag(args, "extend"));
                RecordSelection();
                return;
            case "clearSelection": _selection.Clear(); RecordSelection(); return;
            case "selectPlacements":
                var candidates = VideoTimelineLayout.GetActiveClips(project, at).Select(clip => clip.Id).ToHashSet();
                var desired = args.TryGetProperty("ids", out var requested)
                    ? requested.EnumerateArray().Select(item => item.GetGuid()).Where(candidates.Contains).ToArray()
                    : candidates.ToArray();
                if (Flag(args, "additive")) _selection.Union(desired, []);
                else _selection.Replace(desired, []);
                RecordSelection();
                return;
            case "selectAll":
                _selection.SelectAll(project.Clips.Select(c => c.Id), project.Effects.Select(e => e.Id)); RecordSelection(); return;
            case "seek":
                ApplyPlayhead(at);
                return;
            case "view":
                Editor.SetCompositionView(new(Number(args, "zoom", 1), Number(args, "offsetX"), Number(args, "offsetY")));
                await _store.SaveAsync(Editor.Project, token);
                return;
            case "timelineZoom":
                Editor.SetViewState(project.Playhead, Number(args, "pixelsPerSecond", project.PixelsPerSecond));
                await _store.SaveAsync(Editor.Project, token);
                return;
            case "undo": changed = RestoreSelection(false); break;
            case "redo": changed = RestoreSelection(true); break;
            case "copy":
            case "cut":
                _clipboard = Editor.CopySelection(selectedClips, selectedEffects);
                if (operation == "cut" && _clipboard is not null) changed = Editor.RemoveSelection(selectedClips, selectedEffects);
                break;
            case "paste":
                if (_clipboard is { } copied) changed = Editor.PasteSelection(copied, at);
                break;
            case "delete": changed = Editor.RemoveSelection(selectedClips, selectedEffects); break;
            case "split":
                changed = id != Guid.Empty
                    ? Flag(args, "effect") ? Editor.SplitEffect(id, at, Flag(args, "preserveTime")) : Editor.Split(at, id, Flag(args, "preserveTime"))
                    : selectedClips.Count + selectedEffects.Count == 0 ? Editor.Split(at) : Editor.SplitSelection(selectedClips, selectedEffects, at);
                break;
            case "speed": changed = Editor.SetClipsPlaybackSpeed(selectedClips, Number(args, "value")); break;
            case "duration": changed = Editor.SetClipsDuration(selectedClips, Number(args, "value")); break;
            case "move":
                var targetTrack = Id(args, "trackId");
                var layerIndex = NullableNumber(args, "layerIndex");
                if (Flag(args, "group") && primary is not null)
                    changed = Editor.MoveSelection(selectedClips, selectedEffects, Time(args, "delta"), checked((int)Number(args, "trackOffset")));
                else if (Flag(args, "effect"))
                    changed = layerIndex is { } effectLayer
                        ? Editor.MoveEffectToNewLayer(id, at, checked((int)effectLayer), Flag(args, "preserveTime"))
                        : Editor.MoveEffect(id, at, targetTrack == Guid.Empty ? null : targetTrack, preserveTime: Flag(args, "preserveTime"));
                else if (layerIndex is { } clipLayer)
                    changed = Editor.MoveToNewLayer(id, at, checked((int)clipLayer), Flag(args, "preserveTime"));
                else
                    changed = targetTrack == Guid.Empty ? Editor.Move(id, at) : Editor.Move(id, at, targetTrack);
                break;
            case "trim":
                if (Flag(args, "effect"))
                    changed = Editor.TrimEffect(id, Time(args, "start"), Time(args, "end"), Flag(args, "preserveTime"));
                else
                {
                    var clip = project.Clips.First(c => c.Id == id);
                    changed = Editor.Trim(id, Time(args, "start"), Time(args, "end"), FindAsset(clip.AssetId).Duration);
                }
                break;
            case "mute": changed = Editor.SetTrackMuted(id, Flag(args, "value")); break;
            case "visibility": changed = Editor.SetEffectTrackVisible(id, Flag(args, "value")); break;
            case "reorder": changed = Editor.ReorderLayer(id, checked((int)Number(args, "index"))); break;
            case "resize": changed = Editor.ResizeCanvas(checked((int)Number(args, "width")), checked((int)Number(args, "height"))); break;
            case "outputSettings": changed = Editor.SetSettings(project.Settings with
            {
                FrameRateNumerator = checked((int)Number(args, "fps", project.Settings.FrameRateNumerator)),
                FrameRateDenominator = checked((int)Number(args, "denominator", 1)),
                PlaybackSpeed = Number(args, "speed", project.Settings.PlaybackSpeed)
            }); break;
            case "background": changed = Editor.SetBackgroundColor(String(args, "color")); break;
            case "place":
                changed = Editor.UpdatePlacements(TransformPlacements(args).Placements);
                EndPlacementDrag();
                break;
            case "aspect": changed = Editor.UpdatePlacements(SelectedPlacements().Select(p => p with { PreserveAspect = Flag(args, "value") }).ToArray()); break;
            case "resetPlacement": changed = await ResetPlacementAsync(token); break;
            case "addEffect": changed = AddEffect(args); break;
            case "effectStyle":
                var effect = project.Effects.First(e => e.Id == id);
                changed = Editor.UpdateEffect(StyleEffect(effect, args));
                break;
            case "effectPlace":
                var moving = project.Effects.First(e => e.Id == id);
                changed = Editor.UpdateEffect(TransformEffect(moving, args));
                break;
            default: throw new ArgumentException("지원하지 않는 영상 편집 명령입니다.");
        }
        if (changed && operation is not ("undo" or "redo")) _sourceMode = false;
        await CommitAsync(changed, token);
    }

    // 표시 탭마다 재생 위치를 독립적으로 보존합니다.
    private void ApplyPlayhead(TimeSpan position)
    {
        var duration = VideoTimelineLayout.GetDuration(DisplayProject);
        position = TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, duration.Ticks));
        if (_sourceMode) _sourceTime = position;
        else { Editor.SetViewState(position, Editor.Project.PixelsPerSecond); _dirty = true; }
    }

    // 실행 취소·다시 실행 시 해당 상태의 선택 집합을 복원합니다.
    private bool RestoreSelection(bool redo)
    {
        RecordSelection();
        if (!(redo ? Editor.Redo() : Editor.Undo())) return false;
        if (_selectionHistory.TryGetValue(Editor.CurrentHistoryId, out var stored)) _selection.Restore(stored);
        else _selection.Clear();
        _sourceMode = false;
        return true;
    }

    // 선택한 클립이 공유하는 배치를 한 번씩 선택합니다.
    private VideoPlacement[] SelectedPlacements()
    {
        var ids = Editor.Project.Clips.Where(c => _selection.SelectedClipIds.Contains(c.Id)).Select(c => c.PlacementId).ToHashSet();
        return Editor.Project.Placements.Where(p => ids.Contains(p.Id)).ToArray();
    }

    // 변경 중 좌표를 기존 이동·크기·자르기·그룹·스냅 엔진의 결과로 반환합니다.
    private (IReadOnlyList<VideoPlacement> Placements, VideoPlacementSnapGuide? Vertical, VideoPlacementSnapGuide? Horizontal)
        TransformPlacements(JsonElement args)
    {
        var placements = SelectedPlacements();
        if (placements.Length == 0) throw new InvalidOperationException("선택한 영상 배치가 없습니다.");
        var handle = checked((int)Number(args, "handle", -1));
        var dx = Number(args, "dx");
        var dy = Number(args, "dy");
        var shift = Flag(args, "shift");
        var centered = Flag(args, "centered");
        var crop = Flag(args, "crop");
        var original = placements.Length == 1 ? placements[0] :
            VideoPlacementGroupTransform.GetBounds(placements, placements.All(p => p.PreserveAspect));
        if (crop)
        {
            if (placements.Length != 1 || handle < 0) throw new InvalidOperationException("자르기는 선택 영상의 손잡이에서 시작합니다.");
            return ([VideoPlacementCrop.Transform(original, handle, dx, dy, centered)], null, null);
        }
        var next = handle < 0 ? VideoPlacementResize.Move(original, dx, dy, shift) :
            VideoPlacementResize.Transform(original, handle, dx, dy, shift, centered);
        var enabled = Flag(args, "snap");
        VideoPlacementSnapGuide? vertical = null, horizontal = null;
        if (enabled)
        {
            if (_placementSnap is null || _placementSnapId != original.Id)
            {
                EndPlacementDrag();
                _placementSnap = new VideoPlacementSnapSession(Editor.Project, original.Id, placements.Select(p => p.Id).ToHashSet(), Editor.Project.Playhead);
                _placementSnapId = original.Id;
            }
            var zoom = Number(args, "zoom", 1);
            var result = handle < 0 ? _placementSnap.Snap(next, zoom, bypass: Flag(args, "bypass"))
                : _placementSnap.SnapResize(original, next, handle, zoom, shift, centered, Flag(args, "bypass"));
            next = result.Placement;
            vertical = result.VerticalGuide;
            horizontal = result.HorizontalGuide;
        }
        if (placements.Length == 1) return ([next], vertical, horizontal);
        next = VideoPlacementGroupTransform.ConstrainBounds(placements, original, next, handle, shift, centered);
        return (VideoPlacementGroupTransform.Apply(placements, original, next, handle >= 0), vertical, horizontal);
    }

    // 조작 미리보기에 스냅 좌표를 보내고 확정 전에는 이력을 변경하지 않습니다.
    private Task<HostResponse> PlacementDraftAsync(JsonElement args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = TransformPlacements(args);
        return Task.FromResult(new HostResponse(new { result.Placements, result.Vertical, result.Horizontal }));
    }

    // 조작이 끝나면 네이티브 스냅 목표 상태를 돌려줍니다.
    private void EndPlacementDrag()
    {
        _placementSnap?.Dispose();
        _placementSnap = null;
        _placementSnapId = Guid.Empty;
    }

    // 선택 영상의 원본 표시 비율을 복원하고 선택 위치는 그대로 둡니다.
    private async Task<bool> ResetPlacementAsync(CancellationToken token)
    {
        var items = new List<VideoPlacement>();
        foreach (var placement in SelectedPlacements())
        {
            var clip = Editor.Project.Clips.First(c => c.PlacementId == placement.Id);
            var size = await DisplaySizeAsync(FindAsset(clip.AssetId), token);
            items.Add(placement with { Width = size.Width, Height = size.Height, Crop = null, Stretch = false });
        }
        return items.Count != 0 && Editor.UpdatePlacements(items);
    }

    // 선택한 도형을 편집 시각의 독립 효과 레이어로 만들고 선택합니다.
    private bool AddEffect(JsonElement args)
    {
        var effect = DraftEffect(args, Guid.NewGuid(), Guid.NewGuid());
        var name = effect.Kind switch
        {
            VideoEffectKind.Rectangle => "사각형", VideoEffectKind.Ellipse => "원", VideoEffectKind.Line => "직선",
            VideoEffectKind.Arrow => "화살표", VideoEffectKind.Text => "텍스트", VideoEffectKind.Mosaic => "모자이크", _ => "흐림"
        };
        if (effect.Kind == VideoEffectKind.Text)
        {
            if (string.IsNullOrWhiteSpace(effect.Style.Text)) return false;
            effect = ShareXSceneRenderer.FitVideoEffectText(effect);
        }
        if (!Editor.AddEffect(effect, name)) return false;
        _selection.Replace([], [effect.Id]);
        return true;
    }

    // 확정과 초안에서 동일한 효과의 좌표와 시간을 만듭니다.
    private VideoEffect DraftEffect(JsonElement args, Guid id, Guid track)
    {
        var name = args.TryGetProperty("shape", out var shape) ? shape.GetString() : String(args, "kind");
        if (!Enum.TryParse<VideoEffectKind>(name, true, out var kind) || !Enum.IsDefined(kind))
            throw new ArgumentException("효과 종류가 올바르지 않습니다.");
        var start = Time(args, "start", Editor.Project.Playhead);
        var duration = Editor.Duration;
        var end = Time(args, "end", duration > start ? duration : start + TimeSpan.FromSeconds(3));
        return new VideoEffect(id, track, kind, start, end, Number(args, "x"), Number(args, "y"),
            Number(args, "width"), Number(args, "height"), ReadStyle(args, new VideoEffectStyle()),
            FlipX: Flag(args, "flipX"), FlipY: Flag(args, "flipY"));
    }

    // 효과의 초안과 확정에 같은 기존 조작 좌표를 적용합니다.
    private static VideoEffect TransformEffect(VideoEffect original, JsonElement args)
    {
        var basis = new VideoPlacement(original.Id, original.X, original.Y, original.Width, original.Height, false);
        var handle = checked((int)Number(args, "handle", -1));
        var placed = handle < 0
            ? VideoPlacementResize.Move(basis, Number(args, "dx"), Number(args, "dy"), Flag(args, "shift"))
            : VideoPlacementResize.Transform(basis, handle, Number(args, "dx"), Number(args, "dy"), Flag(args, "shift"), Flag(args, "centered"));
        return original with { X = placed.X, Y = placed.Y, Width = placed.Width, Height = placed.Height };
    }

    // ShareX의 기존 텍스트 측정으로 새 내용·글꼴·크기에 맞는 상자를 갱신합니다.
    private static VideoEffect StyleEffect(VideoEffect effect, JsonElement args)
    {
        var style = ReadStyle(args, effect.Style);
        var updated = effect with { Style = style };
        if (effect.Kind == VideoEffectKind.Text &&
            (style.Text != effect.Style.Text || style.FontFamily != effect.Style.FontFamily || style.FontSize != effect.Style.FontSize))
            return string.IsNullOrWhiteSpace(style.Text) ? effect : ShareXSceneRenderer.FitVideoEffectText(updated);
        return updated;
    }

    // 주어진 효과 옵션만 바꾸고 이전 색·글꼴·영역 설정은 보존합니다.
    private static VideoEffectStyle ReadStyle(JsonElement args, VideoEffectStyle basis)
    {
        if (!args.TryGetProperty("style", out var style)) return basis;
        return basis with
        {
            StrokeColor = ReadText(style, "strokeColor", basis.StrokeColor),
            FillColor = ReadText(style, "fillColor", basis.FillColor),
            StrokeWidth = Number(style, "strokeWidth", basis.StrokeWidth),
            Opacity = Number(style, "opacity", basis.Opacity),
            FontSize = Number(style, "fontSize", basis.FontSize),
            FontFamily = ReadText(style, "fontFamily", basis.FontFamily),
            Text = ReadText(style, "text", basis.Text),
            TextAlignment = ReadText(style, "textAlignment", basis.TextAlignment),
            Strength = Number(style, "strength", basis.Strength),
            EllipseMask = style.TryGetProperty("ellipseMask", out var ellipse) ? ellipse.GetBoolean() : basis.EllipseMask,
            ArrowAtStart = style.TryGetProperty("arrowAtStart", out var arrowStart) ? arrowStart.GetBoolean() : basis.ArrowAtStart,
            ArrowAtEnd = style.TryGetProperty("arrowAtEnd", out var arrowEnd) ? arrowEnd.GetBoolean() : basis.ArrowAtEnd
        };
    }

    // 선택적인 문자열 필드는 기존 값과 합칩니다.
    private static string ReadText(JsonElement args, string name, string fallback) =>
        args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? fallback : fallback;
}
