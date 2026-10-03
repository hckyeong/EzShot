using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.System;

internal sealed partial class VideoSmokeApplication
{
    // 숨김 편집창에서 시간축 선택과 탐색·캔버스·입력 범위의 독립성을 검증합니다.
    private static async Task CheckTimelineMultiSelectionAsync(VideoEditorWindow window, VideoAsset asset)
    {
        CheckCollapsedTimelineGroupMove(asset);
        var original = Editor(window);
        var originalClip = Get<Guid?>(window, "_selectedClip");
        var originalEffect = Get<Guid?>(window, "_selectedEffectId");
        var originalPlacements = Get<HashSet<Guid>>(window, "_selectedPlacementIds").ToArray();
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var clipsBefore = timeline.Selection.SelectedClipIds.ToArray();
        var effectsBefore = timeline.Selection.SelectedEffectIds.ToArray();
        var timelineFocus = Get<bool>(window, "_timelineSelectionFocus");
        var canvasFocus = Get<bool>(window, "_canvasSelectionFocus");
        var collapsed = timeline.EffectsCollapsed;
        var explicitSelection = Get<bool>(timeline, "_explicitSelection");
        try
        {
            var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 180)));
            editor.Insert(asset.Id, asset.Duration, TimeSpan.Zero, 320, 180);
            editor.Split(TimeSpan.FromSeconds(2), editor.Project.Clips[0].Id, true);
            var first = editor.Project.Clips[0];
            var second = editor.Project.Clips[1];
            var effect = new VideoEffect(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Text,
                TimeSpan.Zero, TimeSpan.FromSeconds(3), 0, 0, 100, 40, new(Text: "선택 검사"));
            editor.AddEffect(effect);
            var upper = effect with { Id = Guid.NewGuid(), TrackId = Guid.NewGuid() };
            editor.AddEffect(upper);
            SetClipSpeedCheckField(window, "_editor", editor);
            timeline.SetProject(editor.Project, first.Id);
            timeline.SetTimelineSelection([second.Id], [effect.Id]);
            Invoke(window, "HandleTimelineSelection");
            var playhead = editor.Project.Playhead;
            Check((bool)Invoke(timeline, "IsClipSelected", second)! && !(bool)Invoke(timeline, "IsClipSelected", first)!, "같은 원본·배치의 다른 컷이 함께 선택됐습니다.");
            timeline.SetPlayhead(TimeSpan.FromSeconds(1));
            timeline.SetSelectedPlacementIds([first.PlacementId], first.Id);
            Check(timeline.Selection.SelectedClipIds.SetEquals([second.Id]) && timeline.Selection.SelectedEffectIds.SetEquals([effect.Id]), "활성 클립 동기화가 시간축 선택을 지웠습니다.");
            Check(editor.Project.Playhead == playhead, "선택 변경이 편집 시각을 옮겼습니다.");
            var ids = ((Guid[] clips, Guid[] effects))Invoke(window, "ClipboardSelectionIds")!;
            Check(ids.clips.SequenceEqual([second.Id]) && ids.effects.SequenceEqual([effect.Id]), "혼합 복사의 식별자 집합이 다릅니다.");
            foreach (var input in new Microsoft.UI.Xaml.DependencyObject[] { new TextBox(), new NumberBox(), Get<ListView>(window, "VideoList") })
                Check(!(bool)Invoke(window, "TryExecuteVideoShortcut", VirtualKey.A, VirtualKeyModifiers.Control, input, false)!, "입력칸·목록의 전체 선택을 가로챘습니다.");
            Check((bool)Invoke(window, "SelectAllTimelineItems", timeline)!, "시간축 전체 선택을 처리하지 않았습니다.");
            Check(timeline.Selection.SelectedClipIds.Count == 2 && timeline.Selection.SelectedEffectIds.Count == 2, "시간축 전체 선택에서 영상·효과가 빠졌습니다.");
            timeline.EffectsCollapsed = true;
            var rows = Get<VideoTimelineRows>(timeline, "_rows");
            var summary = Enumerable.Range(0, rows.Count).First(row => rows.Items[row].Kind == VideoTimelineRowKind.EffectSummary);
            var y = 28 + rows.Top(summary) + 10;
            var hit = (VideoEffect?)Invoke(timeline, "HitEffect", 1d, y, false);
            Check(hit?.Id == upper.Id, "접힌 효과의 겹친 클릭이 최상위 효과를 선택하지 않았습니다.");
            Invoke(timeline, "BeginTimelineMarquee", new Point(141, y));
            SetTrackMoveField(timeline, "_pointerPoint", new Point(220, y + 1));
            Invoke(timeline, "UpdateTimelineMarquee");
            Check(timeline.Selection.SelectedEffectIds.SetEquals([effect.Id, upper.Id]), "접힌 행 사각 선택에서 하위 효과가 빠졌습니다.");
            timeline.CancelInteraction();
            var ordered = (TimelineSelectionItem[])Invoke(timeline, "OrderedSelectionItems")!;
            timeline.Selection.Select(new(second.Id, false), ordered);
            timeline.Selection.Select(new(effect.Id, true), ordered, true);
            var beforeMarquee = timeline.Selection.Capture();
            Invoke(timeline, "BeginTimelineMarquee", new Point(141, y));
            SetTrackMoveField(timeline, "_pointerPoint", new Point(220, y + 1));
            Invoke(timeline, "UpdateTimelineMarquee");
            Check((bool)Invoke(window, "TryExecuteVideoShortcut", VirtualKey.Escape, VirtualKeyModifiers.None, timeline, false)! &&
                timeline.Selection.Primary == beforeMarquee.Primary && timeline.Selection.Anchor == beforeMarquee.Anchor &&
                timeline.Selection.SelectedClipIds.SetEquals(beforeMarquee.ClipIds) && timeline.Selection.SelectedEffectIds.SetEquals(beforeMarquee.EffectIds),
                "사각 선택 취소가 주 선택·범위 기준과 조각 집합을 복원하지 못했습니다.");
            foreach (var operation in new[] { "trim-start", "group-move" })
            {
                SetTrackMoveField(timeline, "_operation", operation);
                Check((bool)Invoke(window, "TryExecuteVideoShortcut", VirtualKey.A, VirtualKeyModifiers.Control, timeline, false)! &&
                    timeline.Selection.Primary == beforeMarquee.Primary && timeline.Selection.Anchor == beforeMarquee.Anchor &&
                    timeline.Selection.SelectedClipIds.SetEquals(beforeMarquee.ClipIds) && timeline.Selection.SelectedEffectIds.SetEquals(beforeMarquee.EffectIds),
                    "진행 중 시간축 제스처에서 전체 선택이 고정된 집합을 변경했습니다.");
                timeline.CancelInteraction();
            }
            timeline.EffectsCollapsed = false;
            rows = Get<VideoTimelineRows>(timeline, "_rows");
            var rowIndex = rows.FindTrack(first.TrackId);
            y = 28 + rows.Top(rowIndex);
            Invoke(timeline, "BeginTimelineMarquee", new Point(141, y + 1));
            SetTrackMoveField(timeline, "_pointerPoint", new Point(220, y + rows.RowHeight(rowIndex) - 1));
            Invoke(timeline, "UpdateTimelineMarquee");
            Check(timeline.Selection.SelectedClipIds.SetEquals([first.Id]), "영상·오디오 사각 선택이 조각을 중복하거나 다른 컷을 선택했습니다.");
            timeline.CancelInteraction();
            timeline.SetTimelineSelection([first.Id, second.Id], [effect.Id]);
            Invoke(window, "HandleTimelineSelection");
            Check((bool)Invoke(window, "SplitSelectedTimelineItems")! == false, "경계의 일괄 분할이 불필요한 편집을 만들었습니다.");
            var speedInput = Get<NumberBox>(window, "ClipSpeedInput");
            SetClipSpeedCheckField(window, "_clipSpeedTarget", new[] { first.Id, second.Id });
            speedInput.Value = 2;
            speedInput.Text = "2";
            await InvokeTask(window, "ApplyClipSpeedAsync");
            Check(editor.Project.Clips.All(c => c.PlaybackSpeed == 2) && editor.Project.Effects.Contains(effect), "일괄 배속이 영상 전체에 적용되지 않았거나 효과를 변경했습니다.");
            Check((bool)Invoke(window, "RestoreTimelineHistory", false)! && editor.Project.Clips.All(c => c.PlaybackSpeed == 1), "일괄 배속을 한 번에 취소하지 못했습니다.");
            Check(timeline.Selection.SelectedClipIds.SetEquals([first.Id, second.Id]) && timeline.Selection.SelectedEffectIds.SetEquals([effect.Id]), "실행 취소가 혼합 선택을 복원하지 못했습니다.");
            Invoke(window, "RefreshEditor");
            var selectedIds = ((Guid[] clips, Guid[] effects))Invoke(window, "ClipboardSelectionIds")!;
            await InvokeTask(window, "RunEditAsync", (Func<bool>)(() => editor.RemoveSelection(selectedIds.clips, selectedIds.effects)));
            Check(editor.Project.Clips.Count == 0 && editor.Project.Effects.Count == 1, "혼합 삭제가 선택 외 효과를 변경했습니다.");
            Check((bool)Invoke(window, "RestoreTimelineHistory", false)! && editor.Project.Clips.Count == 2 && editor.Project.Effects.Count == 2, "혼합 삭제가 한 번에 복원되지 않았습니다.");
            Invoke(window, "RefreshEditor");
            timeline.SetTimelineSelection([], [effect.Id]);
            Invoke(window, "HandleTimelineSelection");
            await InvokeTask(window, "RunEditAsync", (Func<bool>)(() => editor.RemoveSelection([], [effect.Id])));
            Check(Get<Guid?>(window, "_selectedEffectId") is null, "삭제한 효과가 속성 대상으로 남았습니다.");
            Check((bool)Invoke(window, "RestoreTimelineHistory", false)! &&
                timeline.Selection.Primary == new TimelineSelectionItem(effect.Id, true) &&
                timeline.Selection.SelectedClipIds.Count == 0 && timeline.Selection.SelectedEffectIds.SetEquals([effect.Id]) &&
                Get<Guid?>(window, "_selectedEffectId") == effect.Id && Get<VideoEffectStyle>(window, "_effectStyle") == effect.Style,
                "효과 삭제 실행 취소가 주 선택·시간축 집합·속성 대상을 함께 복원하지 못했습니다.");
            Record("시간축 혼합 복수 선택·탐색 보존·입력 범위·사각 선택", new { clips = 2, effects = 2, duplicateAudioSelection = false });
        }
        finally
        {
            timeline.CancelInteraction();
            SetClipSpeedCheckField(window, "_editor", original);
            SetClipSpeedCheckField(window, "_selectedClip", originalClip);
            SetClipSpeedCheckField(window, "_selectedEffectId", originalEffect);
            var placements = Get<HashSet<Guid>>(window, "_selectedPlacementIds");
            placements.Clear(); placements.UnionWith(originalPlacements);
            SetClipSpeedCheckField(window, "_timelineSelectionFocus", timelineFocus);
            SetClipSpeedCheckField(window, "_canvasSelectionFocus", canvasFocus);
            timeline.EffectsCollapsed = collapsed;
            timeline.SetProject(original.Project, null);
            timeline.SetTimelineSelection(clipsBefore, effectsBefore);
            SetTrackMoveField(timeline, "_explicitSelection", explicitSelection);
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
        }
    }
    // 접힌 효과가 영상 그룹의 세로 이동을 막지 않고 효과 그룹은 좌표를 보정해 펼치는지 확인합니다.
    private static void CheckCollapsedTimelineGroupMove(VideoAsset asset)
    {
        using var timeline = new VideoTimelineControl();
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 180)));
        editor.Insert(asset.Id, asset.Duration, TimeSpan.Zero, 320, 180);
        editor.Split(TimeSpan.FromSeconds(2), editor.Project.Clips[0].Id, true);
        var first = editor.Project.Clips[0];
        var second = editor.Project.Clips[1];
        editor.Insert(asset.Id, asset.Duration, TimeSpan.Zero, 320, 180);
        var target = editor.Project.Clips[^1];
        var effect = new VideoEffect(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Text, TimeSpan.Zero, TimeSpan.FromSeconds(1), 0, 0, 100, 40, new(Text: "그룹"));
        editor.AddEffect(effect);
        var next = effect with { Id = Guid.NewGuid(), Start = TimeSpan.FromSeconds(1), End = TimeSpan.FromSeconds(2) };
        editor.AddEffect(next);
        editor.AddEffect(effect with { Id = Guid.NewGuid(), TrackId = Guid.NewGuid() });
        timeline.SetProject(editor.Project, first.Id);
        timeline.EffectsCollapsed = true;
        timeline.SetTimelineSelection([first.Id, second.Id], []);
        var rows = Get<VideoTimelineRows>(timeline, "_rows");
        SetTrackMoveField(timeline, "_pressedClip", first);
        SetTrackMoveField(timeline, "_operation", "group-move");
        SetTrackMoveField(timeline, "_pressPoint", new Point(150, 28 + rows.Top(rows.FindTrack(first.TrackId)) + 10));
        SetTrackMoveField(timeline, "_pointerPoint", new Point(150, 28 + rows.Top(rows.FindTrack(target.TrackId)) + 10));
        Invoke(timeline, "UpdateGroupDragTarget");
        Check(Get<int>(timeline, "_groupTrackOffset") == 1 && timeline.EffectsCollapsed,
            "효과 접힘이 영상 그룹의 같은 종류 트랙 이동을 막았습니다.");
        timeline.CancelInteraction();
        timeline.SetTimelineSelection([], [effect.Id, next.Id]);
        var summaryTop = rows.Top(rows.FindTrack(Guid.Empty));
        SetTrackMoveField(timeline, "_pressedEffect", effect);
        SetTrackMoveField(timeline, "_operation", "group-move");
        SetTrackMoveField(timeline, "_pressPoint", new Point(150, 28 + summaryTop + 10));
        SetTrackMoveField(timeline, "_pointerPoint", new Point(150, 28 + summaryTop + 20));
        Invoke(timeline, "UpdateGroupDragTarget");
        rows = Get<VideoTimelineRows>(timeline, "_rows");
        Check(!timeline.EffectsCollapsed && Get<double>(timeline, "_layerDragCoordinateOffset") == rows.Top(rows.FindTrack(effect.TrackId)) - summaryTop,
            "효과 그룹의 자동 펼침에서 원본 행 좌표를 보존하지 못했습니다.");
        timeline.CancelInteraction();
        timeline.SetTimelineSelection([first.Id], [effect.Id]);
        SetTrackMoveField(timeline, "_pressedClip", first);
        SetTrackMoveField(timeline, "_operation", "group-move");
        SetTrackMoveField(timeline, "_pointerPoint", new Point(150, 28 + rows.Top(rows.FindTrack(target.TrackId)) + 10));
        Invoke(timeline, "UpdateGroupDragTarget");
        Check(Get<int>(timeline, "_groupTrackOffset") == 0 && Get<bool>(timeline, "_groupVerticalBlocked"),
            "영상·효과 혼합 그룹이 세로로 이동했습니다.");
        timeline.CancelInteraction();
    }
}
