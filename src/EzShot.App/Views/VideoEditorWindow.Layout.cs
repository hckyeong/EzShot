using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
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

    // 옵션의 줄 수가 바뀌면 타임라인 최소 높이를 새 측정값으로 맞춥니다.
    private void TimelineOptions_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateVideoLayout();

    // 구분선을 끌어 타임라인 높이를 바꾸면 전체 왼쪽 영역의 스크롤 길이를 맞춥니다.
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

    // 창 바깥 크기는 화면 안에 제한하고 부족한 내부 공간은 왼쪽 스크롤로 제공합니다.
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
            ClipInfo.MaxWidth = Math.Clamp(contentWidth - 120, 80, 280);
            TimelineOptions.Measure(new Size(contentWidth, double.PositiveInfinity));
            TimelineToolbar.Measure(new Size(contentWidth, double.PositiveInfinity));
            PreviewTabs.Measure(new Size(contentWidth, double.PositiveInfinity));
            PreviewTransport.Measure(new Size(contentWidth, double.PositiveInfinity));
            var optionsHeight = Math.Max(32, TimelineOptions.DesiredSize.Height);
            var toolbarHeight = Math.Max(32, Math.Max(TimelineToolbar.DesiredSize.Height, TimelineToolbar.ActualHeight));
            var timelineMinimum = Math.Ceiling(168 + toolbarHeight + optionsHeight + 12);
            TimelineRow.MinHeight = timelineMinimum;
            var timelineHeight = Math.Max(timelineMinimum, TimelineRow.Height.IsAbsolute ? TimelineRow.Height.Value : 252);
            var requiredHeight = Math.Max(32, PreviewTabs.DesiredSize.Height) + 140 +
                Math.Max(64, PreviewTransport.DesiredSize.Height) + 8 + timelineHeight + 24;
            var viewportHeight = LeftWorkspaceScroll.ViewportHeight > 0 ? LeftWorkspaceScroll.ViewportHeight : LeftWorkspaceScroll.ActualHeight;
            LeftWorkspace.Height = Math.Max(viewportHeight, requiredHeight);
        }
        finally { _updatingVideoLayout = false; }
    }
}
