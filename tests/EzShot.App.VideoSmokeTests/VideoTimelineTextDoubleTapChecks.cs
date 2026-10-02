using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

internal sealed partial class VideoSmokeApplication
{
    // 이름 접기와 텍스트 막대 편집을 실제 요청 경로로 연결하고 현재 시각·분할 조각·내용·이력을 보존하는지 확인합니다.
    private static async Task CheckTimelineTextDoubleTapAsync(VideoEditorWindow window)
    {
        Program.Stage = "타임라인 이름 접기 및 텍스트 막대 재편집";
        var original = Editor(window);
        var originalTool = Get<VideoEffectKind?>(window, "_effectTool");
        var originalStyle = Get<VideoEffectStyle>(window, "_effectStyle");
        var originalSelection = Get<Guid?>(window, "_selectedEffectId");
        var originalClip = Get<Guid?>(window, "_selectedClip");
        var originalPlacements = Get<HashSet<Guid>>(window, "_selectedPlacementIds").ToArray();
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var originalCollapsed = timeline.EffectsCollapsed;
        var originalRazor = timeline.RazorMode;
        try
        {
            Invoke(window, "CancelEffectInteraction");
            timeline.CancelInteraction();
            timeline.EffectsCollapsed = false; timeline.RazorMode = false;
            var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 180)));
            var background = new VideoEffect(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Rectangle,
                TimeSpan.Zero, TimeSpan.FromSeconds(6), 0, 0, 320, 180, new(FillColor: "#FF000000"));
            var first = new VideoEffect(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Text,
                TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), 40, 50, 200, 60, new(Text: "첫째 조각", FontSize: 24));
            var second = first with { Id = Guid.NewGuid(), Start = TimeSpan.FromSeconds(2), End = TimeSpan.FromSeconds(3), Style = first.Style with { Text = "둘째 조각" } };
            editor.AddEffect(background); editor.AddEffect(first); editor.AddEffect(second);
            SetClipSpeedCheckField(window, "_editor", editor);
            SetClipSpeedCheckField(window, "_selectedEffectId", null);
            SetClipSpeedCheckField(window, "_effectTool", null);
            Invoke(window, "ClearPlacementSelection");
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
            var snapshot = editor.Project;
            var rows = Get<VideoTimelineRows>(timeline, "_rows");
            var textY = 28 + rows.Top(rows.FindTrack(first.TrackId)) + 10;
            var name = new Point(50, textY);
            var headerViewport = new Point(50, 38);
            SetTrackMoveField(timeline, "_pressedTrack", first.TrackId);
            SetTrackMoveField(timeline, "_operation", "reorder-layer");
            Check((bool)Invoke(timeline, "TryHandleEffectDoubleTap", name, headerViewport)! && timeline.EffectsCollapsed && !timeline.IsInteracting,
                "효과 이름 더블클릭이 재정렬 준비를 취소하고 접지 못했습니다.");
            Check(!(bool)Invoke(timeline, "TryHandleEffectDoubleTap", new Point(220, 38), new Point(220, 38))! && timeline.EffectsCollapsed,
                "접힌 요약 막대 더블클릭이 레이어를 펼쳤습니다.");
            Check((bool)Invoke(timeline, "TryHandleEffectDoubleTap", new Point(50, 38), headerViewport)! && !timeline.EffectsCollapsed,
                "요약 이름 더블클릭이 레이어를 펼치지 못했습니다.");
            Check(ReferenceEquals(snapshot, editor.Project), "접기·펼치기가 프로젝트 내용을 변경했습니다.");
            Record("효과 이름 접기·요약 이름 펼치기·요약 막대 제외", new { verified = true });

            rows = Get<VideoTimelineRows>(timeline, "_rows");
            var bar = new Point(140 + 2.4 * timeline.PixelsPerSecond, textY);
            // 콘텐츠 좌표와 화면 좌표를 다르게 주어 가로·세로 스크롤 뒤 판정을 함께 확인합니다.
            var viewport = new Point(180, 38);
            Check(!(bool)Invoke(timeline, "TryHandleEffectDoubleTap", new Point(120, textY), new Point(120, 38))!, "표시 토글을 접기로 처리했습니다.");
            Check(!(bool)Invoke(timeline, "TryHandleEffectDoubleTap", bar, new Point(180, 10))!, "고정 눈금에서 텍스트 편집을 시작했습니다.");
            Check(!(bool)Invoke(timeline, "TryHandleEffectDoubleTap", new Point(140 + .5 * timeline.PixelsPerSecond, textY), viewport)!, "텍스트 행의 빈 시간에서 편집을 시작했습니다.");
            Check(!(bool)Invoke(timeline, "TryHandleEffectDoubleTap", new Point(bar.X, textY - 8), viewport)!, "막대 위 행 여백에서 편집을 시작했습니다.");
            Check(!(bool)Invoke(timeline, "TryHandleEffectDoubleTap", new Point(bar.X, 28 + rows.Top(rows.FindTrack(background.TrackId)) + 10), viewport)!,
                "도형 막대 더블클릭이 접기나 텍스트 편집을 실행했습니다.");
            timeline.RazorMode = true;
            Check(!(bool)Invoke(timeline, "TryHandleEffectDoubleTap", bar, viewport)!, "컷 도구가 텍스트 편집으로 전환됐습니다.");
            timeline.RazorMode = false;
            SetTrackMoveField(timeline, "_dragging", true);
            Check(!(bool)Invoke(timeline, "TryHandleEffectDoubleTap", bar, viewport)!, "드래그 중 텍스트 편집을 시작했습니다.");
            timeline.CancelInteraction();
            Check(!timeline.EffectsCollapsed && Get<TextBox?>(window, "_effectTextBox") is null, "제외한 입력이 접힘 또는 입력 상태를 변경했습니다.");
            Record("시간축 좌표·빈 구간·여백·도형·눈금·표시·컷·드래그 보호", new { verified = true });

            SetTrackMoveField(timeline, "_pressedEffect", second);
            SetTrackMoveField(timeline, "_operation", "effect-trim-end");
            var playhead = editor.Project.Playhead;
            Check((bool)Invoke(timeline, "TryHandleEffectDoubleTap", bar, viewport)!, "텍스트 막대가 재편집 요청을 보내지 않았습니다.");
            await UntilAsync(() => Get<TextBox?>(window, "_effectTextBox") is not null, window);
            Check(!timeline.IsInteracting && !timeline.EffectsCollapsed && Get<VideoEffect>(window, "_textEffect").Id == second.Id
                && editor.Project.Playhead == playhead,
                "텍스트 막대 재편집이 트림 준비를 남기거나 다른 조각을 선택하거나 현재 시각을 옮겼습니다.");
            Check(Get<TextBox>(window, "_effectTextBox").Text == second.Style.Text, "선택한 텍스트 조각의 내용이 복원되지 않았습니다.");
            Get<TextBox>(window, "_effectTextBox").Text = "막대에서 수정\r둘째 줄";
            await InvokeTask(window, "CompleteEffectTextAsync", true);
            await AwaitEffectsReadyAsync(window);
            var edited = editor.Project.Effects.Single(effect => effect.Id == second.Id);
            Check(editor.Project.Effects.Count == 3 && editor.Project.Effects.Single(effect => effect.Id == first.Id) == first
                && edited.Start == second.Start && edited.End == second.End && edited.TrackId == second.TrackId
                && edited.Style.Text.Contains("둘째 줄"), "한 조각의 텍스트 수정이 다른 조각·시간·트랙을 변경했습니다.");
            await InvokeTask(window, "RunEditAsync", (Func<bool>)editor.Undo);
            await AwaitEffectsReadyAsync(window);
            Check(editor.Project.Effects.Single(effect => effect.Id == second.Id) == second, "막대 재편집이 실행 취소 한 번으로 복원되지 않았습니다.");
            Check(editor.Project.Playhead == playhead, "텍스트 확정 또는 실행 취소가 현재 시각을 변경했습니다.");
            Record("텍스트 막대 요청·현재 시각 유지·분할 조각 재편집·단일 실행 취소", new { second.Id, playhead });
        }
        finally
        {
            Invoke(window, "CancelEffectInteraction");
            timeline.CancelInteraction();
            SetClipSpeedCheckField(window, "_editor", original);
            SetClipSpeedCheckField(window, "_effectTool", originalTool);
            SetClipSpeedCheckField(window, "_effectStyle", originalStyle);
            SetClipSpeedCheckField(window, "_selectedEffectId", originalSelection);
            SetClipSpeedCheckField(window, "_selectedClip", originalClip);
            var placements = Get<HashSet<Guid>>(window, "_selectedPlacementIds");
            placements.Clear(); placements.UnionWith(originalPlacements);
            timeline.RazorMode = originalRazor;
            timeline.EffectsCollapsed = originalCollapsed;
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
        }
    }
}
