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

public sealed record VideoTimelineRequest(string Action, Guid Id, TimeSpan Time);

public sealed class VideoTimelineControl : UserControl, IDisposable
{
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Enabled };
    private readonly Canvas _canvas = new() { Height = 158, Background = Brush(27, 27, 29) };
    private readonly Canvas _visuals = new() { IsHitTestVisible = false };
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _autoScroll;
    private VideoTimelineProject _project = VideoTimelineProject.Create();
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
    private bool _applyingZoom;
    private bool _unloaded;
    private bool _disposed;
    private HashSet<Guid> _visibleAssetIds = [];
    private readonly Brush _waveformBrush = Brush(114, 198, 164);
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
    public bool SnapEnabled { get; set; } = true;
    public bool RazorMode { get; set; }
    public bool IsInteracting => _operation is not null || _assetDrag is not null;
    public double PixelsPerSecond { get; private set; } = 80;
    public double VisibleWidth => Math.Max(100, _scroll.ViewportWidth);
    public TimeSpan Playhead { get; private set; }
    private double Speed => _project.Settings.PlaybackSpeed;
    private double TotalSeconds => TimelineSeconds(_project.Clips.Sum(clip => (decimal)(clip.SourceOut - clip.SourceIn).Ticks));

    // 화면에 보이는 구간만 그리는 시간축과 포인터 이벤트를 구성합니다.
    public VideoTimelineControl()
    {
        Content = _scroll;
        _scroll.Content = _canvas;
        _canvas.Children.Add(_visuals);
        _canvas.Children.Add(_head);
        _scroll.ViewChanged += ScrollViewChanged;
        _scroll.LayoutUpdated += ApplyPendingZoom;
        SizeChanged += ControlSizeChanged;
        _canvas.PointerPressed += PointerPressedOnCanvas;
        _canvas.PointerMoved += PointerMovedOnCanvas;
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

    // 프로젝트 스냅샷과 선택만 갱신하고 사용자가 정한 시간축 배율을 유지합니다.
    public void SetProject(VideoTimelineProject project, Guid? selected)
    {
        if (_project.ProjectId != project.ProjectId || _project.Settings != project.Settings ||
            !_project.Clips.SequenceEqual(project.Clips))
        {
            CancelInteraction();
            _pendingZoomOffset = null;
        }
        _project = project;
        _selected = selected;
        PixelsPerSecond = Math.Clamp(project.PixelsPerSecond, 0.05, 1600);
        Playhead = project.Playhead;
        Render();
    }

    // 재생 위치 선만 옮겨 재생 틱에서 클립 전체를 다시 만들지 않습니다.
    public void SetPlayhead(TimeSpan time)
    {
        Playhead = time;
        _head.X1 = _head.X2 = time.TotalSeconds * PixelsPerSecond;
    }

    // 비동기로 준비된 작은 썸네일과 파형만 현재 가시 구간에 반영합니다.
    public void RefreshVisuals() => Render();

    // 지정한 시각의 화면 위치를 보존하면서 확대·축소합니다.
    public void SetZoom(double value, double? anchorSeconds = null)
    {
        if (!double.IsFinite(value) || value <= 0 || IsInteracting) return;
        var anchor = anchorSeconds ?? Playhead.TotalSeconds;
        var screenX = anchor * PixelsPerSecond - (_pendingZoomOffset ?? _scroll.HorizontalOffset);
        PixelsPerSecond = Math.Clamp(value, 0.05, 1600);
        _pendingZoomOffset = Math.Max(0, anchor * PixelsPerSecond - screenX);
        Render();
        _scroll.InvalidateMeasure();
        ZoomChanged?.Invoke(this, PixelsPerSecond);
    }

    // 새 콘텐츠 너비가 배치된 뒤 확대 기준점의 화면 위치를 복원합니다.
    private void ApplyPendingZoom(object? sender, object e)
    {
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

    // 창에서 분리되면 진행 중 입력과 대기 중인 비동기 드롭을 무효화합니다.
    private void ControlUnloaded(object sender, RoutedEventArgs e)
    {
        _unloaded = true;
        _pendingZoomOffset = null;
        CancelInteraction();
        _visuals.Children.Clear();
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

    // 편집창 종료 시 네이티브 이벤트와 원본 조회 콜백의 순환 참조를 해제합니다.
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
        _canvas.PointerReleased -= PointerReleasedOnCanvas;
        _canvas.PointerCanceled -= PointerCanceledOnCanvas;
        _canvas.PointerCaptureLost -= PointerCanceledOnCanvas;
        _canvas.PointerWheelChanged -= WheelChangedOnCanvas;
        _canvas.DragOver -= AssetDragOver;
        _canvas.DragLeave -= AssetDragLeave;
        _canvas.Drop -= AssetDropped;
        AssetName = null; AssetDuration = null; AssetHasAudio = null;
        AssetThumbnail = null; AssetWaveform = null;
        Requested = null; TrimPreviewRequested = null; ZoomChanged = null; VisibleAssetsChanged = null;
        _visuals.Children.Clear();
        _visibleAssetIds.Clear();
    }

    // 목록의 영상 식별자만 보관해 드래그 중 원본 바이트를 복제하지 않습니다.
    public void BeginAssetDrag(Guid assetId, TimeSpan duration)
    {
        CancelInteraction();
        if (_unloaded || assetId == Guid.Empty || duration <= TimeSpan.Zero) return;
        _assetDrag = assetId;
        _assetDuration = duration;
    }

    // 취소 또는 포인터 손실 시 확정 전 상태를 모두 버립니다.
    public void CancelInteraction()
    {
        var wasTrimming = _operation is "trim-start" or "trim-end";
        _interactionVersion++;
        _operation = null;
        _pressedClip = null;
        _assetDrag = null;
        _dragging = false;
        _pointerId = null;
        _autoScroll.Stop();
        _canvas.ReleasePointerCaptures();
        if (wasTrimming) TrimPreviewRequested?.Invoke(this, null);
        if (!_unloaded) Render();
    }

    // 클립 구간과 스크롤 영역이 겹칠 때만 도형과 이름을 생성합니다.
    private void Render()
    {
        if (_unloaded) return;
        _visuals.Children.Clear();
        var visibleAssets = new HashSet<Guid>();
        _canvas.Width = Math.Max(VisibleWidth, Math.Min(16_000_000, TotalSeconds * PixelsPerSecond + 120));
        var left = _scroll.HorizontalOffset;
        var right = left + VisibleWidth;
        var interval = Math.Pow(10, Math.Floor(Math.Log10(90 / PixelsPerSecond)));
        if (interval * PixelsPerSecond < 45) interval *= 5;
        for (var t = Math.Floor(left / PixelsPerSecond / interval) * interval;
             t * PixelsPerSecond <= right && t <= TotalSeconds + 120 / PixelsPerSecond; t += interval)
        {
            AddLabel(FormatTime(t), t * PixelsPerSecond + 4, 2, 90, 11);
            AddRectangle(t * PixelsPerSecond, 22, 1, 120, Brush(55, 55, 58));
        }

        decimal sourceStart = 0;
        foreach (var clip in _project.Clips)
        {
            var start = TimelineSeconds(sourceStart);
            sourceStart += (clip.SourceOut - clip.SourceIn).Ticks;
            var width = (TimelineSeconds(sourceStart) - start) * PixelsPerSecond;
            var x = start * PixelsPerSecond;
            if (x + width >= left && x <= right)
            {
                visibleAssets.Add(clip.AssetId);
                var displayLeft = Math.Max(x, left - 8);
                var displayWidth = Math.Max(1, Math.Min(x + width, right + 8) - displayLeft);
                AddRectangle(displayLeft, 31, displayWidth, 58,
                    clip.Id == _selected ? Brush(37, 111, 148) : Brush(48, 72, 92));
                AddRectangle(displayLeft, 94, displayWidth, 36, Brush(43, 71, 62));
                AddClipThumbnail(clip.AssetId, displayLeft, displayWidth);
                if (AssetHasAudio?.Invoke(clip.AssetId) == true)
                    AddClipWaveform(clip, x, width, displayLeft, displayWidth);
                else AddLabel("오디오 없음", displayLeft + 8, 101, Math.Max(1, displayWidth - 16), 11);
                if (clip.Id == _selected)
                {
                    var handleWidth = Math.Min(4, width / 3);
                    AddRectangle(x, 31, handleWidth, 58, Brush(93, 212, 255));
                    AddRectangle(x + width - handleWidth, 31, handleWidth, 58, Brush(93, 212, 255));
                }
            }
        }
        if (_project.Clips.Count == 0)
            AddLabel("오른쪽 영상 목록에서 영상을 끌어 놓으세요", left + 24, 62, VisibleWidth - 40, 14);
        if (_dragging)
        {
            var duration = _assetDrag is not null ? _assetDuration.TotalSeconds / Speed
                : _pressedClip is null ? 0 : (_pressedClip.SourceOut - _pressedClip.SourceIn).TotalSeconds / Speed;
            if (_operation is "move" || _assetDrag is not null)
            {
                var ghost = AddRectangle(_target * PixelsPerSecond, 31,
                    Math.Min(VisibleWidth, Math.Max(8, duration * PixelsPerSecond)), 58, Brush(128, 128, 152));
                ghost.Opacity = 0.45;
            }
            AddRectangle(_target * PixelsPerSecond, 22, 3, 112, Brush(255, 214, 100));
            AddLabel($"{FormatTime(_target)} · 삽입/조절", left + 8, 138, VisibleWidth - 20, 11);
        }
        SetPlayhead(Playhead);
        if (!_visibleAssetIds.SetEquals(visibleAssets))
        {
            _visibleAssetIds = visibleAssets;
            VisibleAssetsChanged?.Invoke(this, EventArgs.Empty);
        }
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
            Canvas.SetTop(image, 37);
            _visuals.Children.Add(image);
            if (width > thumbnailWidth + 28)
                AddLabel(AssetName?.Invoke(assetId) ?? "영상", left + thumbnailWidth + 10, 42,
                    width - thumbnailWidth - 16, 12);
        }
        else AddLabel(AssetName?.Invoke(assetId) ?? "영상", left + 8, 41, Math.Max(1, width - 16), 12);
    }

    // 표시한 원본 구간의 파형만 추출하며 클립당 최대 128개 선으로 제한합니다.
    private void AddClipWaveform(VideoTimelineClip clip, double clipLeft, double clipWidth, double left, double width)
    {
        var peaks = AssetWaveform?.Invoke(clip.AssetId);
        var sourceDuration = AssetDuration?.Invoke(clip.AssetId);
        if (peaks is null || peaks.Count == 0 || sourceDuration is null || sourceDuration <= TimeSpan.Zero || clipWidth <= 0)
        {
            AddLabel("연결 오디오", left + 8, 101, Math.Max(1, width - 16), 11);
            return;
        }
        var count = Math.Clamp((int)Math.Ceiling(width / 4), 1, 128);
        var step = width / count;
        for (var i = 0; i < count; i++)
        {
            var firstRatio = Math.Clamp((left + i * step - clipLeft) / clipWidth, 0, 1);
            var lastRatio = Math.Clamp((left + (i + 1) * step - clipLeft) / clipWidth, 0, 1);
            var sourceLength = (clip.SourceOut - clip.SourceIn).TotalSeconds;
            var firstTime = clip.SourceIn.TotalSeconds + firstRatio * sourceLength;
            var lastTime = clip.SourceIn.TotalSeconds + lastRatio * sourceLength;
            var first = Math.Clamp((int)Math.Floor(firstTime / sourceDuration.Value.TotalSeconds * peaks.Count), 0, peaks.Count - 1);
            var last = Math.Clamp((int)Math.Ceiling(lastTime / sourceDuration.Value.TotalSeconds * peaks.Count) - 1, first, peaks.Count - 1);
            var peak = 0f;
            for (var bucket = first; bucket <= last; bucket++)
                if (float.IsFinite(peaks[bucket])) peak = Math.Max(peak, peaks[bucket]);
            var amplitude = Math.Clamp(peak * 120, .5, 14);
            var x = left + (i + .5) * step;
            _visuals.Children.Add(new Line { X1 = x, X2 = x, Y1 = 112 - amplitude, Y2 = 112 + amplitude,
                Stroke = _waveformBrush, StrokeThickness = 1, IsHitTestVisible = false });
        }
    }

    // 시간축상의 구간과 몸통·양끝의 선택 위치를 판별합니다.
    private (VideoTimelineClip? Clip, double Start) HitClip(double seconds)
    {
        decimal sourceStart = 0;
        foreach (var clip in _project.Clips)
        {
            var start = TimelineSeconds(sourceStart);
            sourceStart += (clip.SourceOut - clip.SourceIn).Ticks;
            var end = TimelineSeconds(sourceStart);
            if (seconds >= start && seconds < end) return (clip, start);
        }
        return (null, TimelineSeconds(sourceStart));
    }

    // 눈금은 탐색하고 클립은 선택·이동·트림 대기 상태로 진입합니다.
    private void PointerPressedOnCanvas(object sender, PointerRoutedEventArgs e)
    {
        var pointer = e.GetCurrentPoint(_canvas);
        if (!pointer.Properties.IsLeftButtonPressed || _pointerId is not null || _assetDrag is not null || _unloaded) return;
        _pressPoint = _pointerPoint = e.GetCurrentPoint(_scroll).Position;
        var time = Math.Clamp(pointer.Position.X / PixelsPerSecond, 0, TotalSeconds);
        var hit = HitClip(time);
        if (pointer.Position.Y < 28 || pointer.Position.Y > 130 || hit.Clip is null)
        {
            _operation = "seek";
            Requested?.Invoke(this, new("seek", Guid.Empty, TimeSpan.FromSeconds(time)));
        }
        else if (RazorMode)
        {
            Requested?.Invoke(this, new("split", hit.Clip.Id, TimeSpan.FromSeconds(time)));
            e.Handled = true;
            return;
        }
        else
        {
            _pressedClip = hit.Clip;
            _grabOffset = time - hit.Start;
            var width = (hit.Clip.SourceOut - hit.Clip.SourceIn).TotalSeconds / Speed * PixelsPerSecond;
            var offset = pointer.Position.X - hit.Start * PixelsPerSecond;
            var handle = pointer.Position.Y is >= 31 and <= 89 ? Math.Min(8, width / 3) : 0;
            _operation = offset < handle ? "trim-start" : offset > width - handle ? "trim-end" : "move";
            Requested?.Invoke(this, new("select", hit.Clip.Id, TimeSpan.FromSeconds(time)));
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

    // 포인터 이동은 임시 표시만 갱신하며 확정 명령은 만들지 않습니다.
    private void PointerMovedOnCanvas(object sender, PointerRoutedEventArgs e)
    {
        if (_operation is null || _pointerId != e.Pointer.PointerId) return;
        _pointerPoint = e.GetCurrentPoint(_scroll).Position;
        if (_operation == "seek")
            Requested?.Invoke(this, new("seek", Guid.Empty,
                TimeSpan.FromSeconds(Math.Clamp((_pointerPoint.X + _scroll.HorizontalOffset) / PixelsPerSecond, 0, TotalSeconds))));
        else if (Math.Abs(_pointerPoint.X - _pressPoint.X) >= 4 || _dragging)
        {
            _dragging = true;
            UpdateDragTarget();
            _autoScroll.Start();
        }
        e.Handled = true;
    }

    // 포인터를 놓으면 드래그 전체를 하나의 편집 명령으로 확정합니다.
    private void PointerReleasedOnCanvas(object sender, PointerRoutedEventArgs e)
    {
        if (_pointerId != e.Pointer.PointerId) return;
        _pointerPoint = e.GetCurrentPoint(_scroll).Position;
        if (_dragging) UpdateDragTarget();
        var operation = _operation;
        var clip = _pressedClip;
        var target = _target;
        var wasDragging = _dragging;
        var value = !wasDragging || clip is null ? TimeSpan.Zero : operation == "move"
            ? TimeSpan.FromSeconds(target) : TrimSourceAtTarget(clip, operation, target);
        CancelInteraction();
        if (wasDragging && operation is not null && clip is not null)
        {
            Requested?.Invoke(this, new(operation, clip.Id, value));
        }
        e.Handled = true;
    }

    // 포인터 소유권을 잃은 편집은 원본 프로젝트에 반영하지 않습니다.
    private void PointerCanceledOnCanvas(object sender, PointerRoutedEventArgs e)
    {
        if (_operation is not null && _pointerId == e.Pointer.PointerId) CancelInteraction();
    }

    // 스냅 거리와 원래 몸통을 잡은 위치를 시간 좌표에 반영합니다.
    private void UpdateDragTarget()
    {
        var seconds = (_pointerPoint.X + _scroll.HorizontalOffset) / PixelsPerSecond - (_operation == "move" ? _grabOffset : 0);
        _target = _operation is "trim-start" or "trim-end" ? seconds : Math.Max(0, seconds);
        if (_operation is "move" || _assetDrag is not null) _target = Math.Min(TotalSeconds, _target);
        if (SnapEnabled)
        {
            var positions = new List<double> { 0, Playhead.TotalSeconds };
            decimal sourceStart = 0;
            foreach (var clip in _project.Clips)
            {
                sourceStart += (clip.SourceOut - clip.SourceIn).Ticks;
                positions.Add(TimelineSeconds(sourceStart));
            }
            var nearest = positions.MinBy(value => Math.Abs(value - _target));
            if (Math.Abs(nearest - _target) * PixelsPerSecond <= 8) _target = nearest;
        }
        if (_pressedClip is { } pressed && _operation is "trim-start" or "trim-end")
        {
            var source = TrimSourceAtTarget(pressed, _operation, _target);
            _target = ClipStart(pressed.Id) + (source - pressed.SourceIn).TotalSeconds / Speed;
            TrimPreviewRequested?.Invoke(this, new(_operation, pressed.Id, source));
        }
        Render();
    }

    // 트림 표시와 확정 값을 원본 프레임·최소 길이·원본 상한에 맞춥니다.
    private TimeSpan TrimSourceAtTarget(VideoTimelineClip clip, string? operation, double target)
    {
        var sourceEnd = AssetDuration?.Invoke(clip.AssetId) ?? TimeSpan.MaxValue;
        var seconds = Math.Clamp(clip.SourceIn.TotalSeconds + (target - ClipStart(clip.Id)) * Speed,
            0, sourceEnd.TotalSeconds);
        var frame = (decimal)TimeSpan.TicksPerSecond * _project.Settings.FrameRateDenominator /
            _project.Settings.FrameRateNumerator * (decimal)Speed;
        var minimum = Math.Max(1, decimal.Floor(frame));
        var ticks = decimal.Round(decimal.Round((decimal)seconds * TimeSpan.TicksPerSecond / frame) * frame);
        var lower = operation == "trim-end" ? clip.SourceIn.Ticks + minimum : 0;
        var upper = operation == "trim-start" ? clip.SourceOut.Ticks - minimum : (decimal)sourceEnd.Ticks;
        return TimeSpan.FromTicks((long)Math.Clamp(ticks, lower, Math.Max(lower, upper)));
    }

    // 화면 가장자리에서 연속 드래그하면 시간축만 가로로 이동합니다.
    private void AutoScrollTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!_dragging) { _autoScroll.Stop(); return; }
        var x = _pointerPoint.X;
        var delta = x < 28 ? -14 : x > VisibleWidth - 28 ? 14 : 0;
        if (delta == 0) return;
        var before = _scroll.HorizontalOffset;
        var next = Math.Clamp(before + delta, 0, Math.Max(0, _canvas.Width - VisibleWidth));
        _scroll.ChangeView(next, null, null, true);
    }

    // Ctrl 휠은 커서 아래 시각을 고정한 시간축 확대·축소로 처리합니다.
    private void WheelChangedOnCanvas(object sender, PointerRoutedEventArgs e)
    {
        if (!IsControlDown()) return;
        if (IsInteracting) { e.Handled = true; return; }
        var pointer = e.GetCurrentPoint(_canvas);
        SetZoom(PixelsPerSecond * (pointer.Properties.MouseWheelDelta > 0 ? 1.2 : 1 / 1.2),
            (e.GetCurrentPoint(_scroll).Position.X + (_pendingZoomOffset ?? _scroll.HorizontalOffset)) / PixelsPerSecond);
        e.Handled = true;
    }

    // 같은 편집창의 영상 목록에서 온 드래그만 삽입 후보로 표시합니다.
    private void AssetDragOver(object sender, DragEventArgs e)
    {
        if (_assetDrag is null || _unloaded || !e.DataView.Contains(StandardDataFormats.Text))
        { e.AcceptedOperation = DataPackageOperation.None; return; }
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "타임라인에 삽입";
        _pointerPoint = e.GetPosition(_scroll);
        _dragging = true;
        UpdateDragTarget();
        _autoScroll.Start();
        e.Handled = true;
    }

    // 시간축을 벗어나면 드롭 위치 표시와 자동 스크롤만 중단합니다.
    private void AssetDragLeave(object sender, DragEventArgs e)
    {
        _dragging = false;
        _autoScroll.Stop();
        Render();
    }

    // 식별자 일치와 유효 드롭을 확인한 후 하나의 삽입 요청을 전달합니다.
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
            UpdateDragTarget();
            var target = _target;
            _dragging = false;
            _autoScroll.Stop();
            if (asset is not null && e.DataView.Contains(StandardDataFormats.Text)
                && await e.DataView.GetTextAsync() == $"EzShot.VideoAsset:{asset:D}"
                && !_unloaded && version == _interactionVersion && _assetDrag == asset && _project.ProjectId == projectId)
            {
                CancelInteraction();
                Requested?.Invoke(this, new("insert", asset.Value, TimeSpan.FromSeconds(target)));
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

    // 클립 시작 시각을 누적 구간에서 찾습니다.
    private double ClipStart(Guid id)
    {
        decimal sourceStart = 0;
        foreach (var clip in _project.Clips)
        {
            if (clip.Id == id) return TimelineSeconds(sourceStart);
            sourceStart += (clip.SourceOut - clip.SourceIn).Ticks;
        }
        return TimelineSeconds(sourceStart);
    }

    // 모델과 같은 누적 원본 틱 반올림으로 표시 경계의 오차 누적을 막습니다.
    private double TimelineSeconds(decimal sourceTicks) => sourceTicks == 0 ? 0
        : (double)decimal.Round(sourceTicks / (decimal)Speed) / TimeSpan.TicksPerSecond;

    // 배경 도형을 입력 판정에 개입하지 않도록 생성합니다.
    private Rectangle AddRectangle(double x, double y, double width, double height, Brush fill)
    {
        var rectangle = new Rectangle { Width = Math.Max(0, width), Height = height, Fill = fill, IsHitTestVisible = false };
        Canvas.SetLeft(rectangle, x); Canvas.SetTop(rectangle, y); _visuals.Children.Add(rectangle);
        return rectangle;
    }

    // 긴 이름은 화면 안에서 생략하고 표시 요소의 포인터 판정을 끕니다.
    private void AddLabel(string text, double x, double y, double width, double size)
    {
        var label = new TextBlock { Text = text, FontSize = size, Foreground = Brush(229, 229, 232),
            Width = Math.Max(1, width), TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false };
        Canvas.SetLeft(label, x); Canvas.SetTop(label, y); _visuals.Children.Add(label);
    }

    // 시간 눈금과 툴팁에 사용하는 표시 문자열을 만듭니다.
    internal static string FormatTime(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(@"hh\:mm\:ss\.fff");

    // 테마와 독립적인 편집기 전용 색상을 생성합니다.
    private static SolidColorBrush Brush(byte r, byte g, byte b) => new(Windows.UI.Color.FromArgb(255, r, g, b));

    // WinUI의 현재 키 상태를 확인해 입력칸 밖의 조합 키를 판별합니다.
    internal static bool IsControlDown() => (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
        & Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
}
