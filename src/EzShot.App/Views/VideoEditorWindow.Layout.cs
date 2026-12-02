using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Foundation;
using Windows.Graphics;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private bool _videoLayoutAttached;
    private bool _updatingVideoLayout;
    private XamlRoot? _videoLayoutRoot;
    private double _videoLayoutScale;
    private RectInt32 _videoLayoutWorkArea;
    private double _preferredTimelineHeight = 252;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _windowFitTimer;

    // 두 패널의 높이를 재분배하고 다음 편집창에 사용할 높이를 병합 저장한다.
    private void PanelDivider_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_closed || EditorRoot.XamlRoot is null || !double.IsFinite(e.VerticalChange)) return;
        _preferredTimelineHeight = Math.Clamp(TimelineRow.Height.Value - e.VerticalChange, TimelineRow.MinHeight, TimelineRow.MaxHeight);
        UpdateVideoLayout();
        var height = _preferredTimelineHeight;
        if (_rememberPreferences) EzShot.App.Services.AppServices.ChangePreferences(p => p with { TimelineHeight = height });
    }

    // 최초 배치에서 DPI와 작업 영역을 반영하고 이후 화면 변경 알림을 연결합니다.
    private void EditorRoot_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_videoLayoutAttached)
        {
            _videoLayoutAttached = true;
            _videoLayoutRoot = EditorRoot.XamlRoot;
            if (_videoLayoutRoot is not null) _videoLayoutRoot.Changed += VideoLayoutRoot_Changed;
            AppWindow.Changed += VideoLayoutWindow_Changed;
            Closed += VideoLayoutWindow_Closed;
            UpdateVideoLayout(initialize: true);
        }
        else UpdateVideoLayout();
    }

    // 실제 창 크기 변경에서만 레이아웃을 갱신하고 마지막 크기에 화면 맞춤을 예약합니다.
    private void EditorRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateVideoLayout();
        if (!_ready || _closed || e.PreviousSize.Width <= 0 || e.PreviousSize.Height <= 0 ||
            e.NewSize.Width <= 0 || e.NewSize.Height <= 0 || e.NewSize == e.PreviousSize) return;
        if (_windowFitTimer is null)
        {
            _windowFitTimer = DispatcherQueue.CreateTimer();
            _windowFitTimer.Interval = TimeSpan.FromMilliseconds(120);
            _windowFitTimer.IsRepeating = false;
            _windowFitTimer.Tick += WindowFitTimer_Tick;
        }
        _windowFitTimer.Stop();
        _windowFitTimer.Start();
    }

    // 연속 크기 조절과 진행 중 캔버스 조작이 끝난 뒤 확정된 영역에 한 번 맞춥니다.
    private async void WindowFitTimer_Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (_closed || _closing || !_ready) return;
        if (HasActiveCanvasInteraction) { sender.Start(); return; }
        FitComposition();
        await SaveCompositionViewAsync();
    }

    // 왼쪽 뷰포트의 실제 크기가 확정되면 필요한 내부 스크롤 길이를 갱신합니다.
    private void LeftWorkspaceScroll_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateVideoLayout();

    // 타임라인의 실제 배치가 확정되면 미리보기와 공유하는 높이 범위를 갱신합니다.
    private void TimelinePanel_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateVideoLayout();

    // 모니터 DPI 변경 시 물리 픽셀로 지정하는 창 크기 제한을 갱신합니다.
    private void VideoLayoutRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateVideoLayout();

    // 다른 모니터로 이동했을 때 해당 작업 영역을 기준으로 다시 제한합니다.
    private void VideoLayoutWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange || args.DidPresenterChange) UpdateVideoLayout();
    }

    // 닫힌 창이 화면 변경 이벤트를 통해 유지되지 않도록 연결을 해제합니다.
    private void VideoLayoutWindow_Closed(object sender, WindowEventArgs args)
    {
        if (_windowFitTimer is not null)
        {
            _windowFitTimer.Stop();
            _windowFitTimer.Tick -= WindowFitTimer_Tick;
            _windowFitTimer = null;
        }
        Closed -= VideoLayoutWindow_Closed;
        if (_videoLayoutRoot is not null) _videoLayoutRoot.Changed -= VideoLayoutRoot_Changed;
        AppWindow.Changed -= VideoLayoutWindow_Changed;
        _videoLayoutRoot = null;
    }

    // 상단 설정·재생 도구와 타임라인 아래 배속 칸의 높이를 반영해 최소 편집 영역을 보장합니다.
    private void UpdateVideoLayout(bool initialize = false)
    {
        if (_updatingVideoLayout || _closed || EditorRoot.XamlRoot is null || LeftWorkspaceScroll is null) return;
        _updatingVideoLayout = true;
        try
        {
            var scale = EditorRoot.XamlRoot.RasterizationScale;
            if (!double.IsFinite(scale) || scale <= 0) scale = 1;
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            var changedScreen = Math.Abs(scale - _videoLayoutScale) > .001 || !work.Equals(_videoLayoutWorkArea);
            _videoLayoutScale = scale;
            _videoLayoutWorkArea = work;
            var frameWidth = Math.Max(0, AppWindow.Size.Width - AppWindow.ClientSize.Width);
            var frameHeight = Math.Max(0, AppWindow.Size.Height - AppWindow.ClientSize.Height);
            var maximumWidth = Math.Max(1, work.Width - 32);
            var maximumHeight = Math.Max(1, work.Height - 32);
            var minimumWidth = Math.Min(maximumWidth, (int)Math.Ceiling(760 * scale) + frameWidth);
            var minimumHeight = Math.Min(maximumHeight, (int)Math.Ceiling(600 * scale) + frameHeight);
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.PreferredMinimumWidth = minimumWidth;
                presenter.PreferredMinimumHeight = minimumHeight;
                if ((initialize || changedScreen) && presenter.State == OverlappedPresenterState.Restored)
                {
                    var useDefault = initialize && _windowState?.Restored != true;
                    var desiredWidth = useDefault ? Math.Max(AppWindow.Size.Width, (int)Math.Ceiling(1120 * scale) + frameWidth) : AppWindow.Size.Width;
                    var desiredHeight = useDefault ? Math.Max(AppWindow.Size.Height, (int)Math.Ceiling(780 * scale) + frameHeight) : AppWindow.Size.Height;
                    var width = Math.Clamp(desiredWidth, minimumWidth, maximumWidth);
                    var height = Math.Clamp(desiredHeight, minimumHeight, maximumHeight);
                    var x = Math.Clamp(AppWindow.Position.X, work.X + 16, work.X + Math.Max(16, work.Width - width - 16));
                    var y = Math.Clamp(AppWindow.Position.Y, work.Y + 16, work.Y + Math.Max(16, work.Height - height - 16));
                    if (AppWindow.Size.Width != width || AppWindow.Size.Height != height || AppWindow.Position.X != x || AppWindow.Position.Y != y)
                        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
                }
            }

            VideoLibraryColumn.Width = new GridLength(EditorRoot.ActualWidth < 900 ? 220 : 264);
            var viewportWidth = LeftWorkspaceScroll.ViewportWidth > 0 ? LeftWorkspaceScroll.ViewportWidth : LeftWorkspaceScroll.ActualWidth;
            var contentWidth = Math.Max(360, viewportWidth);
            LeftWorkspace.Width = contentWidth;
            TimelineToolbar.Measure(new Size(contentWidth, double.PositiveInfinity));
            TimelineFooter.Measure(new Size(contentWidth, double.PositiveInfinity));
            PreviewTabs.Measure(new Size(contentWidth, double.PositiveInfinity));
            PreviewTransport.Measure(new Size(contentWidth, double.PositiveInfinity));
            EffectOptionsHost.Measure(new Size(contentWidth, double.PositiveInfinity));
            var toolbarHeight = Math.Max(32, Math.Max(TimelineToolbar.DesiredSize.Height, TimelineToolbar.ActualHeight));
            var footerHeight = Math.Max(32, TimelineFooter.DesiredSize.Height);
            var timelineMinimum = Math.Ceiling(Timeline.MinHeight + toolbarHeight + footerHeight + TimelinePanel.RowSpacing * 2);
            TimelineRow.MinHeight = timelineMinimum;
            var fixedHeight = Math.Max(32, PreviewTabs.DesiredSize.Height) +
                Math.Max(32, PreviewTransport.DesiredSize.Height) + EffectOptionsHost.DesiredSize.Height +
                LeftWorkspace.RowDefinitions[2].Height.Value + LeftWorkspace.RowSpacing * 4;
            var viewportHeight = LeftWorkspaceScroll.ViewportHeight > 0 ? LeftWorkspaceScroll.ViewportHeight : LeftWorkspaceScroll.ActualHeight;
            var availableHeight = Math.Max(viewportHeight, fixedHeight + CompositionViewport.MinHeight + timelineMinimum);
            TimelineRow.MaxHeight = Math.Max(timelineMinimum, availableHeight - fixedHeight - CompositionViewport.MinHeight);
            TimelineRow.Height = new GridLength(Math.Clamp(_preferredTimelineHeight, timelineMinimum, TimelineRow.MaxHeight));
            LeftWorkspace.Height = availableHeight;
        }
        finally { _updatingVideoLayout = false; }
    }
}
