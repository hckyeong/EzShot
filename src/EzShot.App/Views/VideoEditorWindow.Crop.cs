using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private bool _cropMode;

    // 캔버스 자르기 버튼을 누를 때마다 자르기와 기본 크기 조절을 전환합니다.
    private void CropTool_Click(object sender, RoutedEventArgs args) => SetCropMode(CropToolButton.IsChecked == true);

    // 진행 중인 조작은 취소하고 컷 도구와 구분되는 단일 영상 자르기를 활성화합니다.
    private void SetCropMode(bool enabled)
    {
        if (enabled) { CancelEffectInteraction(); _effectTool = null; _selectedEffectId = null; RefreshEffects(); }
        enabled = enabled && _ready && !_showingSource && !HasMultiplePlacementSelection;
        var changed = _cropMode != enabled;
        _cropMode = enabled;
        CropToolButton.IsChecked = enabled;
        if (changed) CancelPlacementInteraction();
        if (enabled) { Timeline.RazorMode = false; RazorToolButton.IsChecked = false; }
        SelectToolButton.IsChecked = !enabled && !Timeline.RazorMode;
        RefreshComposition();
        if (enabled) StatusText.Text = "자르기: 테두리 손잡이로 영역 조절 · 바깥으로 늘려 복원 · Esc 또는 자르기 버튼으로 종료";
    }

    // 원본 보기와 복수 선택에서는 개별 영상의 자르기를 비활성화합니다.
    private void RefreshCropMode()
    {
        CropToolButton.IsEnabled = _ready && !_showingSource && !HasMultiplePlacementSelection;
        if (_cropMode && !CropToolButton.IsEnabled) SetCropMode(false);
        PlacementAspect.IsEnabled = !_cropMode;
    }

    // 이전 프로젝트의 여백을 제외한 실제 영상 위치를 자르기 좌표계로 사용합니다.
    private VideoPlacement CropContentBounds(VideoPlacement placement)
    {
        if (placement.Stretch) return placement;
        var clip = _editor.Project.Clips.First(c => c.PlacementId == placement.Id);
        if (!_displaySizes.TryGetValue(clip.AssetId, out var size)) return placement;
        return VideoTimelineLayout.GetContentBounds(placement, Math.Max(1, (int)Math.Round(size.Width)), Math.Max(1, (int)Math.Round(size.Height))) with { Stretch = true };
    }

    // 원본 전체의 고정 프레임은 확대하지 않고 현재 경계 안쪽만 표시합니다.
    private void PositionCropFrame(FrameworkElement image, VideoPlacement full, VideoPlacement visible)
    {
        PositionVisual(image, full.X, full.Y, full.Width, full.Height);
        var zoom = _editor.Project.CompositionView.Zoom;
        image.Clip = new RectangleGeometry { Rect = new Rect((visible.X - full.X) * zoom, (visible.Y - full.Y) * zoom,
            visible.Width * zoom, visible.Height * zoom) };
    }

    // 원본 한계 안에서 자르기·경계 스냅을 계산하고 그룹 확대·축소 경로와 분리합니다.
    private void UpdateCropGesture(PlacementGesture gesture, double dx, double dy, double zoom, bool centered, bool bypassSnap)
    {
        if (dx == 0 && dy == 0)
        {
            gesture.Current = gesture.Original;
            gesture.Currents = gesture.Originals;
            gesture.SnapResult = null;
        }
        else
        {
            var original = gesture.Original;
            var next = VideoPlacementCrop.Transform(original, gesture.Handle, dx, dy, centered);
            VideoPlacementSnapResult? snap = null;
            if (gesture.Snapping is { } snapping && (Math.Abs(dx) * zoom >= 2 || Math.Abs(dy) * zoom >= 2))
            {
                snap = snapping.SnapResize(original with { PreserveAspect = false }, next, gesture.Handle, zoom, centered: centered, bypass: bypassSnap);
                var cropped = VideoPlacementCrop.FromBounds(original, snap.Placement);
                if (Math.Abs(cropped.X - snap.Placement.X) > .000001 || Math.Abs(cropped.Y - snap.Placement.Y) > .000001 ||
                    Math.Abs(cropped.Width - snap.Placement.Width) > .000001 || Math.Abs(cropped.Height - snap.Placement.Height) > .000001) snap = null;
                next = cropped;
            }
            try { ValidatePlacementCanvas(next); }
            catch (ArgumentException error) { ShowOperationError(error); return; }
            gesture.Current = next;
            gesture.Currents = [next];
            gesture.SnapResult = snap;
        }
        if (_placementPrepared) RefreshComposition();
        else DrawCompositionGuides();
        QueueEffectDraft(CreateEffectPreviewProject(placements: _editor.Project.Placements.Select(p => gesture.Currents.FirstOrDefault(c => c.Id == p.Id) ?? p).ToArray()));
    }
}
