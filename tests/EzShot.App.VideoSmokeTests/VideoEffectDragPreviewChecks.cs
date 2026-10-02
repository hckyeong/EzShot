using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

internal sealed partial class VideoSmokeApplication
{
    // 보라색 안내 막대와 실제 이동 결과의 좌표를 비교해 빈 원본 행 제거와 프레임 정렬을 검증합니다.
    private static async Task CheckEffectDragPreviewAsync(VideoEditorWindow window)
    {
        Program.Stage = "효과 이동 안내와 확정 위치 일치";
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var original = Get<VideoTimelineProject>(timeline, "_project");
        var previousCollapsed = timeline.EffectsCollapsed;
        var previousSnap = timeline.SnapEnabled;
        var previousEffect = Get<Guid?>(timeline, "_selectedEffect");
        var previousClip = Get<Guid?>(timeline, "_selected");
        var scroll = Get<ScrollViewer>(timeline, "_scroll");
        var previousHorizontalOffset = scroll.HorizontalOffset;
        var previousVerticalOffset = scroll.VerticalOffset;
        try
        {
            var fixture = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 180)));
            fixture.Insert(Guid.NewGuid(), TimeSpan.FromSeconds(20), TimeSpan.Zero, 320, 180);
            var lower = new VideoEffect(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Mosaic,
                TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(14), 0, 0, 40, 40, new());
            var moving = lower with { Id = Guid.NewGuid(), TrackId = Guid.NewGuid(), Start = TimeSpan.FromSeconds(3), End = TimeSpan.FromSeconds(8) };
            var upper = lower with { Id = Guid.NewGuid(), TrackId = Guid.NewGuid(), Start = TimeSpan.Zero, End = TimeSpan.FromSeconds(1) };
            fixture.AddEffect(lower, "아래 효과"); fixture.AddEffect(moving, "이동 효과"); fixture.AddEffect(upper, "위 효과");
            var project = fixture.Project;
            foreach (var (name, boundary, sharedSource, seconds) in new[]
            {
                ("아래 새 레이어", true, false, 2.4), ("같은 행", false, false, 2.4),
                ("기존 아래 행", false, false, 2.437), ("위 새 레이어", true, false, 2.437),
                ("분할 조각 아래 이동", true, true, 2.437), ("최하단 새 레이어", true, false, 2.4),
                ("확대·스크롤 아래 이동", true, false, 2.437)
            })
            {
                timeline.CancelInteraction();
                timeline.EffectsCollapsed = false; timeline.SnapEnabled = false;
                var editor = new VideoTimelineEditor(project);
                if (sharedSource) editor.AddEffect(moving with { Id = Guid.NewGuid(), Start = TimeSpan.FromSeconds(15), End = TimeSpan.FromSeconds(16) });
                editor.SetViewState(TimeSpan.FromSeconds(1.633), name == "확대·스크롤 아래 이동" ? 320 : 80);
                var before = editor.Project;
                timeline.SetProject(before, null);
                timeline.SetSelectedEffectId(moving.Id);
                if (name == "확대·스크롤 아래 이동")
                {
                    timeline.UpdateLayout();
                    scroll.ChangeView(620, null, null, true);
                    await Task.Delay(100);
                    Check(scroll.HorizontalOffset > 0, "확대 검사에서 가로 스크롤이 적용되지 않았습니다.");
                }
                var rows = Get<VideoTimelineRows>(timeline, "_rows");
                var target = name == "위 새 레이어" ? 0 : name == "최하단 새 레이어" ? rows.Count
                    : name == "같은 행" ? rows.FindTrack(moving.TrackId)
                    : boundary ? rows.FindTrack(project.Tracks[0].Id) : rows.FindTrack(lower.TrackId);
                var y = 28 + rows.Top(target) + (boundary ? 0 : 10);
                var request = EffectMoveRequest(timeline, moving, seconds, y)
                    ?? throw new InvalidOperationException("효과 이동 요청이 생성되지 않았습니다.");
                var ghost = Get<Canvas>(timeline, "_visuals").Children.OfType<Rectangle>().Single(rect => Math.Abs(rect.Opacity - .55) < .001);
                var previewX = Canvas.GetLeft(ghost); var previewY = Canvas.GetTop(ghost); var previewWidth = ghost.Width;
                if (name == "아래 새 레이어") await CaptureLayoutAsync(window);
                if (request.LayerIndex is { } index) editor.MoveEffectToNewLayer(request.Id, request.Time, index, request.PreserveTime);
                else editor.MoveEffect(request.Id, request.Time, request.TargetTrackId, request.TrackIndex, request.PreserveTime);
                var moved = editor.Project.Effects.Single(effect => effect.Id == moving.Id);
                timeline.CancelInteraction();
                timeline.SetProject(editor.Project, null);
                var actualRows = Get<VideoTimelineRows>(timeline, "_rows");
                var actualY = 28 + actualRows.Top(actualRows.FindTrack(moved.TrackId)) + 4;
                var actualX = Math.Max(140 + scroll.HorizontalOffset, 140 + moved.Start.TotalSeconds * timeline.PixelsPerSecond);
                var actualRight = Math.Min(140 + scroll.HorizontalOffset + timeline.VisibleWidth, 140 + moved.End.TotalSeconds * timeline.PixelsPerSecond);
                Program.Stage = "효과 이동 안내와 확정 위치 일치";
                Check(Math.Abs(previewY - actualY) < .01, $"{name}: 이동 안내가 확정 위치에서 {previewY - actualY:0.###} DIP 어긋났습니다.");
                Check(Math.Abs(previewX - actualX) < .01 && Math.Abs(previewWidth - (actualRight - actualX)) < .01,
                    $"{name}: 이동 안내의 시작·끝이 확정 프레임 시각과 다릅니다.");
                Check(editor.Project.Playhead == before.Playhead, "효과 이동이 현재 재생 시각을 변경했습니다.");
                Record("효과 이동 안내 좌표 비교", new { name, previewX, actualX, previewY, actualY, previewWidth, actualWidth = actualRight - actualX });
            }
        }
        finally
        {
            timeline.CancelInteraction();
            timeline.SetProject(original, previousClip);
            timeline.SetSelectedEffectId(previousEffect);
            timeline.EffectsCollapsed = previousCollapsed;
            timeline.SnapEnabled = previousSnap;
            scroll.ChangeView(previousHorizontalOffset, previousVerticalOffset, null, true);
        }
    }
}
