using EzShot.Core.VideoEditing;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace EzShot.App.Views;

public sealed record VideoTimelineRequest(string Action, Guid Id, TimeSpan Time, int? TrackIndex = null, bool? IsMuted = null, bool PreserveTime = false, Guid? TargetTrackId = null, bool? IsVisible = null, int? LayerIndex = null);

public sealed partial class VideoTimelineControl : UserControl, IDisposable
{
    private static readonly double[] RulerIntervals = [.1, .2, .5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600];
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Enabled, HorizontalScrollMode = ScrollMode.Enabled };
    private readonly Canvas _canvas = new() { Height = 158, Background = Brush(27, 27, 29) };
    private readonly Canvas _visuals = new() { IsHitTestVisible = false };
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _autoScroll;
    private VideoTimelineProject _project = VideoTimelineProject.Create();
    private const double HeaderWidth = 140, RulerHeight = 28;
    private double _rowTop;
    private Dictionary<Guid, VideoTimelineClip[]> _trackClips = [];
    private Guid? _pressedTrack;
    private int _targetTrackIndex;
    private Guid? _selected;
    private Guid? _assetDrag;
    private TimeSpan _assetDuration;
    private VideoTimelineClip? _pressedClip;
    private string? _operation;
    private Point _pressPoint;
    private Point _pointerPoint;
    private bool _dragging;
    private double _target;
    private double _grabOffset;
    private uint? _pointerId;
    private long _interactionVersion;
    private double? _pendingZoomOffset;
    private bool _fitToContentPending;
    private bool _applyingZoom;
    private bool _unloaded;
    private bool _disposed;
    private HashSet<Guid> _visibleAssetIds = [];
    private readonly Dictionary<Guid, SolidColorBrush> _assetBrushes = [];
    private readonly Brush _waveformBrush = Brush(214, 223, 232);
    private readonly Microsoft.UI.Xaml.Shapes.Line _head = new() { Stroke = Brush(77, 204, 246), StrokeThickness = 2,
        Y1 = 0, Y2 = 145, IsHitTestVisible = false };

    public event EventHandler<VideoTimelineRequest>? Requested;
    public event EventHandler<VideoTimelineRequest?>? TrimPreviewRequested;
    public event EventHandler<double>? ZoomChanged;
    public event EventHandler? VisibleAssetsChanged;
    public Func<Guid, string>? AssetName { get; set; }
    public Func<Guid, bool>? AssetHasAudio { get; set; }
    public Func<Guid, TimeSpan?>? AssetDuration { get; set; }
    public Func<Guid, ImageSource?>? AssetThumbnail { get; set; }
    public Func<Guid, IReadOnlyList<float>?>? AssetWaveform { get; set; }
    public IReadOnlyCollection<Guid> VisibleAssetIds => _visibleAssetIds.ToArray();
    // 스냅 전환을 진행 중인 자르기 예정선에도 즉시 반영합니다.
    public bool SnapEnabled { get => _snapEnabled; set { _snapEnabled = value; RefreshRazorPreview(); } }
    // 도구 전환 때도 현재 포인터 위치를 사용해 자르기 예정선을 즉시 표시하거나 숨깁니다.
    public bool RazorMode { get => _razorMode; set { _razorMode = value; RefreshRazorPreview(); } }
    public bool IsInteracting => _operation is not null || _assetDrag is not null || _externalAssetDrag;
    private bool _externalAssetDrag;
    public Func<DataPackageView, VideoTimelineRequest, Task>? ExternalDropRequested { get; set; }
    public double PixelsPerSecond { get; private set; } = 80;
    public double VisibleWidth => Math.Max(100, _scroll.ViewportWidth - HeaderWidth);
    public TimeSpan Playhead { get; private set; }
    private double Speed => _project.Settings.PlaybackSpeed;
    private double TotalSeconds => VideoTimelineLayout.GetDuration(_project).TotalSeconds;

    // 캐시 표시 층과 편집 입력을 구성하고 효과 행의 더블클릭과 마우스 안내를 받습니다.
    public VideoTimelineControl()
    {
        IsTabStop = true;
        Content = _scroll;
        _scroll.Content = _canvas;
        _canvas.Children.Add(_visuals);
        _canvas.Children.Add(_cacheOverlay);
        _canvas.Children.Add(_head);
        _canvas.Children.Add(_cutGuide);

        _scroll.ViewChanged += ScrollViewChanged;
        _scroll.LayoutUpdated += ApplyPendingZoom;
        SizeChanged += ControlSizeChanged;
        _canvas.PointerPressed += PointerPressedOnCanvas;
        _canvas.PointerMoved += PointerMovedOnCanvas;
        _canvas.AddHandler(DoubleTappedEvent, new DoubleTappedEventHandler(DoubleTappedOnCanvas), true);
        _scroll.AddHandler(PointerEnteredEvent, new PointerEventHandler(PointerHoveredOnTimeline), true);
        _scroll.AddHandler(PointerMovedEvent, new PointerEventHandler(PointerHoveredOnTimeline), true);
        _scroll.AddHandler(PointerExitedEvent, new PointerEventHandler(PointerHoveredOnTimeline), true);
        _canvas.PointerReleased += PointerReleasedOnCanvas;
        _canvas.PointerCanceled += PointerCanceledOnCanvas;
        _canvas.PointerCaptureLost += PointerCanceledOnCanvas;
        _canvas.PointerWheelChanged += WheelChangedOnCanvas;
        _canvas.AllowDrop = true;
        _canvas.DragOver += AssetDragOver;
        _canvas.DragLeave += AssetDragLeave;
        _canvas.Drop += AssetDropped;
        _autoScroll = DispatcherQueue.CreateTimer();
        _autoScroll.Interval = TimeSpan.FromMilliseconds(30);
        _autoScroll.Tick += AutoScrollTick;
        Loaded += ControlLoaded;
        Unloaded += ControlUnloaded;
    }

    // 프로젝트와 선택을 갱신하고 원본별 색상과 사용자가 정한 시간축 배율을 유지합니다.
    public void SetProject(VideoTimelineProject project, Guid? selected)
    {
        if (_project.ProjectId != project.ProjectId || _project.Settings != project.Settings ||
            !_project.Clips.SequenceEqual(project.Clips) || !_project.Tracks.SequenceEqual(project.Tracks) ||
            !_project.Effects.SequenceEqual(project.Effects) || !_project.EffectTracks.SequenceEqual(project.EffectTracks) || !_project.LayerOrder.SequenceEqual(project.LayerOrder))
        {
            CancelInteraction();
            _pendingZoomOffset = null;
            foreach (var assetId in project.Clips.Select(clip => clip.AssetId).Distinct().Order())
                GetAssetBrush(assetId);
        }
        _project = project;
        _trackClips = project.Clips.GroupBy(c => c.TrackId).ToDictionary(group => group.Key, group => group.ToArray());
        _selected = selected;
        RebuildRows();
        PixelsPerSecond = Math.Clamp(project.PixelsPerSecond, 0.05, 1600);
        Playhead = project.Playhead;
        Render();
    }

    // 재생 위치와 자르기 예정선만 옮겨 재생 틱에서 클립 전체를 다시 만들지 않습니다.
    public void SetPlayhead(TimeSpan time)
    {
        Playhead = time;
        _head.X1 = _head.X2 = HeaderWidth + time.TotalSeconds * PixelsPerSecond;
        _head.Y1 = _scroll.VerticalOffset + RulerHeight;
        _head.Y2 = _scroll.VerticalOffset + Math.Max(RulerHeight, _scroll.ViewportHeight);
        _head.Visibility = time.TotalSeconds * PixelsPerSecond >= _scroll.HorizontalOffset ? Visibility.Visible : Visibility.Collapsed;
        RefreshRazorPreview();
    }

    // 비동기로 준비된 작은 썸네일과 파형만 현재 가시 구간에 반영합니다.
    public void RefreshVisuals() => Render();

    // 직접 확대·축소하면 대기 중 자동 맞춤을 취소하고 지정 시각의 화면 위치를 보존합니다.
    public void SetZoom(double value, double? anchorSeconds = null)
    {
        if (!double.IsFinite(value) || value <= 0 || IsInteracting) return;
        _fitToContentPending = false;
        var anchor = anchorSeconds ?? Playhead.TotalSeconds;
        var screenX = anchor * PixelsPerSecond - (_pendingZoomOffset ?? _scroll.HorizontalOffset);
        PixelsPerSecond = Math.Clamp(value, 0.05, 1600);
        _pendingZoomOffset = Math.Max(0, anchor * PixelsPerSecond - screenX);
        Render();
        _scroll.InvalidateMeasure();
        ZoomChanged?.Invoke(this, PixelsPerSecond);
    }

    // 실제 표시 너비가 배치된 뒤 전체 구간을 처음부터 한 번만 맞추도록 예약합니다.
    public void FitToContent()
    {
        if (_disposed || IsInteracting) return;
        _fitToContentPending = true;
        _scroll.InvalidateMeasure();
    }

    // 요청된 전체 맞춤을 한 번 적용하고 펼친 행과 확대 기준점의 화면 위치를 복원합니다.
    private void ApplyPendingZoom(object? sender, object e)
    {
        if (_fitToContentPending && !_unloaded && !IsInteracting && _scroll.ViewportWidth > HeaderWidth + 35)
        {
            SetZoom((VisibleWidth - 35) / Math.Max(1, TotalSeconds), 0);
            _pendingZoomOffset = 0;
            return;
        }
        if (_pendingVerticalOffset is { } vertical && Math.Abs(_scroll.ExtentHeight - _canvas.Height) <= 1)
        {
            _pendingVerticalOffset = null;
            var targetVertical = Math.Clamp(vertical, 0, _scroll.ScrollableHeight);
            if (_layerDragAnchorPending)
            {
                _layerDragCoordinateOffset -= targetVertical - _scroll.VerticalOffset;
                _layerDragAnchorPending = false;
            }
            _scroll.ChangeView(null, targetVertical, null, true);
        }
        if (_pendingZoomOffset is not { } requested || _applyingZoom || _unloaded) return;
        if (Math.Abs(_scroll.ExtentWidth - _canvas.Width) > 1) return;
        _pendingZoomOffset = null;
        _applyingZoom = true;
        try { _scroll.ChangeView(Math.Clamp(requested, 0, _scroll.ScrollableWidth), null, null, true); }
        finally { _applyingZoom = false; }
        Render();
    }

    // 스크롤 적용 결과를 사용해 드래그 위치와 가시 구간을 함께 갱신합니다.
    private void ScrollViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_dragging) UpdateDragTarget();
        else Render();
    }

    // 창에서 분리되면 진행 중 입력과 비동기 드롭을 무효화하고 캐시 표시 요소를 해제합니다.
    private void ControlUnloaded(object sender, RoutedEventArgs e)
    {
        _unloaded = true;
        _pendingZoomOffset = null;
        CancelInteraction();
        _visuals.Children.Clear();
        ReleaseCacheBars();
        _visibleAssetIds.Clear();
    }

    // 컨트롤이 다시 연결되면 현재 프로젝트 표시를 복원합니다.
    private void ControlLoaded(object sender, RoutedEventArgs e)
    {
        if (_disposed) return;
        _unloaded = false;
        Render();
    }

    // 컨트롤 크기가 바뀌면 현재 화면에 해당하는 클립 표시를 갱신합니다.
    private void ControlSizeChanged(object sender, SizeChangedEventArgs e) => Render();

    // 편집창 종료 시 더블클릭을 포함한 시간축 이벤트·콜백과 캐시 표시 구간을 해제합니다.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _unloaded = true;
        CancelInteraction();
        _autoScroll.Tick -= AutoScrollTick;
        _scroll.LayoutUpdated -= ApplyPendingZoom;
        _scroll.ViewChanged -= ScrollViewChanged;
        SizeChanged -= ControlSizeChanged;
        Loaded -= ControlLoaded;
        Unloaded -= ControlUnloaded;
        _canvas.PointerPressed -= PointerPressedOnCanvas;
        _canvas.PointerMoved -= PointerMovedOnCanvas;
        _canvas.RemoveHandler(DoubleTappedEvent, new DoubleTappedEventHandler(DoubleTappedOnCanvas));
        _scroll.RemoveHandler(PointerEnteredEvent, new PointerEventHandler(PointerHoveredOnTimeline));
        _scroll.RemoveHandler(PointerMovedEvent, new PointerEventHandler(PointerHoveredOnTimeline));
        _scroll.RemoveHandler(PointerExitedEvent, new PointerEventHandler(PointerHoveredOnTimeline));
        _canvas.PointerReleased -= PointerReleasedOnCanvas;
        _canvas.PointerCanceled -= PointerCanceledOnCanvas;
        _canvas.PointerCaptureLost -= PointerCanceledOnCanvas;
        _canvas.PointerWheelChanged -= WheelChangedOnCanvas;
        _canvas.DragOver -= AssetDragOver;
        _canvas.DragLeave -= AssetDragLeave;
        _canvas.Drop -= AssetDropped;
        AssetName = null; AssetDuration = null; AssetHasAudio = null;
        AssetThumbnail = null; AssetWaveform = null; WaveformSlice = null;
        Requested = null; TrimPreviewRequested = null; ZoomChanged = null; VisibleAssetsChanged = null; EffectsCollapsedChanged = null;
        _visuals.Children.Clear();
        ReleaseCacheBars();
        _cachedRanges = [];
        _visibleAssetIds.Clear();
        _assetBrushes.Clear();
        _trackClips.Clear();
    }

    // 목록의 영상 식별자만 보관해 드래그 중 원본 바이트를 복제하지 않습니다.
    public void BeginAssetDrag(Guid assetId, TimeSpan duration)
    {
        CancelInteraction();
        if (_unloaded || assetId == Guid.Empty || duration <= TimeSpan.Zero) return;
        _assetDrag = assetId;
        _assetDuration = duration;
    }

    // 취소 시 사각 선택의 주 선택·범위 기준을 복원하고 확정 전 이동 후보를 버립니다.
    public void CancelInteraction()
    {
        var wasSeeking = _operation == "seek";
        if (_operation == "marquee" && _marqueeSnapshot is { } snapshot) { Selection.Restore(snapshot); NotifySelection(); }
        _marqueeSnapshot = null;
        _releaseSelection = null;
        var wasTrimming = _operation is "trim-start" or "trim-end";
        _interactionVersion++;
        _operation = null;
        if (wasSeeking) SeekInteractionChanged?.Invoke(this, false);
        _pressedClip = null;
        _pressedEffect = null;
        _effectTargetTrackId = null;
        _effectInsertionIndex = null;
        _effectDropValid = false;
        _effectToolTip.IsOpen = false;
        ToolTipService.SetToolTip(_canvas, null);
        _pressedTrack = null;
        _moveTargetTrackId = null;
        _moveTrackInsertionIndex = null;
        if (_layerDragAnchorPending) _pendingVerticalOffset = null;
        _layerDragAnchorPending = false;
        _layerDragMinimumHeight = 0;
        _layerDragCoordinateOffset = 0;
        _assetDrag = null;
        _externalAssetDrag = false;
        _dragging = false;
        _pointerId = null;
        _autoScroll.Stop();
        ClearRazorPreview();
        _canvas.ReleasePointerCaptures();
        if (wasTrimming) TrimPreviewRequested?.Invoke(this, null);
        if (!_unloaded) Render();
    }

    // 트랙 헤더와 내용의 아래 경계를 맞추고 눈금·캐시·삽입 안내를 동일한 시간 좌표로 그립니다.
    private void Render()
    {
        if (_unloaded) return;
        _visuals.Children.Clear();
        var visibleAssets = new HashSet<Guid>();
        var draggedLength = _assetDrag is not null ? _assetDuration.TotalSeconds / Speed
            : _pressedEffect is { } effect ? (effect.End - effect.Start).TotalSeconds
            : _pressedClip is null ? 0 : VideoTimelineLayout.GetClipDuration(_project, _pressedClip).TotalSeconds;
        var extent = _dragging ? Math.Max(TotalSeconds, _target + draggedLength) : TotalSeconds;
        if (_dragging && _operation == "group-move")
            extent = Math.Max(extent, _project.Clips.Where(c => Selection.SelectedClipIds.Contains(c.Id)).Select(c => VideoTimelineLayout.GetClipEnd(_project, c).TotalSeconds)
                .Concat(_project.Effects.Where(e => Selection.SelectedEffectIds.Contains(e.Id)).Select(e => e.End.TotalSeconds)).DefaultIfEmpty(0).Max() + _groupDelta);
        _canvas.Width = HeaderWidth + Math.Max(VisibleWidth, Math.Min(16_000_000, extent * PixelsPerSecond + 120));
        _canvas.Height = Math.Max(158, RulerHeight + Math.Max(84, _rows.Height) + 24 +
            (_dragging && _operation == "move" && _moveTrackInsertionIndex == 0 ? 84 : 0));
        _canvas.Height = Math.Max(_canvas.Height, _layerDragMinimumHeight);
        var left = _scroll.HorizontalOffset + HeaderWidth;
        var right = left + VisibleWidth;
        var top = _scroll.VerticalOffset;
        var bottom = top + Math.Max(158, _scroll.ViewportHeight);
        var first = Math.Max(0, _rows.Hit(Math.Min(top, Math.Max(0, _rows.Height - 1))));
        var last = _rows.Hit(bottom) is var lastRow && lastRow >= 0 ? lastRow : _rows.Count - 1;
        var previousRequests = _waveformRequests;
        _waveformRequests = [];
        for (var row = first; row <= last; row++)
        {
            if (_rows.Items[row].Kind != VideoTimelineRowKind.Video) continue;
            var track = _project.Tracks.First(track => track.Id == _rows.Items[row].TrackId);
            _rowTop = _rows.Top(row);
            var audioHeight = _rows.RowHeight(row) - 68;
            AddRectangle(left, _rowTop + 28, VisibleWidth, _rows.RowHeight(row) - 6, Brush(34, 34, 37));
            foreach (var clip in _trackClips.GetValueOrDefault(track.Id) ?? [])
            {
                var x = HeaderWidth + VideoTimelineLayout.GetClipStart(_project, clip).TotalSeconds * PixelsPerSecond;
                var width = (VideoTimelineLayout.GetClipEnd(_project, clip) - VideoTimelineLayout.GetClipStart(_project, clip)).TotalSeconds * PixelsPerSecond;
                if (x + width < left || x > right) continue;
                visibleAssets.Add(clip.AssetId);
                var displayLeft = Math.Max(x, left);
                var displayWidth = Math.Max(1, Math.Min(x + width, right) - displayLeft);
                var background = GetAssetBrush(clip.AssetId);
                var video = AddRectangle(displayLeft, _rowTop + 28, displayWidth, 56, background);
                var audio = AddRectangle(displayLeft, _rowTop + 90, displayWidth, audioHeight, background);
                video.Stroke = audio.Stroke = IsClipSelected(clip) ? Brush(93, 212, 255) : Brush(30, 30, 33);
                video.StrokeThickness = audio.StrokeThickness = IsClipSelected(clip) ? 2 : 1;
                audio.Opacity = track.IsMuted ? .4 : 1;
                AddClipThumbnail(clip.AssetId, displayLeft, displayWidth);
                AddClipWaveform(clip, x, width, displayLeft, displayWidth, audioHeight, track.IsMuted);
                if (clip.PlaybackSpeed != 1)
                {
                    var speedText = clip.PlaybackSpeed.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "x";
                    AddLabel(speedText, displayLeft + 4, _rowTop + 65, Math.Max(1, displayWidth - 8), 11);
                    AddLabel(speedText, displayLeft + 4, _rowTop + 90, Math.Max(1, displayWidth - 8), 10);
                }
                if (IsClipSelected(clip))
                {
                    var handleWidth = Math.Min(4, width / 3);
                    if (x >= left) AddRectangle(x, _rowTop + 28, handleWidth, 56, Brush(93, 212, 255));
                    if (x + width <= right) AddRectangle(x + width - handleWidth, _rowTop + 28, handleWidth, 56, Brush(93, 212, 255));
                }
            }
        }
        RenderEffects(left, right);
        RenderTimelineMarquee();
        if (_externalAssetDrag && _dragging)
        {
            var x = HeaderWidth + _target * PixelsPerSecond;
            if (x >= left && x <= right) AddRectangle(x, RulerHeight, 2, Math.Max(84, _rows.Height), Brush(255, 214, 100));
        }
        if (!_project.HasContent)
            AddLabel("오른쪽 영상 목록에서 영상을 끌어 놓으세요", left + 24, top + 62, VisibleWidth - 40, 14);
        if (_dragging && _pointerPoint.Y + _scroll.VerticalOffset >= RulerHeight + _rows.Top(0))
        {
            if (_assetDrag is { } inserting && _moveTargetTrackId is { } insertionTrack)
            {
                var row = _rows.FindTrack(insertionTrack);
                var y = _rows.Top(row);
                var x = HeaderWidth + _target * PixelsPerSecond;
                var width = Math.Max(1, draggedLength * PixelsPerSecond);
                var leftEdge = Math.Max(left, x);
                var shownWidth = Math.Min(x + width, right) - leftEdge;
                if (shownWidth > 0)
                {
                    AddRectangle(leftEdge, y + 28, shownWidth, 56, GetAssetBrush(inserting)).Opacity = .55;
                    AddRectangle(leftEdge, y + 90, shownWidth, Math.Max(16, _rows.RowHeight(row) - 68), GetAssetBrush(inserting)).Opacity = .55;
                }
                if (x >= left && x <= right) AddRectangle(x, y + 28, 3, _rows.RowHeight(row) - 6, Brush(255, 214, 100));
            }
            else if (_assetDrag is not null || (_operation == "reorder-layer" && !_effectsCollapsed))
            {
                var insertionRow = _rows.Count - _targetTrackIndex;
                AddRectangle(left, RulerHeight + _rows.Top(insertionRow), VisibleWidth, 3, Brush(255, 214, 100));
                if (_assetDrag is not null)
                {
                    var x = HeaderWidth + _target * PixelsPerSecond;
                    AddRectangle(x, top + RulerHeight, 3, Math.Max(1, bottom - top - RulerHeight), Brush(255, 214, 100));
                    AddLabel(FormatTime(_target), Math.Max(left + 8, x + 6), top + RulerHeight + 4,
                        Math.Max(1, right - Math.Max(left + 8, x + 6)), 11);
                }
            }
            else if (_pressedClip is { } moving)
            {
                var row = _operation == "move" && _moveTrackInsertionIndex is { } insertionIndex
                    ? _rows.Count - insertionIndex
                    : _rows.FindTrack(_operation == "move" ? _moveTargetTrackId ?? moving.TrackId : moving.TrackId);
                var y = _rows.Top(row);
                if (_operation == "move")
                {
                    if (_moveTrackInsertionIndex is not null)
                    {
                        AddRectangle(left, y + RulerHeight, VisibleWidth, 3, Brush(255, 214, 100));
                        AddLabel("새 트랙", left + 8, y + RulerHeight + 4, 100, 11);
                    }
                    var x = HeaderWidth + _target * PixelsPerSecond;
                    var width = Math.Min(VisibleWidth, Math.Max(8, draggedLength * PixelsPerSecond));
                    AddRectangle(x, y + 28, width, 56, GetAssetBrush(moving.AssetId)).Opacity = .45;
                    AddRectangle(x, y + 90, width, Math.Max(16, _rows.RowHeight(row) - 68), GetAssetBrush(moving.AssetId)).Opacity = .45;
                }
                AddRectangle(HeaderWidth + _target * PixelsPerSecond, y + 28, 3, Math.Max(84, _rows.RowHeight(row)) - 6, Brush(255, 214, 100));
            }
        }
        // 헤더는 가로 스크롤을 상쇄하고 눈금은 세로 스크롤을 상쇄합니다.
        for (var row = first; row <= last; row++)
        {
            if (_rows.Items[row].Kind != VideoTimelineRowKind.Video) continue;
            var track = _project.Tracks.First(track => track.Id == _rows.Items[row].TrackId);
            var y = RulerHeight + _rows.Top(row);
            AddRectangle(_scroll.HorizontalOffset, y, HeaderWidth, _rows.RowHeight(row) - 6, Brush(40, 40, 44));
            AddLabel(track.Name, _scroll.HorizontalOffset + 10, y + 12, HeaderWidth - 20, 12);
            AddLabel(TrackHasAudio(track.Id) ? (_expandedAudioTracks.Contains(track.Id) ? "▾ 접기" : "▸ 펼치기") : "오디오 없음", _scroll.HorizontalOffset + 8, y + 39, 65, 11);
            AddLabel(track.IsMuted ? "음소거 켜짐" : "음소거 꺼짐", _scroll.HorizontalOffset + 72, y + 39, 66, 11);
        }

        AddRectangle(_scroll.HorizontalOffset, top, VisibleWidth + HeaderWidth, RulerHeight, Brush(27, 27, 29));
        RenderTimeRuler(left, right, extent);
        RenderCachedFrames();
        SetPlayhead(Playhead);
        if (!_visibleAssetIds.SetEquals(visibleAssets) || !previousRequests.SequenceEqual(_waveformRequests))
        {
            _visibleAssetIds = visibleAssets;
            VisibleAssetsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // 눈금 간격을 배율에 맞추고 실제 글자 폭과 여백을 확보한 시각만 표시합니다.
    private void RenderTimeRuler(double left, double right, double extent)
    {
        var interval = RulerIntervals.First(value => value * PixelsPerSecond >= 100);
        var end = Math.Min((right - HeaderWidth) / PixelsPerSecond, extent + 120 / PixelsPerSecond);
        var labelEnd = left;
        for (var index = Math.Floor((left - HeaderWidth) / PixelsPerSecond / interval); index * interval <= end; index++)
        {
            var seconds = index * interval;
            var x = HeaderWidth + seconds * PixelsPerSecond;
            AddRectangle(x, _scroll.VerticalOffset + 22, 1, 6, Brush(55, 55, 58));
            var label = new TextBlock { Text = FormatRulerTime(seconds, interval), FontSize = 12,
                Foreground = Brush(229, 229, 232), TextWrapping = TextWrapping.NoWrap, IsHitTestVisible = false };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var labelLeft = x + 4;
            var labelRight = labelLeft + Math.Ceiling(label.DesiredSize.Width);
            if (labelLeft < Math.Max(labelEnd, left) || labelRight > right - 4) continue;
            Canvas.SetLeft(label, labelLeft);
            Canvas.SetTop(label, _scroll.VerticalOffset + 2);
            _visuals.Children.Add(label);
            labelEnd = labelRight + 16;
        }
    }

    // 기본 눈금은 분·초로 줄이고 한 시간 이상 또는 초 미만 확대에서만 필요한 자릿수를 표시합니다.
    private static string FormatRulerTime(double seconds, double interval)
    {
        var time = TimeSpan.FromSeconds(Math.Round(Math.Max(0, seconds), 1));
        var text = time.ToString(@"mm\:ss", System.Globalization.CultureInfo.InvariantCulture);
        if (time.TotalHours >= 1)
            text = ((long)time.TotalHours).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + text;
        if (interval < 1) text += "." + (time.Milliseconds / 100).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return text;
    }

    // 원본 식별자에 배정한 색을 재사용하여 분할·이동·실행 취소에서도 영상과 오디오를 같은 색으로 유지합니다.
    private SolidColorBrush GetAssetBrush(Guid assetId)
    {
        if (_assetBrushes.TryGetValue(assetId, out var existing)) return existing;
        // 연속 원본의 색상 간격을 넓히고 밝기를 제한해 흰 글자와 파형의 대비를 유지합니다.
        var hue = (210 + _assetBrushes.Count * 137.507764) % 360 / 60;
        const double low = 46, chroma = 66;
        var middle = chroma * (1 - Math.Abs(hue % 2 - 1));
        var (r, g, b) = (int)hue switch
        {
            0 => (chroma, middle, 0d),
            1 => (middle, chroma, 0d),
            2 => (0d, chroma, middle),
            3 => (0d, middle, chroma),
            4 => (middle, 0d, chroma),
            _ => (chroma, 0d, middle)
        };
        var brush = Brush((byte)Math.Round(low + r), (byte)Math.Round(low + g), (byte)Math.Round(low + b));
        _assetBrushes.Add(assetId, brush);
        return brush;
    }

    // 클립마다 작은 대표 이미지 한 장과 이름만 표시합니다.
    private void AddClipThumbnail(Guid assetId, double left, double width)
    {
        var source = AssetThumbnail?.Invoke(assetId);
        var thumbnailWidth = Math.Min(82, Math.Max(0, width - 8));
        if (source is not null && thumbnailWidth >= 24)
        {
            var image = new Image { Source = source, Width = thumbnailWidth, Height = 46,
                Stretch = Stretch.Uniform, IsHitTestVisible = false };
            Canvas.SetLeft(image, left + 4);
            Canvas.SetTop(image, _rowTop + 37);
            _visuals.Children.Add(image);
            if (width > thumbnailWidth + 28)
                AddLabel(AssetName?.Invoke(assetId) ?? "영상", left + thumbnailWidth + 10, _rowTop + 42,
                    width - thumbnailWidth - 16, 12);
        }
        else AddLabel(AssetName?.Invoke(assetId) ?? "영상", left + 8, _rowTop + 41, Math.Max(1, width - 16), 12);
    }

    // 빈 구간은 선택하지 않고 실제 클립의 몸통·양끝 위치만 판별합니다.
    private (VideoTimelineClip? Clip, double Start) HitClip(double seconds, double y)
    {
        var row = _rows.Hit(y - RulerHeight);
        if (row < 0 || _rows.Items[row].Kind != VideoTimelineRowKind.Video || y - RulerHeight - _rows.Top(row) >= _rows.RowHeight(row) - 6) return (null, 0);
        var track = _project.Tracks.First(track => track.Id == _rows.Items[row].TrackId);
        foreach (var clip in _trackClips.GetValueOrDefault(track.Id) ?? [])
        {
            var start = VideoTimelineLayout.GetClipStart(_project, clip).TotalSeconds;
            var end = VideoTimelineLayout.GetClipEnd(_project, clip).TotalSeconds;
            if (seconds >= start && seconds < end) return (clip, start);
        }
        return (null, 0);
    }

    // 시간축으로 키보드 포커스를 옮기고 탐색·자르기에 경계 스냅을 적용합니다.
    private void PointerPressedOnCanvas(object sender, PointerRoutedEventArgs e)
    {
        var pointer = e.GetCurrentPoint(_canvas);
        if (!pointer.Properties.IsLeftButtonPressed || _pointerId is not null || _assetDrag is not null || _unloaded) return;
        Focus(FocusState.Pointer);
        _pressPoint = _pointerPoint = e.GetCurrentPoint(_scroll).Position;
        var time = Math.Clamp((pointer.Position.X - HeaderWidth) / PixelsPerSecond, 0, TotalSeconds);
        if (PressEffect(e, pointer.Position, time)) return;
        var hit = HitClip(time, pointer.Position.Y);
        var row = _rows.Hit(pointer.Position.Y - RulerHeight);
        if (_pressPoint.X < HeaderWidth && _pressPoint.Y >= RulerHeight && row >= 0 && _rows.Items[row].Kind == VideoTimelineRowKind.Video)
        {
            var track = _project.Tracks.First(track => track.Id == _rows.Items[row].TrackId);
            if (pointer.Position.Y - RulerHeight - _rows.Top(row) is >= 30 and < 62)
            {
                if (_pressPoint.X < 70) ToggleTrackAudio(track.Id);
                else Requested?.Invoke(this, new("mute-track", track.Id, TimeSpan.Zero, IsMuted: !track.IsMuted));
                e.Handled = true;
                return;
            }
            _pressedTrack = track.Id;
            _operation = "reorder-layer";
            if (_canvas.CapturePointer(e.Pointer)) _pointerId = e.Pointer.PointerId;
            else CancelInteraction();
            e.Handled = true;
            return;
        }
        if (_pressPoint.Y < RulerHeight || IsPlayheadHit(_pressPoint))
        {
            _operation = "seek";
            SeekInteractionChanged?.Invoke(this, true);
            RequestSeek(time);
        }
        else if (hit.Clip is null) BeginTimelineMarquee(pointer.Position);
        else if (RazorMode)
        {
            var request = ResolveRazorRequest(hit.Clip, time);
            ClearRazorPreview();
            Requested?.Invoke(this, request);
            e.Handled = true;
            return;
        }
        else
        {
            _pressedClip = hit.Clip;
            _grabOffset = time - hit.Start;
            var width = VideoTimelineLayout.GetClipDuration(_project, hit.Clip).TotalSeconds * PixelsPerSecond;
            var offset = pointer.Position.X - HeaderWidth - hit.Start * PixelsPerSecond;
            var handle = (pointer.Position.Y - _rows.Top(row)) is >= 28 and <= 84 ? Math.Min(8, width / 3) : 0;
            PressSelection(new(hit.Clip.Id, false));
            if (SelectionCount > 1) handle = 0;
            _operation = offset < handle ? "trim-start" : offset > width - handle ? "trim-end" : "move";
            if (!Selection.SelectedClipIds.Contains(hit.Clip.Id)) _operation = "selection-only";
            else if (SelectionCount > 1) _operation = "group-move";
        }
        if (_operation is not null && _canvas.CapturePointer(e.Pointer))
        {
            _pointerId = e.Pointer.PointerId;
            if (_pressedClip is { } trimmed && _operation is "trim-start" or "trim-end")
                TrimPreviewRequested?.Invoke(this, new(_operation, trimmed.Id,
                    _operation == "trim-start" ? trimmed.SourceIn : trimmed.SourceOut));
        }
        else CancelInteraction();
        e.Handled = true;
    }

    // 진행 중인 탐색 스냅과 편집 드래그를 갱신하며 단순 마우스 안내는 전체 시간축에 맡깁니다.
    private void PointerMovedOnCanvas(object sender, PointerRoutedEventArgs e)
    {
        if (_operation is null) return;
        if (_pointerId != e.Pointer.PointerId) return;
        if (_operation == "selection-only") { e.Handled = true; return; }
        _pointerPoint = e.GetCurrentPoint(_scroll).Position;
        if (_operation == "seek")
            RequestSeek((_pointerPoint.X + _scroll.HorizontalOffset - HeaderWidth) / PixelsPerSecond);
        else if (Math.Abs(_pointerPoint.X - _pressPoint.X) >= 4 || Math.Abs(_pointerPoint.Y - _pressPoint.Y) >= 4 || _dragging)
        {
            _dragging = true;
            UpdateDragTarget();
            _autoScroll.Start();
        }
        e.Handled = true;
    }

    // 마지막 시각과 목적 트랙을 함께 전달하고 편집 드래그를 한 명령으로 확정합니다.
    private void PointerReleasedOnCanvas(object sender, PointerRoutedEventArgs e)
    {
        if (_pointerId != e.Pointer.PointerId) return;
        _pointerPoint = e.GetCurrentPoint(_scroll).Position;
        if (_operation == "seek") RequestSeek((_pointerPoint.X + _scroll.HorizontalOffset - HeaderWidth) / PixelsPerSecond);
        if (_dragging) UpdateDragTarget();
        if (_operation == "marquee")
        {
            if (!_dragging) { Selection.Clear(); NotifySelection(); }
            _operation = null;
        }
        else if (!_dragging && _releaseSelection is { } single)
        {
            Selection.Select(single, OrderedSelectionItems()); NotifySelection();
        }
        var groupRequest = _dragging && _operation == "group-move"
            ? new VideoTimelineRequest("group-move", Guid.Empty, TimeSpan.FromSeconds(_groupDelta), TrackIndex: _groupTrackOffset, PreserveTime: _groupVerticalBlocked) : null;
        var clipRequest = CreateClipDragRequest();
        var effectRequest = CreateEffectDragRequest();
        var reorderRequest = CreateLayerReorderRequest();
        CancelInteraction();
        if (groupRequest is not null) Requested?.Invoke(this, groupRequest);
        else if (reorderRequest is not null)
        {
            Requested?.Invoke(this, reorderRequest);
        }
        else if (effectRequest is not null)
        {
            Requested?.Invoke(this, effectRequest);
        }
        else if (clipRequest is not null)
        {
            Requested?.Invoke(this, clipRequest);
        }
        e.Handled = true;
    }

    // 포인터 소유권을 잃은 편집은 원본 프로젝트에 반영하지 않습니다.
    private void PointerCanceledOnCanvas(object sender, PointerRoutedEventArgs e)
    {
        if (_operation is not null && _pointerId == e.Pointer.PointerId) CancelInteraction();
    }

    // 이동·신규 삽입의 목적 트랙과 시각을 계산하고 경계 스냅 및 해당 트랙의 빈 공간을 적용합니다.
    private void UpdateDragTarget()
    {
        if (_operation == "selection-only") return;
        if (_operation == "marquee") { UpdateTimelineMarquee(); return; }
        if (_operation == "group-move") { UpdateGroupDragTarget(); return; }
        if (_operation?.StartsWith("effect-", StringComparison.Ordinal) == true) { UpdateEffectDragTarget(); return; }
        ExpandEffectsForDrag();
        if (_effectsCollapsed && _operation == "reorder-layer") { Render(); return; }
        _targetTrackIndex = _rows.LayerBoundary(_rows.NearestBoundary(LayerDragY()));
        if (_operation == "reorder-layer") { Render(); return; }
        if (_operation == "move" || _assetDrag is not null || _externalAssetDrag) UpdateMoveTrackTarget();
        var seconds = (_pointerPoint.X + _scroll.HorizontalOffset - HeaderWidth) / PixelsPerSecond - (_operation == "move" ? _grabOffset : 0);
        _target = _operation is "trim-start" or "trim-end" ? seconds : Math.Max(0, seconds);
        if (SnapEnabled)
        {
            var positions = new List<double> { 0, Playhead.TotalSeconds };
            foreach (var clip in _project.Clips)
            {
                if (clip.Id == _pressedClip?.Id) continue;
                positions.Add(VideoTimelineLayout.GetClipStart(_project, clip).TotalSeconds);
                positions.Add(VideoTimelineLayout.GetClipEnd(_project, clip).TotalSeconds);
            }
            positions.AddRange(_project.Effects.SelectMany(effect => new[] { effect.Start.TotalSeconds, effect.End.TotalSeconds }));
            var movingDuration = _assetDrag is not null ? _assetDuration.TotalSeconds / Speed
                : _operation == "move" && _pressedClip is { } moving ? VideoTimelineLayout.GetClipDuration(_project, moving).TotalSeconds : 0;
            if (movingDuration > 0)
                positions.AddRange(positions.Select(value => value - movingDuration).Where(value => value >= 0).ToArray());
            var nearest = positions.MinBy(value => Math.Abs(value - _target));
            if (Math.Abs(nearest - _target) * PixelsPerSecond <= 8) _target = nearest;
        }
        if (_pressedClip is { } movingClip && _operation == "move" && _moveTrackInsertionIndex is null)
            _target = ClampMoveTarget(movingClip, _target);
        if (_assetDrag is not null && _moveTargetTrackId is { } insertTrack)
            _target = VideoTimelineInsertion.GetPreviewTime(_project, insertTrack, _assetDuration, TimeSpan.FromSeconds(_target)).TotalSeconds;
        if (_pressedClip is { } pressed && _operation is "trim-start" or "trim-end")
        {
            var source = TrimSourceAtTarget(pressed, _operation, _target);
            _target = ClipStart(pressed.Id) + (source - pressed.SourceIn).TotalSeconds / VideoTimelineLayout.GetEffectiveSpeed(_project, pressed);
            TrimPreviewRequested?.Invoke(this, new(_operation, pressed.Id, source));
        }
        Render();
    }

    // 목적 트랙의 빈 구간 중 요청 시각에 가장 가까운 시작점으로 안내해 기존 클립을 보존합니다.
    private double ClampMoveTarget(VideoTimelineClip moving, double target)
    {
        var length = VideoTimelineLayout.GetClipDuration(_project, moving).TotalSeconds;
        var cursor = 0d;
        var candidates = new List<double>();
        foreach (var clip in _project.Clips.Where(c => c.TrackId == (_moveTargetTrackId ?? moving.TrackId) && c.Id != moving.Id).OrderBy(c => c.Start))
        {
            var start = VideoTimelineLayout.GetClipStart(_project, clip).TotalSeconds;
            if (start - cursor >= length) candidates.Add(Math.Clamp(target, cursor, start - length));
            cursor = VideoTimelineLayout.GetClipEnd(_project, clip).TotalSeconds;
        }
        candidates.Add(Math.Max(cursor, target));
        return candidates.MinBy(value => Math.Abs(value - target));
    }

    // 트림 표시를 원본 프레임과 이웃 클립 사이의 빈 공간 안으로 제한합니다.
    private TimeSpan TrimSourceAtTarget(VideoTimelineClip clip, string? operation, double target)
    {
        var sourceEnd = AssetDuration?.Invoke(clip.AssetId) ?? TimeSpan.MaxValue;
        var seconds = Math.Clamp(clip.SourceIn.TotalSeconds + (target - ClipStart(clip.Id)) * VideoTimelineLayout.GetEffectiveSpeed(_project, clip),
            0, sourceEnd.TotalSeconds);
        var frame = (decimal)TimeSpan.TicksPerSecond * _project.Settings.FrameRateDenominator /
            _project.Settings.FrameRateNumerator * (decimal)VideoTimelineLayout.GetEffectiveSpeed(_project, clip);
        var minimum = Math.Max(1, decimal.Floor(frame));
        var scale = (decimal)TimeSpan.TicksPerSecond * _project.Settings.FrameRateDenominator * (decimal)VideoTimelineLayout.GetEffectiveSpeed(_project, clip);
        var ticks = decimal.Round(decimal.Round((decimal)seconds * TimeSpan.TicksPerSecond * _project.Settings.FrameRateNumerator / scale)
            * scale / _project.Settings.FrameRateNumerator);
        var previousEnd = _project.Clips.Where(c => c.TrackId == clip.TrackId && c.Id != clip.Id && c.Start < clip.Start)
            .Select(c => (decimal)c.Start.Ticks + VideoTimelineLayout.GetClipBaseDuration(c).Ticks).DefaultIfEmpty(0).Max();
        var nextStart = _project.Clips.Where(c => c.TrackId == clip.TrackId && c.Id != clip.Id && c.Start > clip.Start)
            .Select(c => (decimal)c.Start.Ticks).DefaultIfEmpty(decimal.MaxValue).Min();
        var lower = operation == "trim-end" ? clip.SourceIn.Ticks + minimum
            : Math.Max(0, clip.SourceIn.Ticks - ((decimal)clip.Start.Ticks - previousEnd) * (decimal)clip.PlaybackSpeed);
        var upper = operation == "trim-start" ? clip.SourceOut.Ticks - minimum
            : nextStart == decimal.MaxValue ? sourceEnd.Ticks
            : Math.Min(sourceEnd.Ticks, (nextStart - clip.Start.Ticks) * (decimal)clip.PlaybackSpeed + clip.SourceIn.Ticks);
        return TimeSpan.FromTicks((long)Math.Clamp(ticks, lower, Math.Max(lower, upper)));
    }

    // 화면 가장자리 드래그에서 시간축과 트랙 목록을 함께 스크롤합니다.
    private void AutoScrollTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!_dragging) { _autoScroll.Stop(); return; }
        var x = _pointerPoint.X;
        var y = _pointerPoint.Y;
        var deltaX = _operation == "reorder-layer" ? 0 : x < HeaderWidth + 28 ? -14 : x > VisibleWidth + HeaderWidth - 28 ? 14 : 0;
        var deltaY = y < RulerHeight + 24 ? -14 : y > _scroll.ViewportHeight - 28 ? 14 : 0;
        if (deltaX == 0 && deltaY == 0) return;
        _scroll.ChangeView(Math.Clamp(_scroll.HorizontalOffset + deltaX, 0, _scroll.ScrollableWidth),
            Math.Clamp(_scroll.VerticalOffset + deltaY, 0, _scroll.ScrollableHeight), null, true);
    }

    // Ctrl 휠은 커서 아래 시각을 고정한 시간축 확대·축소로 처리합니다.
    private void WheelChangedOnCanvas(object sender, PointerRoutedEventArgs e)
    {
        if (!IsControlDown()) return;
        if (IsInteracting) { e.Handled = true; return; }
        var pointer = e.GetCurrentPoint(_canvas);
        SetZoom(PixelsPerSecond * (pointer.Properties.MouseWheelDelta > 0 ? 1.2 : 1 / 1.2),
            (e.GetCurrentPoint(_scroll).Position.X + (_pendingZoomOffset ?? _scroll.HorizontalOffset) - HeaderWidth) / PixelsPerSecond);
        e.Handled = true;
    }

    // 같은 편집창의 소스에 대해 기존 트랙 삽입 또는 새 트랙 추가 안내를 표시합니다.
    private void AssetDragOver(object sender, DragEventArgs e)
    {
        if (!_unloaded && _assetDrag is null && ExternalDropRequested is not null && e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            if (e.GetPosition(_canvas).Y < RulerHeight + _rows.Top(0)) { e.AcceptedOperation = DataPackageOperation.None; return; }
            _externalAssetDrag = true;
            _pointerPoint = e.GetPosition(_scroll);
            _dragging = true;
            UpdateDragTarget();
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = _moveTargetTrackId is null ? "새 트랙에 영상 가져오기" : "이 트랙에 영상 순서대로 가져오기";
            e.Handled = true;
            _autoScroll.Start();
            return;
        }
        if (_assetDrag is null || _unloaded || !e.DataView.Contains(StandardDataFormats.Text))
        { e.AcceptedOperation = DataPackageOperation.None; return; }
        if (e.GetPosition(_canvas).Y < RulerHeight + _rows.Top(0))
        { e.AcceptedOperation = DataPackageOperation.None; _dragging = false; _autoScroll.Stop(); Render(); return; }
        e.AcceptedOperation = DataPackageOperation.Copy;
        _pointerPoint = e.GetPosition(_scroll);
        _dragging = true;
        UpdateDragTarget();
        e.DragUIOverride.Caption = _moveTargetTrackId is null ? "새 트랙에 삽입" : "이 트랙의 빈 공간에 삽입";
        _autoScroll.Start();
        e.Handled = true;
    }

    // 시간축을 벗어나면 드롭 위치 표시와 자동 스크롤만 중단합니다.
    private void AssetDragLeave(object sender, DragEventArgs e)
    {
        _externalAssetDrag = false;
        _dragging = false;
        _autoScroll.Stop();
        Render();
    }

    // 비동기 원본 확인 동안 목적 트랙·시각을 고정하고 유효한 드롭만 하나의 삽입 요청으로 전달합니다.
    private async void AssetDropped(object sender, DragEventArgs e)
    {
        var deferral = e.GetDeferral();
        var asset = _assetDrag;
        var version = _interactionVersion;
        var projectId = _project.ProjectId;
        e.Handled = true;
        try
        {
            _pointerPoint = e.GetPosition(_scroll);
            if (_externalAssetDrag && e.DataView.Contains(StandardDataFormats.StorageItems) && ExternalDropRequested is { } import)
            {
                UpdateDragTarget();
                var target = new VideoTimelineRequest("insert", Guid.Empty, TimeSpan.FromSeconds(_target), TargetTrackId: _moveTargetTrackId, LayerIndex: _moveTrackInsertionIndex);
                CancelInteraction();
                e.AcceptedOperation = DataPackageOperation.Copy;
                await import(e.DataView, target);
                return;
            }
            UpdateDragTarget();
            var request = CreateAssetInsertRequest();
            _dragging = false;
            _autoScroll.Stop();
            if (request is not null && asset is not null && e.DataView.Contains(StandardDataFormats.Text)
                && await e.DataView.GetTextAsync() == $"EzShot.VideoAsset:{asset:D}"
                && !_unloaded && version == _interactionVersion && _assetDrag == asset && _project.ProjectId == projectId)
            {
                CancelInteraction();
                Requested?.Invoke(this, request);
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // 드래그 원본이 사라진 경우 타임라인 변경 없이 취소합니다.
        }
        finally
        {
            if (version == _interactionVersion) CancelInteraction();
            deferral.Complete();
        }
    }

    // 클립의 절대 시작에 프로젝트 배속을 적용합니다.
    private double ClipStart(Guid id) => _project.Clips.FirstOrDefault(c => c.Id == id) is { } clip
        ? VideoTimelineLayout.GetClipStart(_project, clip).TotalSeconds : TotalSeconds;

    // 배경 도형을 입력 판정에 개입하지 않도록 생성합니다.
    private Rectangle AddRectangle(double x, double y, double width, double height, Brush fill)
    {
        var rectangle = new Rectangle { Width = Math.Max(0, width), Height = height, Fill = fill, IsHitTestVisible = false };
        Canvas.SetLeft(rectangle, x); Canvas.SetTop(rectangle, y); _visuals.Children.Add(rectangle);
        return rectangle;
    }

    // 긴 이름과 여러 줄 텍스트를 한 줄로 제한하고 표시 요소의 포인터 판정을 끕니다.
    private void AddLabel(string text, double x, double y, double width, double size)
    {
        var label = new TextBlock { Text = text, FontSize = size, Foreground = Brush(229, 229, 232),
            Width = Math.Max(1, width), MaxLines = 1, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false };
        Canvas.SetLeft(label, x); Canvas.SetTop(label, y); _visuals.Children.Add(label);
    }

    // 재생 위치와 편집 안내에 사용하는 밀리초 단위의 정밀 시간 문자열을 만듭니다.
    internal static string FormatTime(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(@"hh\:mm\:ss\.fff");

    // 테마와 독립적인 편집기 전용 색상을 생성합니다.
    private static SolidColorBrush Brush(byte r, byte g, byte b) => new(Windows.UI.Color.FromArgb(255, r, g, b));

    // WinUI의 현재 키 상태를 확인해 입력칸 밖의 조합 키를 판별합니다.
    internal static bool IsControlDown() => (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
        & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
}
