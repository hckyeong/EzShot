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

    // 미리보기 아래 손잡이를 끌면 두 패널 사이에서만 높이를 재분배합니다.
    private void PanelDivider_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_closed || EditorRoot.XamlRoot is null || !double.IsFinite(e.VerticalChange)) return;
        _preferredTimelineHeight = Math.Clamp(TimelineRow.Height.Value - e.VerticalChange, TimelineRow.MinHeight, TimelineRow.MaxHeight);
        UpdateVideoLayout();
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

    // 창 내부 크기가 바뀌면 스크롤 영역과 옵션 줄바꿈 높이를 다시 계산합니다.
    private void EditorRoot_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateVideoLayout();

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
                    var desiredWidth = initialize ? Math.Max(AppWindow.Size.Width, (int)Math.Ceiling(1120 * scale) + frameWidth) : AppWindow.Size.Width;
                    var desiredHeight = initialize ? Math.Max(AppWindow.Size.Height, (int)Math.Ceiling(780 * scale) + frameHeight) : AppWindow.Size.Height;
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
