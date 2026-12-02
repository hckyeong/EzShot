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
    private bool _isPreviewReady;
    private bool _isSavePathPickerOpen;
    private bool _isApplyingPlaybackSpeed;
    private bool _isPlaybackSpeedUiInitialized;
    private double _playbackSpeed = 1d;
    private double _pendingPlaybackSpeed = 1d;
    private string? _previewSpeedFailure;
    private MediaPlayer? _previewMediaPlayer;
    private MediaPlayer? _ownedPreviewMediaPlayer;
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

    // 원본 영상 정보로 독립 저장창을 초기화한다.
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
            AttachPreviewMediaEvents(PreviewPlayer.MediaPlayer);
        }
        ApplyIntegratedTitleBar();

        var initialWindowSize = WindowSizingPolicy.GetRecordingSaveWindowSize(AppWindow, _lastClosedPosition);
        AppWindow.Resize(initialWindowSize);
        RestoreLastClosedPosition(initialWindowSize);
        if (AppServices.SettingsLoaded) _ = new WindowStateController(this, "RecordingSave");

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
        RestoreRecordingExportPreferences();
        InitializeTrimControls();
        _isPlaybackSpeedUiInitialized = true;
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

    // 저장 위치 선택 취소 후 입력값을 보존하고 저장 가능 여부를 복원한다.
    public void RestoreAfterCanceledSavePathPicker()
    {
        if (_isClosed)
        {
            return;
        }

        _isSavePathPickerOpen = false;
        PlaybackSpeedTextBox.IsEnabled = true;
        UpdatePlaybackSpeedInputStatus();
        CancelRecordingSaveButton.IsEnabled = true;
        _saveResultCompletion = null;
        Activate();
    }

    public IDisposable SuspendTopmostForModalDialog()
    {
        SetAlwaysOnTop(false);
        return new TopmostRestoreScope(this);
    }

    // 마지막으로 미리보기에 적용된 배속을 저장 선택에 포함한다.
    public RecordingSaveSelection CreateSelection()
    {
        var selection = SelectedFormat == RecordingSaveFormat.Gif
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
        return selection with { PlaybackSpeed = _playbackSpeed };
    }

    // 창을 닫을 때 이벤트를 해제하고 직접 생성한 미디어 플레이어만 폐기한다.
    private void RecordingSaveDialog_Closed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        SaveLastClosedPosition();
        _saveResultCompletion?.TrySetResult(false);
        _previewPlaybackTimer.Stop();
        _previewPlaybackTimer.Tick -= PreviewPlaybackTimer_Tick;
        DetachPreviewMediaEvents();
        _previewCancellation.Cancel();
        PreviewPlayer.Source = null;
        if (_ownedPreviewMediaPlayer is { } ownedPlayer)
        {
            PreviewPlayer.SetMediaPlayer(null);
            ownedPlayer.Dispose();
            _ownedPreviewMediaPlayer = null;
        }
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

    // 입력 배속 확정에 성공한 경우에만 저장 위치 선택을 시작한다.
    private void SaveRecordingButton_Click(object sender, RoutedEventArgs e)
    {
        if (!TryCommitPlaybackSpeed())
        {
            return;
        }

        _isSavePathPickerOpen = true;
        PlaybackSpeedTextBox.IsEnabled = false;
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

    // 현재 배속의 실제 반영을 확인하고 미리보기 재생 상태를 전환한다.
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
                if (!VerifyAppliedPlaybackSpeed())
                {
                    return;
                }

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

    // 원본 트림 시작점으로 이동한 뒤 검증된 배속으로 반복 재생한다.
    private void RestartPreviewTrimLoop()
    {
        try
        {
            if (!_isPreviewLoopPlaybackRequested || _isClosed || PreviewPlayer.MediaPlayer is null)
            {
                return;
            }

            if (!VerifyAppliedPlaybackSpeed())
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

    // 기존 무음 미리보기를 한 번 생성하고 미디어 열린 이벤트에서 배속을 확정한다.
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

            var previewMediaPlayer = PreviewPlayer.MediaPlayer;
            if (previewMediaPlayer is null)
            {
                previewMediaPlayer = new MediaPlayer();
                _ownedPreviewMediaPlayer = previewMediaPlayer;
                PreviewPlayer.SetMediaPlayer(previewMediaPlayer);
            }
            AttachPreviewMediaEvents(previewMediaPlayer);
            PreviewPlayer.Source = MediaSource.CreateFromStorageFile(file);
            PreviewPlayer.Visibility = Visibility.Visible;
            PreviewControlOverlay.Visibility = Visibility.Visible;
            PreviewPlayPauseButton.IsEnabled = _isPreviewReady;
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
            if (_isClosed)
            {
                return;
            }

            _isPreviewReady = false;
            _previewSpeedFailure = "미리보기를 열 수 없어 배속을 확인할 수 없습니다.";
            UpdatePlaybackSpeedInputStatus();
            PreviewPlayer.Visibility = Visibility.Collapsed;
            PreviewControlOverlay.Visibility = Visibility.Collapsed;
            PreviewPlayPauseButton.IsEnabled = false;
            PreviewStatusText.Visibility = Visibility.Visible;
            PreviewStatusText.Text = $"미리보기를 생성할 수 없습니다. 1배속 저장은 계속 진행할 수 있습니다.{Environment.NewLine}{ex.Message}";
        }
    }

    // 배속 입력 중에는 문자열만 검증하고 재생 속도는 변경하지 않는다.
    private void PlaybackSpeedTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isPlaybackSpeedUiInitialized || _isClosed)
        {
            return;
        }

        _previewSpeedFailure = null;
        UpdatePlaybackSpeedInputStatus();
    }

    // 입력란의 엔터는 배속을 확정하고 재생 단축키로 전파하지 않는다.
    private void PlaybackSpeedTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            TryCommitPlaybackSpeed();
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Space)
        {
            e.Handled = true;
        }
    }

    // 포커스가 떠날 때 저장 버튼과 동일한 경로로 배속을 확정한다.
    private void PlaybackSpeedTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_isPlaybackSpeedUiInitialized && !_isClosed && !_isSavePathPickerOpen)
        {
            TryCommitPlaybackSpeed();
        }
    }

    // 입력 문자열과 출력 길이를 함께 검사하되 잘못된 입력은 그대로 보존한다.
    private bool TryReadPlaybackSpeed(out double speed, out string? error)
    {
        try
        {
            speed = RecordingPlaybackSpeedPolicy.Parse(PlaybackSpeedTextBox.Text);
            RecordingPlaybackSpeedPolicy.CalculateOutputDuration(_trimRange.Duration, speed, SelectedOutputFrameRate);
            error = null;
            return true;
        }
        catch (ArgumentException ex)
        {
            speed = _playbackSpeed;
            error = ex.Message;
            return false;
        }
    }

    // 검증 결과와 미리보기 준비 상태를 표시하고 저장 중 버튼 상태를 유지한다.
    private void UpdatePlaybackSpeedInputStatus()
    {
        if (!_isPlaybackSpeedUiInitialized || _isClosed)
        {
            return;
        }

        var valid = TryReadPlaybackSpeed(out var speed, out var error);
        if (_isPreviewReady || speed != 1d)
        {
            error ??= _previewSpeedFailure;
        }
        if (valid && error is null && !_isPreviewReady && speed != 1d)
        {
            error = "미리보기가 준비되면 입력한 배속을 확인합니다.";
        }

        PlaybackSpeedErrorText.Text = error ?? string.Empty;
        PlaybackSpeedErrorText.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        SaveRecordingButton.IsEnabled = !_isSavePathPickerOpen && valid && error is null;
    }

    // 입력 배속이 실제 미디어에 적용된 경우에만 마지막 확정값과 용량을 갱신한다.
    private bool TryCommitPlaybackSpeed()
    {
        if (_isClosed || _isSavePathPickerOpen || !_isPlaybackSpeedUiInitialized)
        {
            return false;
        }

        if (!TryReadPlaybackSpeed(out var speed, out _))
        {
            UpdatePlaybackSpeedInputStatus();
            return false;
        }

        _pendingPlaybackSpeed = speed;
        if (!_isPreviewReady)
        {
            if (speed == 1d)
            {
                _playbackSpeed = 1d;
                UpdateEstimate();
                return true;
            }

            UpdatePlaybackSpeedInputStatus();
            return false;
        }

        return CommitPreviewPlaybackSpeed(speed);
    }

    // 출력 길이 오류는 현재 조건으로 재검증하고 실제 미디어 오류만 보존하며 요청 배속을 적용한다.
    private bool CommitPreviewPlaybackSpeed(double speed)
    {
        try
        {
            RecordingPlaybackSpeedPolicy.CalculateOutputDuration(_trimRange.Duration, speed, SelectedOutputFrameRate);
        }
        catch (ArgumentException)
        {
            UpdatePlaybackSpeedInputStatus();
            return false;
        }

        if (!TryApplyPreviewPlaybackSpeed(speed, out var error))
        {
            _previewSpeedFailure = error;
            UpdatePlaybackSpeedInputStatus();
            return false;
        }

        _playbackSpeed = speed;
        _previewSpeedFailure = null;
        _previewPlaybackTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(100d / speed, 10d, 100d));
        UpdateEstimate();
        return true;
    }

    // 배속 지원 및 실제 값을 확인하고 실패하면 직전 유효 배속을 복구한다.
    private bool TryApplyPreviewPlaybackSpeed(double speed, out string? error)
    {
        error = null;
        var player = _previewMediaPlayer;
        if (!_isPreviewReady || player is null)
        {
            error = "미리보기가 준비되지 않아 배속을 적용할 수 없습니다.";
            return false;
        }

        _isApplyingPlaybackSpeed = true;
        try
        {
            var session = player.PlaybackSession;
            if (!session.IsSupportedPlaybackRateRange(speed, speed))
            {
                error = "이 미리보기에서 지원하지 않는 배속입니다. 다른 값을 입력하세요.";
                RestorePreviewPlaybackSpeed(player);
                return false;
            }

            if (session.PlaybackRate != speed)
            {
                session.PlaybackRate = speed;
            }
            if (session.PlaybackRate != speed)
            {
                error = "입력한 배속이 미리보기에 정확히 적용되지 않았습니다. 다른 값을 입력하세요.";
                RestorePreviewPlaybackSpeed(player);
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or COMException)
        {
            error = "미리보기에 배속을 적용할 수 없습니다. 다른 값을 입력하세요.";
            RestorePreviewPlaybackSpeed(player);
            return false;
        }
        finally
        {
            _isApplyingPlaybackSpeed = false;
        }
    }

    // 직전 확정 배속으로 복원할 수 없으면 미리보기를 정지해 잘못된 재생을 방지한다.
    private void RestorePreviewPlaybackSpeed(MediaPlayer player)
    {
        try
        {
            var session = player.PlaybackSession;
            if (session.IsSupportedPlaybackRateRange(_playbackSpeed, _playbackSpeed))
            {
                if (session.PlaybackRate != _playbackSpeed)
                {
                    session.PlaybackRate = _playbackSpeed;
                }
                if (session.PlaybackRate == _playbackSpeed)
                {
                    return;
                }
            }

            if (session.PlaybackState == MediaPlaybackState.Playing)
            {
                player.Pause();
            }
            _isPreviewLoopPlaybackRequested = false;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or COMException)
        {
            _isPreviewReady = false;
            _isPreviewLoopPlaybackRequested = false;
        }
    }

    // 재생 및 미디어 상태 변경 시 확정 배속의 지원 여부와 실제 값을 검사한다.
    private bool VerifyAppliedPlaybackSpeed()
    {
        if (_isClosed || !_isPreviewReady || _isApplyingPlaybackSpeed)
        {
            return false;
        }

        try
        {
            if (_previewMediaPlayer is { } player
                && player.PlaybackSession.IsSupportedPlaybackRateRange(_playbackSpeed, _playbackSpeed)
                && player.PlaybackSession.PlaybackRate == _playbackSpeed)
            {
                return true;
            }

            if (_previewMediaPlayer is { } currentPlayer)
            {
                RestorePreviewPlaybackSpeed(currentPlayer);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or COMException)
        {
            _isPreviewReady = false;
        }

        _previewSpeedFailure = "미리보기 배속이 변경되었거나 더 이상 지원되지 않습니다. 배속을 다시 입력해 확인하세요.";
        UpdatePlaybackSpeedInputStatus();
        return false;
    }

    // 실제 플레이어 인스턴스에 열린 상태와 배속 변경 이벤트를 한 번 연결한다.
    private void AttachPreviewMediaEvents(MediaPlayer player)
    {
        if (ReferenceEquals(_previewMediaPlayer, player))
        {
            return;
        }

        DetachPreviewMediaEvents();
        _previewMediaPlayer = player;
        player.MediaOpened += PreviewMediaPlayer_MediaOpened;
        player.MediaFailed += PreviewMediaPlayer_MediaFailed;
        player.MediaEnded += PreviewMediaPlayer_MediaEnded;
        player.PlaybackSession.PlaybackRateChanged += PreviewPlaybackSession_RateChanged;
        player.PlaybackSession.SupportedPlaybackRatesChanged += PreviewPlaybackSession_RateChanged;
        player.PlaybackSession.PlaybackStateChanged += PreviewPlaybackSession_RateChanged;
    }

    // 닫힌 창으로 미디어 콜백이 남지 않도록 모든 등록 이벤트를 해제한다.
    private void DetachPreviewMediaEvents()
    {
        if (_previewMediaPlayer is not { } player)
        {
            return;
        }

        player.MediaOpened -= PreviewMediaPlayer_MediaOpened;
        player.MediaFailed -= PreviewMediaPlayer_MediaFailed;
        player.MediaEnded -= PreviewMediaPlayer_MediaEnded;
        player.PlaybackSession.PlaybackRateChanged -= PreviewPlaybackSession_RateChanged;
        player.PlaybackSession.SupportedPlaybackRatesChanged -= PreviewPlaybackSession_RateChanged;
        player.PlaybackSession.PlaybackStateChanged -= PreviewPlaybackSession_RateChanged;
        _previewMediaPlayer = null;
    }

    // 미디어가 열린 뒤 보존된 배속 입력을 화면 스레드에서 적용한다.
    private void PreviewMediaPlayer_MediaOpened(MediaPlayer sender, object args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed || !ReferenceEquals(sender, _previewMediaPlayer))
            {
                return;
            }

            _isPreviewReady = true;
            PreviewPlayPauseButton.IsEnabled = true;
            CommitPreviewPlaybackSpeed(_pendingPlaybackSpeed);
        });
    }

    // 미디어 재생 실패 시 배속 확인 실패를 알리고 저장을 차단한다.
    private void PreviewMediaPlayer_MediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed || !ReferenceEquals(sender, _previewMediaPlayer))
            {
                return;
            }

            _isPreviewReady = false;
            _previewSpeedFailure = "미리보기 재생에 실패하여 배속을 확인할 수 없습니다.";
            PreviewPlayPauseButton.IsEnabled = false;
            PreviewPlayer.Visibility = Visibility.Collapsed;
            PreviewControlOverlay.Visibility = Visibility.Collapsed;
            PreviewStatusText.Visibility = Visibility.Visible;
            PreviewStatusText.Text = "미리보기를 재생할 수 없습니다. 1배속 저장은 계속 진행할 수 있습니다.";
            UpdatePlaybackSpeedInputStatus();
        });
    }

    // 미디어 스레드의 지원 배속 및 상태 변경을 화면 스레드에서 확인한다.
    private void PreviewPlaybackSession_RateChanged(MediaPlaybackSession sender, object args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isClosed || _previewMediaPlayer is null)
            {
                return;
            }

            VerifyAppliedPlaybackSpeed();
            UpdatePreviewPlaybackVisuals();
        });
    }

    // 사용자가 확정한 저장 옵션만 다음 녹화의 기본값에 반영한다.
    private void SaveOption_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingOptions)
        {
            return;
        }

        RememberRecordingExportPreferences();
        UpdateEstimate();
    }

    // 비트레이트 변경은 저장 쓰기를 병합하고 용량 예상에 즉시 반영한다.
    private void BitrateSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_isLoadingOptions)
        {
            return;
        }

        RememberRecordingExportPreferences();
        UpdateEstimate();
    }

    // 이전 내보내기 값은 현재 녹화가 지원하는 FPS와 옵션 범위 안에서만 복원한다.
    private void RestoreRecordingExportPreferences()
    {
        if (!AppServices.SettingsLoaded) return;
        var p = AppServices.Preferences;
        _isLoadingOptions = true;
        try
        {
            FormatComboBox.SelectedIndex = p.RecordingExportFormat;
            ResolutionScaleComboBox.SelectedIndex = p.RecordingExportScale;
            GifPaletteColorCountComboBox.SelectedIndex = p.RecordingExportPalette;
            var fps = OutputFrameRateComboBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Content?.ToString() == p.RecordingExportFps.ToString());
            if (fps is not null) OutputFrameRateComboBox.SelectedItem = fps;
            if (p.RecordingExportMbps > 0) BitrateSlider.Value = p.RecordingExportMbps;
        }
        finally { _isLoadingOptions = false; }
    }

    // 구간·배속 등 이번 녹화 편집 내용은 제외하고 출력 환경만 보관한다.
    private void RememberRecordingExportPreferences()
    {
        if (!_isPlaybackSpeedUiInitialized || _isLoadingOptions) return;
        var format = FormatComboBox.SelectedIndex;
        var scale = ResolutionScaleComboBox.SelectedIndex;
        var palette = GifPaletteColorCountComboBox.SelectedIndex;
        var fps = SelectedOutputFrameRate;
        var bitrate = BitrateSlider.Value;
        AppServices.ChangePreferences(p => p with { RecordingExportFormat = format, RecordingExportScale = scale,
            RecordingExportPalette = palette, RecordingExportFps = fps, RecordingExportMbps = bitrate });
    }

    // 선택 구간과 확정 배속으로 출력 길이 및 용량을 계산한다.
    private void UpdateEstimate()
    {
        var selection = CreateSelection();
        TimeSpan outputDuration;
        try
        {
            outputDuration = selection.OutputDuration;
            DurationText.Text = $"선택 구간: {FormatDuration(_trimRange.Duration)} · 배속: {RecordingPlaybackSpeedPolicy.Format(_playbackSpeed)}배{Environment.NewLine}출력 길이: {FormatDuration(outputDuration)}";
        }
        catch (ArgumentException)
        {
            DurationText.Text = $"선택 구간: {FormatDuration(_trimRange.Duration)} · 배속: {RecordingPlaybackSpeedPolicy.Format(_playbackSpeed)}배{Environment.NewLine}출력 길이: 배속 또는 구간을 조정하세요.";
            EstimatedSizeText.Text = "예상 용량: 유효한 출력 길이가 필요합니다.";
            UpdatePlaybackSpeedInputStatus();
            return;
        }

        UpdatePlaybackSpeedInputStatus();
        if (selection.Format == RecordingSaveFormat.Mp4)
        {
            BitratePanel.Visibility = Visibility.Visible;
            GifPaletteColorCountPanel.Visibility = Visibility.Collapsed;
            var bytes = RecordingSizeEstimator.EstimateMp4Bytes(selection.Mp4Quality, outputDuration);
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
        var range = RecordingSizeEstimator.EstimateGifBytesRange(selection.GifQuality, outputDuration);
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
    public double PlaybackSpeed { get; init; } = 1d;

    public TimeSpan OutputDuration => RecordingPlaybackSpeedPolicy.CalculateOutputDuration(
        TrimRange.Duration, PlaybackSpeed, OutputFrameRate);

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
