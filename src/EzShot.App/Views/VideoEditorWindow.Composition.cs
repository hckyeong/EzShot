using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Recording;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using SkiaSharp;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Media.Editing;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private readonly Dictionary<Guid, (double Width, double Height)> _displaySizes = [];
    private readonly List<(Image Image, VideoPlacement Bounds, bool Selected)> _frozenLayers = [];
    private bool _compositionInitialized;
    private PlacementGesture? _placementGesture;
    private Point? _panStart;
    private VideoCompositionView? _panView;
    private Guid? _draggedAsset;
    private bool _placementPrepared;
    private bool _placementReleasePending;
    private Guid? _shiftPlacementToggle;
    private bool _shiftPlacementDragged;

    private sealed record PlacementGesture(VideoPlacement Original, Point Start, int Handle)
    {
        public VideoPlacement Current { get; set; } = Original;
        public IReadOnlyList<VideoPlacement> Originals { get; init; } = [];
        public IReadOnlyList<VideoPlacement> Currents { get; set; } = [];
        public VideoPlacementSnapSession? Snapping { get; init; }
        public VideoPlacementSnapResult? SnapResult { get; set; }
        public bool IsCropping { get; init; }
    }

    // XAML 생성 후 영상 배치 화면을 갱신할 수 있도록 준비 상태를 설정합니다.
    private void InitializeComposition() => _compositionInitialized = true;

    // 실제 원본에서 방향과 픽셀 종횡비가 반영된 표시 크기를 한 번 읽습니다.
    private async Task<(double Width, double Height)> GetDisplaySizeAsync(VideoAsset asset)
    {
        if (_displaySizes.TryGetValue(asset.Id, out var size)) return size;
        using var lease = _library.AcquireLease(asset.Id);
        var probe = new FfmpegMediaMetadataProbe();
        var metadata = string.Equals(System.IO.Path.GetExtension(asset.VideoPath), ".mkv", StringComparison.OrdinalIgnoreCase)
            ? await probe.ReadRecordingAsync(asset.VideoPath, _lifetime.Token)
            : await probe.ReadAsync(asset.VideoPath, _lifetime.Token);
        size = (metadata.DisplayWidth, metadata.DisplayHeight);
        _displaySizes[asset.Id] = size;
        return size;
    }

    // 선택 클립이 공유하는 화면 배치를 반환합니다.
    private VideoPlacement? SelectedPlacement() => _editor.Project.Clips.FirstOrDefault(c => c.Id == _selectedClip) is { } clip
        ? _editor.Project.Placements.FirstOrDefault(p => p.Id == clip.PlacementId) : null;

    // 원점이 바뀌어도 기존 세계 좌표를 같은 화면 위치로 변환합니다.
    private Point WorldToScreen(double x, double y)
    {
        var view = _editor.Project.CompositionView;
        return new(x * view.Zoom + view.OffsetX, y * view.Zoom + view.OffsetY);
    }

    // 화면 배율과 이동만 한 번 역변환해 영상 픽셀 좌표를 얻습니다.
    private Point ScreenToWorld(Point point)
    {
        var view = _editor.Project.CompositionView;
        return new((point.X - view.OffsetX) / view.Zoom, (point.Y - view.OffsetY) / view.Zoom);
    }

    // 영상과 정지 자료를 같은 좌표 변환으로 배치합니다.
    private void PositionVisual(FrameworkElement element, double x, double y, double width, double height)
    {
        var point = WorldToScreen(x, y);
        Canvas.SetLeft(element, point.X); Canvas.SetTop(element, point.Y);
        element.Width = Math.Max(.1, width * _editor.Project.CompositionView.Zoom);
        element.Height = Math.Max(.1, height * _editor.Project.CompositionView.Zoom);
    }

    // 사용자 배율을 유지하며 자르기 중에는 원본 프레임의 표시 경계만 갱신합니다.
    private void RefreshComposition()
    {
        if (!_compositionInitialized || _closed) return;
        SyncPlacementSelection();
        var project = _editor.Project;
        var bounds = project.CanvasBounds;
        CompositionViewport.Clip = new RectangleGeometry { Rect = new(0, 0, Math.Max(0, CompositionViewport.ActualWidth), Math.Max(0, CompositionViewport.ActualHeight)) };
        if (_showingSource)
        {
            Canvas.SetLeft(PlayerElement, 0); Canvas.SetTop(PlayerElement, 0);
            PlayerElement.Width = Math.Max(1, CompositionViewport.ActualWidth);
            PlayerElement.Height = Math.Max(1, CompositionViewport.ActualHeight);
            PlayerElement.Stretch = Stretch.Uniform;
        }
        else
        {
            PlayerElement.Stretch = Stretch.Fill;
            if (_panStart is null || InteractionSurface.Visibility == Visibility.Visible)
                PositionVisual(PlayerElement, bounds.X, bounds.Y, bounds.Width, bounds.Height);
        }
        CanvasSizeText.Text = !project.HasContent ? "빈 캔버스" : $"캔버스 {bounds.Width} × {bounds.Height} px";
        RefreshStillPreviewTransform();
        RefreshInteractionTransform();
        foreach (var layer in _frozenLayers)
        {
            if (layer.Selected && _placementGesture is { IsCropping: true } cropGesture)
            {
                PositionCropFrame(layer.Image, layer.Bounds, cropGesture.Current);
                continue;
            }
            var placement = layer.Selected && _placementGesture is { } gesture
                ? gesture.Currents.FirstOrDefault(p => p.Id == layer.Bounds.Id) ?? layer.Bounds : layer.Bounds;
            PositionVisual(layer.Image, placement.X, placement.Y, placement.Width, placement.Height);
        }
        DrawCompositionGuides();
        RefreshEffectGuides();
        RefreshPlacementOptions();
    }

    // 선택선·손잡이·정렬선을 표시하고 자르기는 별도 색상과 원본 전체 경계로 구분합니다.
    private void DrawCompositionGuides()
    {
        BeginGuideUpdate(CompositionGuides); _compositionGuideIndex = 0;
        try
        {
        if (_showingSource || (!HasActiveCanvasInteraction && _stillTargetFrame >= 0 && _stoppedPlaybackPause is not null &&
            _frameCoordinator is { } coordinator && !IsLatestStillPresented(coordinator))) return;
        var project = HasActiveCanvasInteraction ? _interactionPresentedProject ?? _editor.Project : _editor.Project;
        var bounds = project.CanvasBounds;
        if (_placementGesture is not null)
        {
            CanvasSizeText.Text = $"예상 {bounds.Width} × {bounds.Height} px";
        }
        if (bounds.Width > 0) AddGuide(bounds.X, bounds.Y, bounds.Width, bounds.Height, false);
        PositionVisual(CompositionFrozenBackdrop, bounds.X, bounds.Y, bounds.Width, bounds.Height);
        UpdatePlacementMarqueeGuide();
        var members = project.Placements.Where(p => _selectedPlacementIds.Contains(p.Id)).ToArray();
        var selected = members.Length == 0 ? null : members.Length == 1
            ? (_cropMode ? CropContentBounds(members[0]) : members[0])
            : VideoPlacementGroupTransform.GetBounds(members, _groupPreserveAspect);
        if (selected is null || !VideoTimelineLayout.GetActiveClips(project, project.Playhead).Any(c => c.PlacementId == selected.Id)) return;
        if (_cropMode && selected.Crop is not null)
        {
            var full = VideoPlacementCrop.GetFullBounds(selected);
            AddGuide(full.X, full.Y, full.Width, full.Height, false);
        }
        if (HasMultiplePlacementSelection)
        {
            foreach (var member in members)
            {
                var outline = GuideShape<Rectangle>(CompositionGuides, "member:" + member.Id);
                GuideStroke(outline, Microsoft.UI.Colors.DeepSkyBlue);
                outline.StrokeThickness = 1; outline.Tag = "PlacementMemberOutline";
                PositionVisual(outline, member.X, member.Y, member.Width, member.Height);
            }
        }
        AddGuide(selected.X, selected.Y, selected.Width, selected.Height, true);
        for (var index = 0; index < VideoPlacementResize.HandleCount; index++)
        {
            var (x, y) = VideoPlacementResize.GetHandlePosition(selected, index);
            var point = WorldToScreen(x, y);
            var handle = GuideShape<Rectangle>(CompositionGuides, "handle:" + index);
            handle.Width = 9; handle.Height = 9; handle.Fill ??= new SolidColorBrush(Microsoft.UI.Colors.White);
            GuideStroke(handle, _cropMode ? Microsoft.UI.Colors.Orange : Microsoft.UI.Colors.DeepSkyBlue);
            handle.StrokeThickness = 1; handle.Tag = "PlacementResizeHandle";
            Canvas.SetLeft(handle, point.X - 4.5); Canvas.SetTop(handle, point.Y - 4.5);
        }
        if (_placementGesture?.SnapResult is { } snap)
        {
            if (snap.VerticalGuide is { } vertical) AddSnapGuide(vertical, true);
            if (snap.HorizontalGuide is { } horizontal) AddSnapGuide(horizontal, false);
        }
        }
        finally { EndGuideUpdate(CompositionGuides); }
    }

    // 화면 배율과 무관하게 얇은 점선으로 현재 흡착된 기준을 표시합니다.
    private void AddSnapGuide(VideoPlacementSnapGuide guide, bool vertical)
    {
        var start = vertical ? WorldToScreen(guide.Position, guide.Start) : WorldToScreen(guide.Start, guide.Position);
        var end = vertical ? WorldToScreen(guide.Position, guide.End) : WorldToScreen(guide.End, guide.Position);
        var line = GuideShape<Line>(CompositionGuides, vertical ? "snap:vertical" : "snap:horizontal");
        line.X1 = start.X; line.Y1 = start.Y; line.X2 = end.X; line.Y2 = end.Y;
        GuideStroke(line, Microsoft.UI.Colors.DeepSkyBlue); line.StrokeThickness = 1;
        if (line.StrokeDashArray is null || line.StrokeDashArray.Count == 0) line.StrokeDashArray = new DoubleCollection { 4, 3 };
        line.Tag = "PlacementSnapGuide";
    }

    // 캔버스 경계와 선택 사각형을 표시하고 자르기 선택은 주황색으로 구분합니다.
    private void AddGuide(double x, double y, double width, double height, bool selected)
    {
        var rectangle = GuideShape<Rectangle>(CompositionGuides, selected ? "selection" : "bounds:" + _compositionGuideIndex++);
        GuideStroke(rectangle, selected ? (_cropMode ? Microsoft.UI.Colors.Orange : Microsoft.UI.Colors.DeepSkyBlue) : Windows.UI.Color.FromArgb(255, 110, 110, 110));
        rectangle.StrokeThickness = selected ? 2 : 1;
        PositionVisual(rectangle, x, y, width, height);
    }

    // 선택 영상의 비율 옵션과 자르기 사용 가능 여부를 동기화합니다.
    private void RefreshPlacementOptions()
    {
        RefreshCropMode();
        var placement = _placementGesture?.Current ?? SelectionBounds();
        PlacementOptions.Visibility = placement is not null && !_showingSource ? Visibility.Visible : Visibility.Collapsed;
        if (placement is not null) PlacementAspect.IsChecked = placement.PreserveAspect;
    }

    // 배치를 한 번 저장하고 합성 재생을 갱신하며 테두리 손잡이 조작을 안내합니다.
    private async Task ApplyPlacementAsync(VideoPlacement placement)
    {
        if (!_ready || _closed || _closing || _workspaceBusy) return;
        ValidatePlacementCanvas(placement);
        var changed = _editor.UpdatePlacement(placement);
        if (!changed) { StatusText.Text = "선택한 영상을 드래그해 이동하거나 테두리 손잡이로 크기를 조절하세요."; return; }
        await CommitChangeAsync(changed);
    }

    // 인코더가 처리할 수 없는 합집합은 편집 기록과 저장 파일을 바꾸기 전에 거부합니다.
    private void ValidatePlacementCanvas(VideoPlacement placement)
    {
        var project = _editor.Project;
        var candidate = new VideoTimelineProject(project.ProjectId, project.SchemaVersion, project.Settings, project.Clips,
            project.Playhead, project.PixelsPerSecond, project.Tracks,
            project.Placements.Select(p => p.Id == placement.Id ? placement : p).ToArray(), project.CompositionView, project.Effects, project.EffectTracks, project.BackgroundColor, project.RetainedCanvasBounds, project.LayerOrder);
        EzShot.Infrastructure.VideoEditing.VideoTimelineMediaService.ValidateCanvasSize(candidate.CanvasBounds.Width, candidate.CanvasBounds.Height);
    }

    // 비율 잠금 변경을 해당 배치의 실행 취소 이력에 기록합니다.
    private async void PlacementAspect_Click(object sender, RoutedEventArgs args)
    {
        var enabled = PlacementAspect.IsChecked == true;
        if (_rememberPreferences) EzShot.App.Services.AppServices.ChangePreferences(p => p with { PreserveAspect = enabled });
        if (HasMultiplePlacementSelection) { _groupPreserveAspect = PlacementAspect.IsChecked == true; return; }
        if (SelectedPlacement() is { } placement)
            await RunEditAsync(() => _editor.UpdatePlacement(placement with { PreserveAspect = PlacementAspect.IsChecked == true }));
    }

    // 자르기 영역은 유지하면서 선택 영상의 보이는 부분을 원본 픽셀 크기로 되돌립니다.
    private async void PlacementReset_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            if (HasMultiplePlacementSelection || SelectedPlacement() is not { } placement) return;
            var clip = _editor.Project.Clips.First(c => c.PlacementId == placement.Id);
            var size = await GetDisplaySizeAsync(FindAsset(clip.AssetId)!);
            var crop = placement.Crop ?? new();
            await ApplyPlacementAsync(placement with { Width = size.Width * (crop.Right - crop.Left), Height = size.Height * (crop.Bottom - crop.Top), Stretch = true });
        }
        catch (Exception error) { ShowOperationError(error); }
    }

    // 창 크기가 바뀌면 클리핑 영역만 갱신하고 배율을 유지합니다.
    private void CompositionViewport_SizeChanged(object sender, SizeChangedEventArgs args) => RefreshComposition();
    // 명시적인 화면 맞춤은 전체 바운드를 여백 안에 배치합니다.
    private async void CompositionFit_Click(object sender, RoutedEventArgs args) { FitComposition(); await SaveCompositionViewAsync(); }
    // 전체 캔버스를 편집 영역 안에 중앙 정렬합니다.
    private void FitComposition()
    {
        var bounds = _editor.Project.CanvasBounds;
        if (bounds.Width == 0 || CompositionViewport.ActualWidth <= 0) return;
        var zoom = Math.Clamp(Math.Min((CompositionViewport.ActualWidth - 48) / bounds.Width, (CompositionViewport.ActualHeight - 48) / bounds.Height), .01, 8);
        _editor.SetCompositionView(new(zoom, (CompositionViewport.ActualWidth - bounds.Width * zoom) / 2 - bounds.X * zoom,
            (CompositionViewport.ActualHeight - bounds.Height * zoom) / 2 - bounds.Y * zoom));
        RefreshComposition();
    }
    // 화면 중심을 유지하며 보기 배율만 줄입니다.
    private async void CompositionZoomOut_Click(object sender, RoutedEventArgs args) { ZoomComposition(1 / 1.25, new(CompositionViewport.ActualWidth / 2, CompositionViewport.ActualHeight / 2)); await SaveCompositionViewAsync(); }
    // 화면 중심을 유지하며 보기 배율만 늘립니다.
    private async void CompositionZoomIn_Click(object sender, RoutedEventArgs args) { ZoomComposition(1.25, new(CompositionViewport.ActualWidth / 2, CompositionViewport.ActualHeight / 2)); await SaveCompositionViewAsync(); }
    // 드래그 중에는 배율을 유지하고 평소에는 포인터 아래 세계 좌표를 고정해 확대합니다.
    private void ZoomComposition(double factor, Point anchor)
    {
        if (_placementGesture is not null || _effectGesture is not null || _effectTextBox is not null || _panStart is not null || _marqueeStart is not null) return;
        var world = ScreenToWorld(anchor);
        var zoom = Math.Clamp(_editor.Project.CompositionView.Zoom * factor, .01, 8);
        _editor.SetCompositionView(new(zoom, anchor.X - world.X * zoom, anchor.Y - world.Y * zoom));
        RefreshComposition();
    }
    // 드래그 중 휠은 소비만 하고 평소에만 배율을 바꿔 임시 보기의 중간 저장을 막습니다.
    private async void Composition_PointerWheelChanged(object sender, PointerRoutedEventArgs args)
    {
        if (_showingSource) return;
        if (_panStart is not null || _placementGesture is not null || _effectGesture is not null || _effectTextBox is not null || _effectEyedropper is not null || _marqueeStart is not null) { args.Handled = true; return; }
        var point = args.GetCurrentPoint(CompositionViewport);
        ZoomComposition(point.Properties.MouseWheelDelta > 0 ? 1.1 : 1 / 1.1, point.Position);
        args.Handled = true;
        await SaveCompositionViewAsync();
    }
    // 화면 상태 저장 실패는 편집창을 종료하지 않고 표시합니다.
    private async Task SaveCompositionViewAsync()
    {
        if (!_ready || _closed) return;
        try { _revision++; await SaveProjectAsync(); } catch (Exception error) { ShowOperationError(error); }
    }

    // 화면 이동·선택·손잡이를 구분하고 이전 스냅을 반환한 뒤 새 조작 프레임을 준비합니다.
    private async void Composition_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!_ready || _closed || _closing || _workspaceBusy || _dialogOpen) return;
        var point = args.GetCurrentPoint(CompositionViewport);
        if ((point.Properties.IsLeftButtonPressed || point.Properties.IsRightButtonPressed) && TrySampleEffectColor(point.Position, point.Properties.IsRightButtonPressed)) { args.Handled = true; return; }
        if (_effectTextBox is not null) return;
        if (point.Properties.IsLeftButtonPressed || point.Properties.IsMiddleButtonPressed)
        { _canvasSelectionFocus = true; EditorRoot.Focus(FocusState.Pointer); }
        if (_showingSource) return;
        if (_placementReleasePending) CancelPlacementInteraction();
        if (_placementGesture is not null || _panStart is not null || _marqueeStart is not null) return;
        if (point.Properties.IsLeftButtonPressed && BeginEffectGesture(point.Position))
        { CompositionViewport.CapturePointer(args.Pointer); args.Handled = true; return; }
        if ((!IsModifierDown(VirtualKey.Shift) || point.Properties.IsMiddleButtonPressed) && TryBeginCompositionPan(point.Position, point.Properties.IsLeftButtonPressed, point.Properties.IsMiddleButtonPressed))
        {
            CompositionViewport.CapturePointer(args.Pointer); args.Handled = true; return;
        }
        if (!point.Properties.IsLeftButtonPressed || !_previewReady) return;
        var handle = HitPlacementHandle(point.Position);
        var world = ScreenToWorld(point.Position);
        if (handle < 0)
        {
            var hit = VideoTimelineLayout.GetActiveClips(_editor.Project, _editor.Project.Playhead).Reverse().FirstOrDefault(c =>
            {
                var p = _editor.Project.Placements.First(p => p.Id == c.PlacementId);
                return world.X >= p.X && world.Y >= p.Y && world.X <= p.X + p.Width && world.Y <= p.Y + p.Height;
            });
            if (IsModifierDown(VirtualKey.Shift))
            {
                if (hit is null)
                {
                    BeginPlacementMarquee(point.Position);
                    CompositionViewport.CapturePointer(args.Pointer); args.Handled = true; return;
                }
                if (!_selectedPlacementIds.Contains(hit.PlacementId))
                { TogglePlacementSelection(hit.PlacementId); args.Handled = true; return; }
                _shiftPlacementToggle = hit.PlacementId;
                _shiftPlacementDragged = false;
            }
            if (hit is null) { ClearPlacementSelection(); RefreshEditor(); args.Handled = true; return; }
            if (!_selectedPlacementIds.Contains(hit.PlacementId)) _selectedPlacementIds.Clear();
            _selectedPlacementIds.Add(hit.PlacementId);
            _selectedClip = hit.Id;
            RefreshEditor();
        }
        if (SelectionBounds() is not { } selected) return;
        BeginCanvasInteraction();
        CompositionViewport.CapturePointer(args.Pointer);
        _placementGesture?.Snapping?.Dispose();
        _placementGesture = CreatePlacementGesture(selected, point.Position, handle);
        args.Handled = true;
        var gesture = _placementGesture;
        _placementPrepared = true;
        try
        {
            StatusText.Text = "이동할 영상 프레임을 준비하는 중입니다.";
            await PreparePlacementFramesAsync(gesture);
            if (_placementGesture != gesture) return;
            _placementPrepared = true;
            if (_placementReleasePending)
            {
                var placements = gesture.Currents;
                CancelPlacementInteraction();
                await ApplyPlacementsAsync(placements);
                return;
            }
            RefreshComposition();
            StatusText.Text = gesture.IsCropping ? "자르기: 영상 크기 유지 · 원본 범위까지 복원 · Ctrl: 스냅 해제 · Alt: 중심 기준" :
                "이동·크기 조절 시 정렬 · 변 중앙: 한 축 조절 · Ctrl: 스냅 해제 · Shift: 모서리 비율·이동 축 고정 · Alt: 중심 기준";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { CancelPlacementInteraction(); ShowOperationError(error); }
    }

    // 캔버스 밖 여백의 왼쪽 버튼이나 중앙 버튼으로 보기 이동을 시작하되 여덟 손잡이를 우선합니다.
    private bool TryBeginCompositionPan(Point point, bool leftButton, bool middleButton)
    {
        if (!middleButton)
        {
            if (!leftButton || HitPlacementHandle(point) >= 0) return false;
            var bounds = _editor.Project.CanvasBounds;
            if (bounds.Width <= 0 || bounds.Height <= 0) return false;
            var world = ScreenToWorld(point);
            if (world.X >= bounds.X && world.X <= bounds.X + bounds.Width &&
                world.Y >= bounds.Y && world.Y <= bounds.Y + bounds.Height) return false;
        }
        _panStart = point;
        _panView = _editor.Project.CompositionView;
        var session = BeginCanvasInteraction(panOnly: true);
        session.Work = PreparePanFrameAsync(session);
        return true;
    }

    // 원래 보기에서 화면 이동량만 더해 영상 좌표·해상도·배율을 유지합니다.
    private bool UpdateCompositionPan(Point point)
    {
        if (_panStart is not { } pan || _panView is not { } view) return false;
        _editor.SetCompositionView(view with { OffsetX = view.OffsetX + point.X - pan.X, OffsetY = view.OffsetY + point.Y - pan.Y });
        RefreshComposition();
        return true;
    }

    // 작은 영상에서 선택 영역이 겹쳐도 화면에서 가장 가까운 모서리·변 중앙 손잡이를 선택합니다.
    private int HitPlacementHandle(Point point)
    {
        if (SelectionBounds() is not { } placement || !VideoTimelineLayout.GetActiveClips(_editor.Project, _editor.Project.Playhead).Any(c => c.PlacementId == placement.Id)) return -1;
        var hit = -1;
        var nearest = double.PositiveInfinity;
        for (var i = 0; i < VideoPlacementResize.HandleCount; i++)
        {
            var (x, y) = VideoPlacementResize.GetHandlePosition(placement, i);
            var handle = WorldToScreen(x, y);
            var dx = Math.Abs(handle.X - point.X);
            var dy = Math.Abs(handle.Y - point.Y);
            var distance = dx * dx + dy * dy;
            if (dx > 9 || dy > 9 || distance >= nearest) continue;
            hit = i;
            nearest = distance;
        }
        return hit;
    }

    // 조작 시작 시 자르기 여부와 다른 영상·캔버스의 정렬 기준을 고정합니다.
    private PlacementGesture CreatePlacementGesture(VideoPlacement selected, Point start, int handle)
    {
        SyncPlacementSelection();
        var originals = SelectedPlacements();
        return new(selected, start, handle)
        {
            Originals = originals, Currents = originals,
            IsCropping = _cropMode && handle >= 0 && originals.Length == 1,
            Snapping = new(_editor.Project, selected.Id, _selectedPlacementIds, _editor.Project.Playhead)
        };
    }

    // 화면 이동과 영상 이동을 구분하고 원시 포인터 위치로 정렬을 갱신합니다.
    private void Composition_PointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_placementReleasePending) return;
        var point = args.GetCurrentPoint(CompositionViewport).Position;
        if (_effectGesture is not null)
        { UpdateEffectGesture(point, IsModifierDown(VirtualKey.Shift), IsModifierDown(VirtualKey.Menu)); args.Handled = true; return; }
        if (_marqueeStart is not null) { UpdatePlacementMarquee(point); args.Handled = true; return; }
        if (UpdateCompositionPan(point))
        {
            args.Handled = true; return;
        }
        if (_placementGesture is null) return;
        UpdatePlacementGesture(point, IsModifierDown(VirtualKey.Shift), IsModifierDown(VirtualKey.Menu), IsModifierDown(VirtualKey.Control));
        args.Handled = true;
    }

    // 시작 위치에서 자르기 또는 변형을 계산하고 각 조작의 경계에 맞는 스냅을 적용합니다.
    private void UpdatePlacementGesture(Point point, bool shift, bool centered, bool bypassSnap)
    {
        if (_placementGesture is not { } gesture) return;
        var zoom = _editor.Project.CompositionView.Zoom;
        var dx = (point.X - gesture.Start.X) / zoom;
        var dy = (point.Y - gesture.Start.Y) / zoom;
        if (gesture.IsCropping) { UpdateCropGesture(gesture, dx, dy, zoom, centered, bypassSnap); return; }
        if (_shiftPlacementToggle is not null && (Math.Abs(dx) * zoom >= 2 || Math.Abs(dy) * zoom >= 2))
            _shiftPlacementDragged = true;
        var next = TransformPlacement(gesture.Original, gesture.Handle, dx, dy, shift, centered);
        VideoPlacementSnapResult? snap = null;
        if (gesture.Snapping is { } snapping && (Math.Abs(dx) * zoom >= 2 || Math.Abs(dy) * zoom >= 2))
        {
            snap = gesture.Handle < 0
                ? snapping.Snap(next, zoom, !shift || Math.Abs(dx) >= Math.Abs(dy), !shift || Math.Abs(dx) < Math.Abs(dy), bypassSnap)
                : snapping.SnapResize(gesture.Original, next, gesture.Handle, zoom, shift, centered, bypassSnap);
            next = snap.Placement;
        }
        var constrained = VideoPlacementGroupTransform.ConstrainBounds(gesture.Originals, gesture.Original, next, gesture.Handle, shift, centered);
        if (constrained != next) snap = null;
        next = constrained;
        var currents = VideoPlacementGroupTransform.Apply(gesture.Originals, gesture.Original, next, gesture.Handle >= 0);
        try { ValidatePlacementCanvas(currents); }
        catch (ArgumentException error) { ShowOperationError(error); return; }
        gesture.Current = next;
        gesture.Currents = currents;
        gesture.SnapResult = snap;
        QueueEffectDraft(CreateEffectPreviewProject(placements: _editor.Project.Placements.Select(p => currents.FirstOrDefault(c => c.Id == p.Id) ?? p).ToArray()));
        if (_placementPrepared) RefreshComposition();
        else DrawCompositionGuides();
    }

    // 몸통 이동과 손잡이 크기 조절을 공통 Rust 계산 경로로 연결합니다.
    internal static VideoPlacement TransformPlacement(VideoPlacement original, int handle, double dx, double dy, bool shift, bool centered)
    {
        if (handle < 0) return VideoPlacementResize.Move(original, dx, dy, shift);
        return VideoPlacementResize.Transform(original, handle, dx, dy, shift, centered);
    }

    // 마우스를 놓으면 스냅 상태를 반환하고 화면 이동 또는 준비된 영상 배치를 확정합니다.
    private async void Composition_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_effectGesture is not null)
        {
            UpdateEffectGesture(args.GetCurrentPoint(CompositionViewport).Position, IsModifierDown(VirtualKey.Shift), IsModifierDown(VirtualKey.Menu));
            await CompleteEffectGestureAsync(); args.Handled = true; return;
        }
        if (_marqueeStart is not null)
        {
            UpdatePlacementMarquee(args.GetCurrentPoint(CompositionViewport).Position);
            _marqueeStart = _marqueeEnd = null; _marqueeOriginal = null;
            CompositionViewport.ReleasePointerCaptures(); RefreshEditor(); args.Handled = true; return;
        }
        if (TryCompleteShiftPlacementClick(args.GetCurrentPoint(CompositionViewport).Position))
        { args.Handled = true; return; }
        if (_placementGesture is not null)
            UpdatePlacementGesture(args.GetCurrentPoint(CompositionViewport).Position, IsModifierDown(VirtualKey.Shift), IsModifierDown(VirtualKey.Menu), IsModifierDown(VirtualKey.Control));
        if (_panStart is not null)
        {
            UpdateCompositionPan(args.GetCurrentPoint(CompositionViewport).Position);
            _panStart = null; _panView = null;
            ClearEffectDraft();
            CompositionViewport.ReleasePointerCaptures(); args.Handled = true;
            await SaveCompositionViewAsync(); return;
        }
        if (_placementGesture is not null && !_placementPrepared)
        {
            _placementReleasePending = true;
            CompositionViewport.ReleasePointerCaptures();
            args.Handled = true;
            return;
        }
        var next = _placementPrepared ? _placementGesture?.Currents : null;
        if (next is null) { CancelPlacementInteraction(); return; }
        if (_canvasInteraction is { } finishing) finishing.Committing = true;
        _placementGesture?.Snapping?.Dispose();
        _placementGesture = null; _placementPrepared = false;
        CompositionViewport.ReleasePointerCaptures();
        try { await CommitCanvasInteractionAsync(() => ApplyPlacementsAsync(next)); }
        catch (Exception error) { ShowOperationError(error); RefreshComposition(); }
        args.Handled = true;
    }
    // 포인터 취소는 저장이나 실행 취소 항목을 만들지 않습니다.
    private void Composition_PointerCanceled(object sender, PointerRoutedEventArgs args) { CancelEffectInteraction(); CancelPlacementInteraction(); }
    // 정상 놓기 뒤 준비를 기다리는 동안의 캡처 해제만 유지하고 외부 상실은 취소합니다.
    private void Composition_PointerCaptureLost(object sender, PointerRoutedEventArgs args)
    { if (_canvasInteraction is { Committing: true }) return; if (_effectGesture is not null) CancelEffectInteraction(); if (!_placementReleasePending) CancelPlacementInteraction(); }
    // 선택 영상의 Shift 클릭만 해제하고 실제 드래그는 기존 축 고정 변형으로 확정합니다.
    private bool TryCompleteShiftPlacementClick(Point point)
    {
        if (_shiftPlacementToggle is not { } id || _placementGesture is not { } gesture || _shiftPlacementDragged ||
            Math.Abs(point.X - gesture.Start.X) >= 2 || Math.Abs(point.Y - gesture.Start.Y) >= 2) return false;
        CancelPlacementInteraction();
        TogglePlacementSelection(id);
        return true;
    }
    // 네이티브 스냅·준비 중 프레임·임시 표시를 해제하고 재생 화면으로 돌아갑니다.
    private void CancelPlacementInteraction()
    {
        var restoreMarquee = _marqueeOriginal is not null;
        if (_marqueeOriginal is not null)
        {
            _selectedPlacementIds.Clear(); _selectedPlacementIds.UnionWith(_marqueeOriginal);
            _selectedClip = VideoTimelineLayout.GetActiveClips(_editor.Project, _editor.Project.Playhead)
                .LastOrDefault(c => _selectedPlacementIds.Contains(c.PlacementId))?.Id;
        }
        _marqueeStart = _marqueeEnd = null; _marqueeOriginal = null;
        if (_panView is not null) _editor.SetCompositionView(_panView);
        _placementGesture?.Snapping?.Dispose();
        _placementGesture = null; _placementPrepared = false;
        _placementReleasePending = false;
        _shiftPlacementToggle = null; _shiftPlacementDragged = false;
        _panStart = null; _panView = null;
        _frozenLayers.Clear(); CompositionFrozen.Children.Clear(); CompositionFrozenBackdrop.Visibility = CompositionFrozen.Visibility = Visibility.Collapsed;
        if (_effectGesture is null && _canvasInteraction is not { Committing: true }) ClearEffectDraft();
        if (_canvasInteraction is null) PlayerElement.Visibility = Visibility.Visible;
        CompositionViewport.ReleasePointerCaptures();
        if (restoreMarquee) RefreshEditor();
        else RefreshComposition();
    }
    // 키보드 수정키 상태를 현재 UI 스레드에서 조회합니다.
    private static bool IsModifierDown(VirtualKey key) => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

    // 목록에서 전달한 원본만 캔버스 드롭 대상으로 허용합니다.
    private void Composition_DragOver(object sender, DragEventArgs args)
    {
        if (CanImport(args.DataView))
        {
            args.AcceptedOperation = DataPackageOperation.Copy;
            args.DragUIOverride.Caption = _editor.Project.HasContent ? "현재 시각에 새 영상 트랙 추가" : "영상으로 편집 시작";
            args.Handled = true;
            return;
        }
        if (_draggedAsset is null || !_ready || _workspaceBusy) return;
        args.AcceptedOperation = DataPackageOperation.Copy;
        args.DragUIOverride.Caption = "현재 시각에 새 영상 트랙 추가";
        args.Handled = true;
    }
    // 드롭 시 화면 좌표를 세계 좌표로 바꾸고 독립 트랙을 생성합니다.
    private async void Composition_Drop(object sender, DragEventArgs args)
    {
        if (CanImport(args.DataView))
        {
            var position = ScreenToWorld(args.GetPosition(CompositionViewport));
            var target = CaptureImportTarget(false, position.X, position.Y);
            var deferral = args.GetDeferral();
            args.AcceptedOperation = DataPackageOperation.Copy; args.Handled = true;
            try { await ImportDataAsync(args.DataView, target); }
            finally { deferral.Complete(); }
            return;
        }
        var id = _draggedAsset;
        if (id is null || !_ready || _workspaceBusy) return;
        var point = ScreenToWorld(args.GetPosition(CompositionViewport));
        args.AcceptedOperation = DataPackageOperation.Copy; args.Handled = true;
        Timeline.CancelInteraction();
        try { await InsertVideoAsync(id.Value, _editor.Project.Playhead, x: point.X, y: point.Y); }
        catch (Exception error) { ShowOperationError(error); }
    }

    // 임시 편집기를 해제하며 원본 삽입·현재 시각 보존·전체 맞춤을 수행합니다.
    private async Task InsertVideoAsync(Guid assetId, TimeSpan time, int? trackIndex = null, double? x = null, double? y = null, int? layerIndex = null, Guid? targetTrackId = null)
    {
        var editing = _editor;
        var asset = FindAsset(assetId) ?? throw new FileNotFoundException("목록에서 원본을 찾을 수 없습니다.");
        if (asset.RemovedFromLibrary) return;
        var size = await GetDisplaySizeAsync(asset);
        if (_closed || _closing || _workspaceBusy || !ReferenceEquals(editing, _editor)) return;
        CancelEffectInteraction(); CancelEffectEyedropper(); _selectedEffectId = null; _effectTool = null;
        var first = _editor.Project.Clips.Count == 0;
        var original = _editor.Project;
        using var candidate = new VideoTimelineEditor(original);
        if (first && !original.HasContent && !_editor.CanUndo && !_editor.CanRedo)
            candidate.SetSettings(new(asset.Width, asset.Height, asset.FrameRateNumerator, asset.FrameRateDenominator));
        if (targetTrackId is { } candidateTrack)
            candidate.InsertIntoTrack(asset.Id, asset.Duration, time, candidateTrack, size.Width, size.Height, x, y);
        else if (layerIndex is { } candidateLayer)
            candidate.InsertAtLayer(asset.Id, asset.Duration, time, size.Width, size.Height, candidateLayer, first ? 0 : x, first ? 0 : y, asset.Name);
        else candidate.Insert(asset.Id, asset.Duration, time, size.Width, size.Height, first ? 0 : x, first ? 0 : y, trackIndex, asset.Name);
        if (_rememberPreferences && !EzShot.App.Services.AppServices.Preferences.PreserveAspect)
        {
            var placement = candidate.Project.Placements.First(p => p.Id == candidate.Project.Clips[^1].PlacementId);
            candidate.UpdatePlacement(placement with { PreserveAspect = false });
        }
        EzShot.Infrastructure.VideoEditing.VideoTimelineMediaService.ValidateCanvasSize(candidate.Project.CanvasBounds.Width, candidate.Project.CanvasBounds.Height);
        var changed = _editor.CommitImport(original, candidate.Project);
        _selectedClip = _editor.Project.Clips[^1].Id;
        SyncPlacementSelection(true);
        if (first)
        {
            RefreshEditor();
            UpdateVideoLayout();
            EditorRoot.UpdateLayout();
            FitComposition();
        }
        await CommitChangeAsync(changed);
        if (changed && !_closed && !_closing) Timeline.FitToContent();
    }

    // 방향키는 작업 화면에 포커스가 있을 때 선택 객체를 픽셀 단위로 이동합니다.
    private bool TryNudgePlacement(VirtualKey key)
    {
        if (_showingSource || SelectionBounds() is not { } placement || _placementGesture is not null ||
            key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down)) return false;
        var focused = FocusManager.GetFocusedElement(EditorRoot.XamlRoot) as DependencyObject;
        if (IsInside(focused, Timeline) || IsInside(focused, VideoList)) return false;
        var step = IsModifierDown(VirtualKey.Shift) ? 10 : 1;
        var dx = key == VirtualKey.Left ? -step : key == VirtualKey.Right ? step : 0;
        var dy = key == VirtualKey.Up ? -step : key == VirtualKey.Down ? step : 0;
        _ = RunEditAsync(() => _editor.UpdatePlacements(SelectedPlacements().Select(p => p with { X = p.X + dx, Y = p.Y + dy }).ToArray()));
        return true;
    }
}
