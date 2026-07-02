using System.Runtime.InteropServices;
using EzShot.App.Services;
using EzShot.Core.Capture;
using EzShot.Core.Display;
using EzShot.Core.Recording;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Media.Playback;
using Windows.Media.Core;
using Windows.Storage;
using Windows.Graphics;
using Windows.UI;

namespace EzShot.App.Views;

public sealed partial class RecordingSaveDialog : Window
{
    private static readonly Color TitleBarSurfaceColor = Color.FromArgb(255, 32, 32, 32);
    private static readonly Color TitleBarButtonForegroundColor = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color TitleBarButtonHoverBackgroundColor = Color.FromArgb(255, 45, 45, 45);
    private static readonly Color TitleBarButtonPressedBackgroundColor = Color.FromArgb(255, 58, 58, 58);
    private static PointInt32? _lastClosedPosition;
    private const double TrimTimelineHorizontalPadding = 12d;
    private const double TrimThumbWidth = 12d;

    private readonly TimeSpan _duration;
    private readonly ScreenRect _sourceRect;
    private readonly int _sourceFrameRate;
    private readonly bool _includeSystemAudio;
    private readonly Func<CancellationToken, Task<string>> _createPreviewAsync;
    private readonly CancellationTokenSource _previewCancellation = new();
    private readonly DispatcherQueueTimer _previewPlaybackTimer;

    private string? _previewPath;
    private CursorPoint _windowDragStartCursorPosition;
    private PointInt32 _windowDragStartPosition;
    private bool _isClosed;
    private bool _isLoadingOptions;
    private bool _isPreviewLoadingStarted;
    private bool _isPreviewLoopPlaybackRequested;
    private bool _isWindowDragging;
    private RecordingTrimRange _trimRange;
    private TaskCompletionSource<bool>? _saveResultCompletion;

    public RecordingSaveDialog(TimeSpan duration, ScreenRect sourceRect, bool includeSystemAudio)
        : this(
            duration,
            sourceRect,
            includeSystemAudio,
            sourceFrameRate: 30,
            _ => Task.FromException<string>(
                new InvalidOperationException("미리보기 생성 함수가 연결되지 않았습니다.")))
    {
    }

    public RecordingSaveDialog(
        VideoEditSource source,
        Func<CancellationToken, Task<string>> createPreviewAsync)
        : this(
            source.Duration,
            source.SourceRect,
            source.IncludeAudio,
            source.SourceFrameRate,
            createPreviewAsync)
    {
    }

    public RecordingSaveDialog(
        TimeSpan duration,
        ScreenRect sourceRect,
        bool includeSystemAudio,
        int sourceFrameRate,
        Func<CancellationToken, Task<string>> createPreviewAsync)
    {
        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceRect), "녹화 영역 크기는 0보다 커야 합니다.");
        }

        if (sourceFrameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceFrameRate), "원본 FPS는 0보다 커야 합니다.");
        }

        InitializeComponent();
        _previewPlaybackTimer = DispatcherQueue.CreateTimer();
        _previewPlaybackTimer.Interval = TimeSpan.FromMilliseconds(100);
        _previewPlaybackTimer.IsRepeating = true;
        _previewPlaybackTimer.Tick += PreviewPlaybackTimer_Tick;
        if (PreviewPlayer.MediaPlayer is not null)
        {
            PreviewPlayer.MediaPlayer.MediaEnded += PreviewMediaPlayer_MediaEnded;
        }
        ApplyIntegratedTitleBar();

        var initialWindowSize = WindowSizingPolicy.GetRecordingSaveWindowSize(AppWindow, _lastClosedPosition);
        AppWindow.Resize(initialWindowSize);
        RestoreLastClosedPosition(initialWindowSize);

        _duration = duration > TimeSpan.Zero ? duration : TimeSpan.Zero;
        _sourceRect = sourceRect;
        _sourceFrameRate = sourceFrameRate;
        _includeSystemAudio = includeSystemAudio;
        _createPreviewAsync = createPreviewAsync ?? throw new ArgumentNullException(nameof(createPreviewAsync));
        _trimRange = RecordingTrimRange.Full(_duration);

        ConfigureBitrateSlider();
        DurationText.Text = $"녹화 시간: {FormatDuration(_duration)}";
        FormatComboBox.SelectionChanged += SaveOption_SelectionChanged;
        ResolutionScaleComboBox.SelectionChanged += SaveOption_SelectionChanged;
        OutputFrameRateComboBox.SelectionChanged += SaveOption_SelectionChanged;
        GifPaletteColorCountComboBox.SelectionChanged += SaveOption_SelectionChanged;
        Closed += RecordingSaveDialog_Closed;
        PopulateOutputFrameRates();
        InitializeBitrate();
        InitializeTrimControls();
        UpdatePreviewPlaybackVisuals();
        UpdateEstimate();
    }

    public RecordingSaveFormat SelectedFormat => FormatComboBox.SelectedIndex == 1
        ? RecordingSaveFormat.Gif
        : RecordingSaveFormat.Mp4;

    public RecordingResolutionScale SelectedResolutionScale => ResolutionScaleComboBox.SelectedIndex switch
    {
        1 => RecordingResolutionScale.ThreeQuarter,
        2 => RecordingResolutionScale.Half,
        _ => RecordingResolutionScale.Full
    };

    public string? PreviewPath => _previewPath;

    public RecordingTrimRange SelectedTrimRange => _trimRange;

    public Task<bool> ShowSaveWindowAsync()
    {
        if (_saveResultCompletion is not null)
        {
            throw new InvalidOperationException("녹화 저장창은 한 번만 표시할 수 있습니다.");
        }

        _saveResultCompletion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Activate();
        StartPreviewLoading();
        return _saveResultCompletion.Task;
    }

    public void CloseAfterSavePathPicker()
    {
        if (_isClosed)
        {
            return;
        }

        Close();
    }

    public void RestoreAfterCanceledSavePathPicker()
    {
        if (_isClosed)
        {
            return;
        }

        SaveRecordingButton.IsEnabled = true;
        CancelRecordingSaveButton.IsEnabled = true;
        _saveResultCompletion = null;
        Activate();
    }

    public IDisposable SuspendTopmostForModalDialog()
    {
        SetAlwaysOnTop(false);
        return new TopmostRestoreScope(this);
    }

    public RecordingSaveSelection CreateSelection()
    {
        return SelectedFormat == RecordingSaveFormat.Gif
            ? RecordingSaveSelection.ForGif(
                SelectedResolutionScale,
                SelectedOutputFrameRate,
                SelectedTrimRange,
                RecordingSaveQualityFactory.CreateGifQuality(
                    _sourceRect,
                    SelectedResolutionScale,
                    SelectedOutputFrameRate,
                    _sourceFrameRate,
                    SelectedGifPaletteColorCount))
            : RecordingSaveSelection.ForMp4(
                SelectedResolutionScale,
                SelectedOutputFrameRate,
                SelectedBitrateBitsPerSecond,
                SelectedTrimRange,
                RecordingSaveQualityFactory.CreateMp4Quality(
                    _sourceRect,
                    SelectedResolutionScale,
                    SelectedOutputFrameRate,
                    _sourceFrameRate,
                    SelectedBitrateBitsPerSecond,
                    _includeSystemAudio));
    }

    private void RecordingSaveDialog_Closed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        SaveLastClosedPosition();
        _saveResultCompletion?.TrySetResult(false);
        _previewPlaybackTimer.Stop();
        _previewPlaybackTimer.Tick -= PreviewPlaybackTimer_Tick;
        if (PreviewPlayer.MediaPlayer is not null)
        {
            PreviewPlayer.MediaPlayer.MediaEnded -= PreviewMediaPlayer_MediaEnded;
        }
        _previewCancellation.Cancel();
        PreviewPlayer.Source = null;
        _previewCancellation.Dispose();
        CancelWindowDrag();
    }

    private void StartPreviewLoading()
    {
        if (_isPreviewLoadingStarted)
        {
            return;
        }

        _isPreviewLoadingStarted = true;
        _ = LoadPreviewAsync();
    }

    private void SaveRecordingButton_Click(object sender, RoutedEventArgs e)
    {
        SaveRecordingButton.IsEnabled = false;
        CancelRecordingSaveButton.IsEnabled = false;
        _saveResultCompletion?.TrySetResult(true);
    }

    private void CancelRecordingSaveButton_Click(object sender, RoutedEventArgs e)
    {
        CancelSaveAndClose();
    }

    private void CancelSaveAndClose()
    {
        _saveResultCompletion?.TrySetResult(false);
        Close();
    }

    private void RestoreTopmostAfterModalDialog()
    {
        if (!_isClosed)
        {
            SetAlwaysOnTop(true);
        }
    }

    private void SetAlwaysOnTop(bool isAlwaysOnTop)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = isAlwaysOnTop;
        }
    }

    private void SaveWindowRoot_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        StartWindowDrag(e);
    }

    private void SaveWindowRoot_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        MoveWindowWithPointer(e);
    }

    private void SaveWindowRoot_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        FinishWindowDrag(e);
    }

    private void SaveWindowRoot_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        FinishWindowDrag(e);
    }

    private void SaveWindowRoot_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _isWindowDragging = false;
    }

    private void StartWindowDrag(PointerRoutedEventArgs e)
    {
        var pointerPoint = e.GetCurrentPoint(SaveWindowRoot);
        if (!pointerPoint.Properties.IsLeftButtonPressed
            || !CanStartWindowDrag(e.OriginalSource as DependencyObject)
            || !TryGetCursorPosition(out var cursorPosition))
        {
            return;
        }

        _windowDragStartCursorPosition = cursorPosition;
        _windowDragStartPosition = AppWindow.Position;
        _isWindowDragging = true;
        SaveWindowRoot.CapturePointer(e.Pointer);
        SaveWindowRoot.Focus(FocusState.Programmatic);
        e.Handled = true;
    }

    private void MoveWindowWithPointer(PointerRoutedEventArgs e)
    {
        if (!_isWindowDragging)
        {
            return;
        }

        var pointerPoint = e.GetCurrentPoint(SaveWindowRoot);
        if (!pointerPoint.Properties.IsLeftButtonPressed)
        {
            CancelWindowDrag();
            return;
        }

        if (!TryGetCursorPosition(out var cursorPosition))
        {
            return;
        }

        AppWindow.Move(new PointInt32(
            _windowDragStartPosition.X + cursorPosition.X - _windowDragStartCursorPosition.X,
            _windowDragStartPosition.Y + cursorPosition.Y - _windowDragStartCursorPosition.Y));
        e.Handled = true;
    }

    private void FinishWindowDrag(PointerRoutedEventArgs e)
    {
        if (!_isWindowDragging)
        {
            return;
        }

        CancelWindowDrag();
        e.Handled = true;
    }

    private void CancelWindowDrag()
    {
        if (!_isWindowDragging)
        {
            return;
        }

        _isWindowDragging = false;
        SaveWindowRoot.ReleasePointerCaptures();
    }

    private void SaveLastClosedPosition()
    {
        _lastClosedPosition = AppWindow.Position;
    }

    private void RestoreLastClosedPosition(SizeInt32 initialWindowSize)
    {
        if (_lastClosedPosition is null)
        {
            return;
        }

        MoveToResolvedLastClosedPosition(_lastClosedPosition.Value, initialWindowSize);
    }

    private void MoveToResolvedLastClosedPosition(PointInt32 savedPosition, SizeInt32 windowSize)
    {
        try
        {
            var requestedBounds = new ScreenRect(
                savedPosition.X,
                savedPosition.Y,
                windowSize.Width,
                windowSize.Height);
            var resolvedBounds = WindowPlacementPolicy.ResolveVisibleBounds(
                requestedBounds,
                AppServices.DisplayMonitors.GetMonitors());

            AppWindow.Move(new PointInt32(resolvedBounds.X, resolvedBounds.Y));
        }
        catch (InvalidOperationException)
        {
            AppWindow.Move(savedPosition);
        }
    }

    private void ApplyIntegratedTitleBar()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(WindowTitleBar);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
        }

        ApplyTitleBarColors(AppWindow.TitleBar);
    }

    private static void ApplyTitleBarColors(AppWindowTitleBar titleBar)
    {
        titleBar.BackgroundColor = TitleBarSurfaceColor;
        titleBar.InactiveBackgroundColor = TitleBarSurfaceColor;
        titleBar.ButtonBackgroundColor = TitleBarSurfaceColor;
        titleBar.ButtonForegroundColor = TitleBarButtonForegroundColor;
        titleBar.ButtonInactiveBackgroundColor = TitleBarSurfaceColor;
        titleBar.ButtonInactiveForegroundColor = TitleBarButtonForegroundColor;
        titleBar.ButtonHoverBackgroundColor = TitleBarButtonHoverBackgroundColor;
        titleBar.ButtonHoverForegroundColor = TitleBarButtonForegroundColor;
        titleBar.ButtonPressedBackgroundColor = TitleBarButtonPressedBackgroundColor;
        titleBar.ButtonPressedForegroundColor = TitleBarButtonForegroundColor;
    }

    private bool CanStartWindowDrag(DependencyObject? source)
    {
        var current = source;
        while (current is not null && !ReferenceEquals(current, SaveWindowRoot))
        {
            if (current is FrameworkElement element && IsInteractiveElement(element))
            {
                return false;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return true;
    }

    private static bool IsInteractiveElement(FrameworkElement element)
    {
        return element is ButtonBase
            or Selector
            or Slider
            or Thumb
            or MediaPlayerElement
            or TextBox
            or RichEditBox
            or ScrollViewer
            or ScrollBar
            or ListViewBase
            or ListViewItem
            || element.Name is "PreviewSurface" or "PreviewViewport" or "PreviewPlayer";
    }

    private static bool TryGetCursorPosition(out CursorPoint point)
    {
        return GetCursorPos(out point);
    }

    private void InitializeTrimControls()
    {
        UpdateTrimVisuals();
    }

    private void PreviewTimelineCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateTrimVisuals();
        UpdatePreviewPlaybackVisuals();
    }

    private void PreviewTimelineCanvas_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (IsThumbSource(e.OriginalSource as DependencyObject))
        {
            return;
        }

        var position = e.GetPosition(PreviewTimelineCanvas);
        SeekPreviewTo(PixelsToTime(position.X - TrimTimelineHorizontalPadding));
    }

    private void TrimStartThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        MoveTrimThumb(TrimStartThumb, e.HorizontalChange, isStartThumb: true);
        UpdateTrimRangeFromThumbs();
        SeekPreviewToTrimStart();
    }

    private void TrimEndThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        MoveTrimThumb(TrimEndThumb, e.HorizontalChange, isStartThumb: false);
        UpdateTrimRangeFromThumbs();
    }

    private void MoveTrimThumb(Thumb thumb, double horizontalChange, bool isStartThumb)
    {
        var timelineWidth = GetTrimTimelineWidth();
        if (timelineWidth <= 0)
        {
            return;
        }

        var currentCenter = GetThumbCenter(thumb, isStartThumb);
        var nextCenter = currentCenter + horizontalChange;
        var minCenter = TrimTimelineHorizontalPadding;
        var maxCenter = TrimTimelineHorizontalPadding + timelineWidth;
        var minimumDurationPixels = TimeToPixels(RecordingTrimRange.MinimumDuration);

        if (isStartThumb)
        {
            maxCenter = GetThumbCenter(TrimEndThumb, isStartThumb: false) - minimumDurationPixels;
        }
        else
        {
            minCenter = GetThumbCenter(TrimStartThumb, isStartThumb: true) + minimumDurationPixels;
        }

        if (maxCenter < minCenter)
        {
            return;
        }

        SetTrimThumbCenter(thumb, Math.Clamp(nextCenter, minCenter, maxCenter));
    }

    private void UpdateTrimRangeFromThumbs()
    {
        var start = PixelsToTime(GetThumbCenter(TrimStartThumb, isStartThumb: true) - TrimTimelineHorizontalPadding);
        var end = PixelsToTime(GetThumbCenter(TrimEndThumb, isStartThumb: false) - TrimTimelineHorizontalPadding);

        _trimRange = RecordingTrimRange.Create(start, end, _duration);
        UpdateTrimVisuals();
        KeepPreviewPositionInsideTrimRange();
        UpdateEstimate();
        UpdatePreviewPlaybackVisuals();
    }

    private void UpdateTrimVisuals()
    {
        var timelineWidth = GetTrimTimelineWidth();
        if (timelineWidth <= 0)
        {
            return;
        }

        var startCenter = TrimTimelineHorizontalPadding + TimeToPixels(_trimRange.Start);
        var endCenter = TrimTimelineHorizontalPadding + TimeToPixels(_trimRange.End);

        PreviewFullRangeRectangle.Width = timelineWidth;
        SetTrimThumbCenter(TrimStartThumb, startCenter);
        SetTrimThumbCenter(TrimEndThumb, endCenter);
        Canvas.SetLeft(TrimSelectedRangeRectangle, startCenter);
        TrimSelectedRangeRectangle.Width = Math.Max(0, endCenter - startCenter);
    }

    private void SeekPreviewToTrimStart()
    {
        SeekPreviewTo(_trimRange.Start);
    }

    private void SeekPreviewTo(TimeSpan position)
    {
        try
        {
            if (PreviewPlayer.MediaPlayer is not null)
            {
                PreviewPlayer.MediaPlayer.Position = ClampToTrimRange(position);
                UpdatePreviewPlaybackVisuals();
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private double GetTrimTimelineWidth()
    {
        var width = PreviewTimelineCanvas.ActualWidth;
        if (width <= 0 && !double.IsNaN(PreviewTimelineCanvas.Width))
        {
            width = PreviewTimelineCanvas.Width;
        }

        return Math.Max(0, width - (TrimTimelineHorizontalPadding * 2));
    }

    private double GetThumbCenter(Thumb thumb, bool isStartThumb)
    {
        var left = Canvas.GetLeft(thumb);
        if (!double.IsNaN(left))
        {
            return left + (TrimThumbWidth / 2d);
        }

        return isStartThumb
            ? TrimTimelineHorizontalPadding
            : TrimTimelineHorizontalPadding + GetTrimTimelineWidth();
    }

    private static double GetThumbLeftFromCenter(double center)
    {
        return center - (TrimThumbWidth / 2d);
    }

    private static void SetTrimThumbCenter(Thumb thumb, double center)
    {
        Canvas.SetLeft(thumb, GetThumbLeftFromCenter(center));
    }

    private double TimeToPixels(TimeSpan value)
    {
        if (_duration <= TimeSpan.Zero)
        {
            return 0;
        }

        var clampedSeconds = Math.Clamp(value.TotalSeconds, 0, _duration.TotalSeconds);
        return GetTrimTimelineWidth() * clampedSeconds / _duration.TotalSeconds;
    }

    private TimeSpan PixelsToTime(double pixels)
    {
        var timelineWidth = GetTrimTimelineWidth();
        if (timelineWidth <= 0 || _duration <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        var normalized = Math.Clamp(pixels / timelineWidth, 0, 1);
        return TimeSpan.FromSeconds(_duration.TotalSeconds * normalized);
    }

    private void PreviewPlayPauseButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PreviewPlayer.MediaPlayer is null)
            {
                return;
            }

            if (PreviewPlayer.MediaPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
            {
                _isPreviewLoopPlaybackRequested = false;
                PreviewPlayer.MediaPlayer.Pause();
            }
            else
            {
                _isPreviewLoopPlaybackRequested = true;
                KeepPreviewPositionInsideTrimRange();
                PreviewPlayer.MediaPlayer.Play();
            }

            UpdatePreviewPlaybackVisuals();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void PreviewPlaybackTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        EnsurePreviewStaysInTrimRange();
        UpdatePreviewPlaybackVisuals();
    }

    private void PreviewMediaPlayer_MediaEnded(MediaPlayer sender, object args)
    {
        if (!_isPreviewLoopPlaybackRequested || _isClosed)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(RestartPreviewTrimLoop);
    }

    private void EnsurePreviewStaysInTrimRange()
    {
        try
        {
            if (!_isPreviewLoopPlaybackRequested
                || PreviewPlayer.MediaPlayer is null
                || PreviewPlayer.MediaPlayer.PlaybackSession.PlaybackState != MediaPlaybackState.Playing)
            {
                return;
            }

            var position = ClampToDuration(PreviewPlayer.MediaPlayer.Position);
            if (position < _trimRange.Start || position >= _trimRange.End)
            {
                RestartPreviewTrimLoop();
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void RestartPreviewTrimLoop()
    {
        try
        {
            if (!_isPreviewLoopPlaybackRequested || _isClosed || PreviewPlayer.MediaPlayer is null)
            {
                return;
            }

            PreviewPlayer.MediaPlayer.Position = _trimRange.Start;
            PreviewPlayer.MediaPlayer.Play();
            UpdatePreviewPlaybackVisuals();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void KeepPreviewPositionInsideTrimRange()
    {
        try
        {
            if (PreviewPlayer.MediaPlayer is null)
            {
                return;
            }

            var position = ClampToDuration(PreviewPlayer.MediaPlayer.Position);
            if (position < _trimRange.Start || position >= _trimRange.End)
            {
                PreviewPlayer.MediaPlayer.Position = _trimRange.Start;
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void UpdatePreviewPlaybackVisuals()
    {
        PreviewTotalTimeText.Text = FormatPlayerTime(_duration);

        try
        {
            if (PreviewPlayer.MediaPlayer is null)
            {
                PreviewCurrentTimeText.Text = FormatPlayerTime(TimeSpan.Zero);
                PreviewPlayPauseIcon.Symbol = Symbol.Play;
                UpdatePreviewPositionVisual(TimeSpan.Zero);
                return;
            }

            var position = ClampToDuration(PreviewPlayer.MediaPlayer.Position);
            PreviewCurrentTimeText.Text = FormatPlayerTime(position);
            if (PreviewPlayer.MediaPlayer.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
            {
                PreviewPlayPauseIcon.Symbol = Symbol.Pause;
            }
            else
            {
                PreviewPlayPauseIcon.Symbol = Symbol.Play;
            }

            UpdatePreviewPositionVisual(position);
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void UpdatePreviewPositionVisual(TimeSpan position)
    {
        var timelineWidth = GetTrimTimelineWidth();
        if (timelineWidth <= 0)
        {
            return;
        }

        Canvas.SetLeft(
            PreviewPositionRectangle,
            TrimTimelineHorizontalPadding + TimeToPixels(position));
    }

    private TimeSpan ClampToDuration(TimeSpan value)
    {
        if (_duration <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        if (value < TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        return value > _duration ? _duration : value;
    }

    private TimeSpan ClampToTrimRange(TimeSpan value)
    {
        var start = ClampToDuration(_trimRange.Start);
        var end = ClampToDuration(_trimRange.End);
        if (end <= start)
        {
            return start;
        }

        if (value < start)
        {
            return start;
        }

        if (value >= end)
        {
            return end - TimeSpan.FromMilliseconds(1);
        }

        return value;
    }

    private static string FormatPlayerTime(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}";
        }

        return $"{(int)duration.TotalMinutes}:{duration.Seconds:00}.{duration.Milliseconds / 100}";
    }

    private static bool IsThumbSource(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is Thumb)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private async Task LoadPreviewAsync()
    {
        var cancellationToken = _previewCancellation.Token;
        PreviewPlayer.Visibility = Visibility.Collapsed;
        PreviewControlOverlay.Visibility = Visibility.Collapsed;
        PreviewPlayPauseButton.IsEnabled = false;
        PreviewStatusText.Visibility = Visibility.Visible;
        PreviewStatusText.Text = "미리보기 생성 중...";

        try
        {
            _previewPath = await _createPreviewAsync(cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            if (_isClosed)
            {
                return;
            }

            var file = await StorageFile.GetFileFromPathAsync(_previewPath);
            cancellationToken.ThrowIfCancellationRequested();
            if (_isClosed)
            {
                return;
            }

            PreviewPlayer.Source = MediaSource.CreateFromStorageFile(file);
            PreviewPlayer.Visibility = Visibility.Visible;
            PreviewControlOverlay.Visibility = Visibility.Visible;
            PreviewPlayPauseButton.IsEnabled = true;
            PreviewStatusText.Visibility = Visibility.Collapsed;
            UpdateTrimVisuals();
            UpdatePreviewPlaybackVisuals();
            _previewPlaybackTimer.Start();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            PreviewPlayer.Visibility = Visibility.Collapsed;
            PreviewControlOverlay.Visibility = Visibility.Collapsed;
            PreviewPlayPauseButton.IsEnabled = false;
            PreviewStatusText.Visibility = Visibility.Visible;
            PreviewStatusText.Text = $"미리보기를 생성할 수 없습니다. 저장은 계속 진행할 수 있습니다.{Environment.NewLine}{ex.Message}";
        }
    }

    private void SaveOption_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingOptions)
        {
            return;
        }

        UpdateEstimate();
    }

    private void BitrateSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_isLoadingOptions)
        {
            return;
        }

        UpdateEstimate();
    }

    private void UpdateEstimate()
    {
        var selection = CreateSelection();
        if (selection.Format == RecordingSaveFormat.Mp4)
        {
            BitratePanel.Visibility = Visibility.Visible;
            GifPaletteColorCountPanel.Visibility = Visibility.Collapsed;
            var bytes = RecordingSizeEstimator.EstimateMp4Bytes(selection.Mp4Quality, _trimRange.Duration);
            QualitySummaryText.Text = FormatMp4Summary(selection.Mp4Quality);
            BitrateValueText.Text = $"선택 비트레이트: {FormatMbps(selection.Mp4Quality.VideoBitrateBitsPerSecond)}";
            RecommendedBitrateText.Text = $"추천 비트레이트: {FormatMbps(GetRecommendedBitrateBitsPerSecond())}";
            EstimatedSizeText.Text = $"예상 용량: {FormatBytes(bytes)}";
            AudioPolicyText.Text = selection.Mp4Quality.IncludeSystemAudio
                ? "MP4 예상 용량은 시스템 소리 비트레이트를 포함합니다."
                : "MP4 예상 용량은 현재 영상 스트림 기준입니다.";
            return;
        }

        BitratePanel.Visibility = Visibility.Collapsed;
        GifPaletteColorCountPanel.Visibility = Visibility.Visible;
        var range = RecordingSizeEstimator.EstimateGifBytesRange(selection.GifQuality, _trimRange.Duration);
        QualitySummaryText.Text = FormatGifSummary(selection.GifQuality);
        EstimatedSizeText.Text = $"예상 용량: {FormatBytes(range.MinBytes)} - {FormatBytes(range.MaxBytes)}";
        AudioPolicyText.Text = "GIF 저장은 오디오를 포함하지 않습니다.";
    }

    private void ConfigureBitrateSlider()
    {
        BitrateSlider.Value = 1d;
        BitrateSlider.Minimum = 1d;
        BitrateSlider.Maximum = 50d;
        BitrateSlider.StepFrequency = 0.1d;
    }

    private int SelectedOutputFrameRate
    {
        get
        {
            if (OutputFrameRateComboBox.SelectedItem is ComboBoxItem item
                && int.TryParse(item.Content?.ToString(), out var frameRate)
                && frameRate > 0)
            {
                return frameRate;
            }

            return _sourceFrameRate;
        }
    }

    private int SelectedGifPaletteColorCount
    {
        get
        {
            if (GifPaletteColorCountComboBox.SelectedItem is ComboBoxItem item)
            {
                var content = item.Content?.ToString();
                var value = item.Tag?.ToString()
                    ?? content?.Replace("색", string.Empty, StringComparison.Ordinal);
                if (int.TryParse(value, out var paletteColorCount) && paletteColorCount > 0)
                {
                    return paletteColorCount;
                }
            }

            return GifQuality.DefaultPaletteColorCount;
        }
    }

    private int SelectedBitrateBitsPerSecond
    {
        get
        {
            var bitrateMbps = Math.Max(1d, BitrateSlider.Value);
            return (int)Math.Round(bitrateMbps * 1_000_000d, MidpointRounding.AwayFromZero);
        }
    }

    private void PopulateOutputFrameRates()
    {
        _isLoadingOptions = true;
        OutputFrameRateComboBox.Items.Clear();

        var frameRates = new SortedSet<int>(
            new[] { 10, 12, 15, 24, 30, 60 }
                .Where(frameRate => frameRate <= _sourceFrameRate))
        {
            _sourceFrameRate
        };

        foreach (var frameRate in frameRates)
        {
            OutputFrameRateComboBox.Items.Add(new ComboBoxItem
            {
                Content = frameRate.ToString()
            });
        }

        OutputFrameRateComboBox.SelectedIndex = Math.Max(0, OutputFrameRateComboBox.Items.Count - 1);
        _isLoadingOptions = false;
    }

    private void InitializeBitrate()
    {
        _isLoadingOptions = true;
        BitrateSlider.Value = GetRecommendedBitrateBitsPerSecond() / 1_000_000d;
        _isLoadingOptions = false;
    }

    private int GetRecommendedBitrateBitsPerSecond()
    {
        var quality = RecordingSaveQualityFactory.CreateMp4Quality(
            _sourceRect,
            SelectedResolutionScale,
            SelectedOutputFrameRate,
            _sourceFrameRate,
            1_000_000,
            _includeSystemAudio);

        return RecordingSaveQualityFactory.RecommendBitrateBitsPerSecond(
            quality.Width,
            quality.Height,
            quality.Fps);
    }

    private static string FormatMp4Summary(Mp4Quality quality)
    {
        return $"{quality.Width}x{quality.Height}, {quality.Fps} FPS, 영상 {quality.VideoBitrateBitsPerSecond / 1_000_000d:F1} Mbps";
    }

    private static string FormatGifSummary(GifQuality quality)
    {
        var palette = quality.PaletteQuality switch
        {
            GifPaletteQuality.SmallSize => "작은 용량 팔레트",
            GifPaletteQuality.HighQuality => "고화질 팔레트",
            _ => "균형 팔레트"
        };

        return $"{quality.Width}x{quality.Height}, {quality.Fps} FPS, {palette}, {quality.PaletteColorCount}색";
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours}시간 {duration.Minutes}분 {duration.Seconds}초";
        }

        if (duration.TotalMinutes >= 1)
        {
            return $"{duration.Minutes}분 {duration.Seconds}초";
        }

        if (duration.TotalMinutes < 1)
        {
            return $"{duration.TotalSeconds:F1}초";
        }

        return $"{duration.Seconds}초";
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 MB";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var unitIndex = 0;
        var value = (double)bytes;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return value >= 10 ? $"{value:F0} {units[unitIndex]}" : $"{value:F1} {units[unitIndex]}";
    }

    private static string FormatMbps(int bitsPerSecond)
    {
        return $"{bitsPerSecond / 1_000_000d:F1} Mbps";
    }

    private sealed class TopmostRestoreScope : IDisposable
    {
        private RecordingSaveDialog? _dialog;

        public TopmostRestoreScope(RecordingSaveDialog dialog)
        {
            _dialog = dialog;
        }

        public void Dispose()
        {
            _dialog?.RestoreTopmostAfterModalDialog();
            _dialog = null;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CursorPoint point);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CursorPoint
    {
        public readonly int X;
        public readonly int Y;
    }
}

public enum RecordingSaveFormat
{
    Mp4,
    Gif
}

public sealed record RecordingSaveSelection(
    RecordingSaveFormat Format,
    RecordingResolutionScale ResolutionScale,
    int OutputFrameRate,
    int VideoBitrateBitsPerSecond,
    RecordingTrimRange TrimRange,
    Mp4Quality Mp4Quality,
    GifQuality GifQuality)
{
    public string FileExtension => Format == RecordingSaveFormat.Gif ? ".gif" : ".mp4";

    public string FileTypeDescription => Format == RecordingSaveFormat.Gif
        ? "GIF 이미지"
        : "MP4 동영상";

    public static RecordingSaveSelection ForMp4(
        RecordingResolutionScale resolutionScale,
        int outputFrameRate,
        int videoBitrateBitsPerSecond,
        RecordingTrimRange trimRange,
        Mp4Quality quality)
    {
        return new RecordingSaveSelection(
            RecordingSaveFormat.Mp4,
            resolutionScale,
            outputFrameRate,
            videoBitrateBitsPerSecond,
            trimRange,
            quality,
            default);
    }

    public static RecordingSaveSelection ForGif(
        RecordingResolutionScale resolutionScale,
        int outputFrameRate,
        RecordingTrimRange trimRange,
        GifQuality quality)
    {
        return new RecordingSaveSelection(
            RecordingSaveFormat.Gif,
            resolutionScale,
            outputFrameRate,
            0,
            trimRange,
            default,
            quality);
    }
}
