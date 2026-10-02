using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private readonly HashSet<Guid> _selectedPlacementIds = [];
    private bool _groupPreserveAspect = true;
    private bool _canvasSelectionFocus;
    private Point? _marqueeStart;
    private Point? _marqueeEnd;
    private HashSet<Guid>? _marqueeOriginal;
    private IReadOnlyCollection<Guid> SelectedPlacementIds => _selectedPlacementIds;
    private bool HasMultiplePlacementSelection => _selectedPlacementIds.Count > 1;

    // 현재 시각에 보이는 배치만 유지하고 타임라인 선택은 단일 선택으로 전환합니다.
    private void SyncPlacementSelection(bool singleSelection = false)
    {
        if (singleSelection && (_placementGesture is not null || _marqueeStart is not null)) CancelPlacementInteraction();
        var active = VideoTimelineLayout.GetActiveClips(_editor.Project, _editor.Project.Playhead).ToArray();
        var ids = active.Select(c => c.PlacementId).ToHashSet();
        if (singleSelection) { _selectedPlacementIds.Clear(); _canvasSelectionFocus = false; }
        _selectedPlacementIds.IntersectWith(ids);
        if (_placementGesture is { } gesture && !_selectedPlacementIds.SetEquals(gesture.Originals.Select(p => p.Id)))
            CancelPlacementInteraction();
        var primary = active.FirstOrDefault(c => c.Id == _selectedClip);
        if (primary is not null && _selectedPlacementIds.Count == 1 && !_selectedPlacementIds.Contains(primary.PlacementId))
            _selectedPlacementIds.Clear();
        if (primary is not null && (singleSelection || _selectedPlacementIds.Count == 0)) _selectedPlacementIds.Add(primary.PlacementId);
        if (_selectedPlacementIds.Count > 0 && (primary is null || !_selectedPlacementIds.Contains(primary.PlacementId)))
            _selectedClip = active.Last(c => _selectedPlacementIds.Contains(c.PlacementId)).Id;
    }

    // 객체 선택과 주 선택을 함께 비우고 준비 중인 제스처를 취소합니다.
    private void ClearPlacementSelection()
    {
        CancelPlacementInteraction();
        _selectedPlacementIds.Clear(); _selectedClip = null;
        RefreshComposition();
    }

    // 활성 선택을 원본 배치 목록으로 읽어 공유 배치가 중복 변환되지 않게 합니다.
    private VideoPlacement[] SelectedPlacements() => _editor.Project.Placements.Where(p => _selectedPlacementIds.Contains(p.Id)).ToArray();

    // 자르기는 실제 영상 경계, 일반 단일 선택과 복수 선택은 기존 배치 경계를 사용합니다.
    private VideoPlacement? SelectionBounds()
    {
        var selected = SelectedPlacements();
        return selected.Length == 0 ? null : selected.Length == 1 ? (_cropMode ? CropContentBounds(selected[0]) : selected[0]) : VideoPlacementGroupTransform.GetBounds(selected, _groupPreserveAspect);
    }

    // Shift 클릭한 활성 배치를 토글하고 남은 선택에서 주 객체를 결정합니다.
    private void TogglePlacementSelection(Guid placementId)
    {
        var active = VideoTimelineLayout.GetActiveClips(_editor.Project, _editor.Project.Playhead);
        if (!active.Any(c => c.PlacementId == placementId)) return;
        if (!_selectedPlacementIds.Add(placementId)) _selectedPlacementIds.Remove(placementId);
        _selectedClip = active.LastOrDefault(c => _selectedPlacementIds.Contains(c.PlacementId))?.Id;
        RefreshEditor();
    }

    // 사각 선택 시작 시의 선택을 보관하여 취소할 때 원래 상태로 복구합니다.
    private void BeginPlacementMarquee(Point point)
    {
        _player.Pause(); PlayButton.Content = "재생";
        _marqueeStart = _marqueeEnd = point;
        _marqueeOriginal = [.. _selectedPlacementIds];
    }

    // 화면 사각형과 겹치는 활성 배치를 기존 선택에 더합니다.
    private void UpdatePlacementMarquee(Point point)
    {
        if (_marqueeStart is not { } start || _marqueeOriginal is null) return;
        _marqueeEnd = point;
        var a = ScreenToWorld(start); var b = ScreenToWorld(point);
        var left = Math.Min(a.X, b.X); var top = Math.Min(a.Y, b.Y);
        var right = Math.Max(a.X, b.X); var bottom = Math.Max(a.Y, b.Y);
        _selectedPlacementIds.Clear(); _selectedPlacementIds.UnionWith(_marqueeOriginal);
        foreach (var clip in VideoTimelineLayout.GetActiveClips(_editor.Project, _editor.Project.Playhead))
        {
            var p = _editor.Project.Placements.First(p => p.Id == clip.PlacementId);
            if (p.X <= right && p.X + p.Width >= left && p.Y <= bottom && p.Y + p.Height >= top)
                _selectedPlacementIds.Add(p.Id);
        }
        _selectedClip = VideoTimelineLayout.GetActiveClips(_editor.Project, _editor.Project.Playhead)
            .LastOrDefault(c => _selectedPlacementIds.Contains(c.PlacementId))?.Id;
        RefreshEditor();
    }

    // 선택 드래그 영역을 화면 좌표에 표시합니다.
    private void DrawPlacementMarquee()
    {
        if (_marqueeStart is not { } a || _marqueeEnd is not { } b) return;
        var rectangle = new Rectangle { Width = Math.Abs(b.X - a.X), Height = Math.Abs(b.Y - a.Y),
            Stroke = new SolidColorBrush(Microsoft.UI.Colors.DeepSkyBlue), StrokeThickness = 1,
            Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(35, 0, 191, 255)), IsHitTestVisible = false };
        Canvas.SetLeft(rectangle, Math.Min(a.X, b.X)); Canvas.SetTop(rectangle, Math.Min(a.Y, b.Y));
        CompositionGuides.Children.Add(rectangle);
    }

    // 캔버스에 마지막으로 포커스를 둔 경우에만 현재 활성 배치를 모두 선택합니다.
    private bool SelectAllPlacements(DependencyObject? focused)
    {
        if (!_canvasSelectionFocus || _showingSource || (!ReferenceEquals(focused, EditorRoot) && !IsInside(focused, CompositionViewport))) return false;
        CancelEffectInteraction(); _selectedEffectId = null; _effectTool = null;
        _selectedPlacementIds.Clear();
        var active = VideoTimelineLayout.GetActiveClips(_editor.Project, _editor.Project.Playhead).ToArray();
        _selectedPlacementIds.UnionWith(active.Select(c => c.PlacementId));
        _selectedClip = active.LastOrDefault()?.Id;
        RefreshEditor();
        return true;
    }

    // 전체 배치를 검증한 뒤 하나의 실행 취소 항목으로 저장합니다.
    private async Task ApplyPlacementsAsync(IReadOnlyList<VideoPlacement> placements)
    {
        if (!_ready || _closed || _closing || _workspaceBusy) return;
        ValidatePlacementCanvas(placements);
        await CommitChangeAsync(_editor.UpdatePlacements(placements));
    }

    // 선택 외 배치를 보존한 후보 캔버스가 인코더 제한을 넘지 않는지 확인합니다.
    private void ValidatePlacementCanvas(IReadOnlyList<VideoPlacement> placements)
    {
        var replacements = placements.ToDictionary(p => p.Id);
        var project = _editor.Project;
        var candidate = new VideoTimelineProject(project.ProjectId, project.SchemaVersion, project.Settings, project.Clips,
            project.Playhead, project.PixelsPerSecond, project.Tracks,
            project.Placements.Select(p => replacements.GetValueOrDefault(p.Id, p)).ToArray(), project.CompositionView, project.Effects, project.EffectTracks, project.BackgroundColor, project.RetainedCanvasBounds, project.LayerOrder);
        EzShot.Infrastructure.VideoEditing.VideoTimelineMediaService.ValidateCanvasSize(candidate.CanvasBounds.Width, candidate.CanvasBounds.Height);
    }
}
