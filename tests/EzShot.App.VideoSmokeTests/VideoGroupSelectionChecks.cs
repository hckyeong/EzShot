using System.Reflection;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.Media.Playback;

internal sealed partial class VideoSmokeApplication
{
    // 숨김 창에서 복수 선택·그룹 변형과 컷 단위 선택 표시를 검증합니다.
    private static async Task VideoGroupSelectionChecksAsync(VideoEditorWindow window)
    {
        Program.Stage = "복수 선택과 그룹 배치";
        var originalEditor = Editor(window);
        var timelineControl = Get<VideoTimelineControl>(window, "Timeline");
        var originalTimelineSelection = timelineControl.Selection.Capture();
        var originalExplicitSelection = Get<bool>(timelineControl, "_explicitSelection");
        var originalTimelineFocus = Get<bool>(window, "_timelineSelectionFocus");
        var before = originalEditor.Project;
        var editor = new VideoTimelineEditor(before);
        var editorField = typeof(VideoEditorWindow).GetField("_editor", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var aspectField = typeof(VideoEditorWindow).GetField("_groupPreserveAspect", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var originalAspect = aspectField.GetValue(window);
        var originalPosition = originalEditor.Project.Playhead;
        var originalPlaying = Player(window).PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
        var active = VideoTimelineLayout.GetActiveClips(before, before.Playhead).DistinctBy(c => c.PlacementId).ToArray();
        Check(active.Length >= 3, "그룹 검증에는 활성 영상 세 개가 필요합니다.");
        var selection = Get<HashSet<Guid>>(window, "_selectedPlacementIds");
        var originalIds = selection.ToArray();
        var selectedField = typeof(VideoEditorWindow).GetField("_selectedClip", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var focusField = typeof(VideoEditorWindow).GetField("_canvasSelectionFocus", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var gestureField = typeof(VideoEditorWindow).GetField("_placementGesture", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var originalSelected = selectedField.GetValue(window);
        var originalFocus = focusField.GetValue(window);
        Player(window).Pause();
        try
        {
            editorField.SetValue(window, editor);
            aspectField.SetValue(window, true);
            selectedField.SetValue(window, active[0].Id);
            Invoke(window, "SyncPlacementSelection", true);
            Invoke(window, "TogglePlacementSelection", active[^1].PlacementId);
            Check(selection.SetEquals(new[] { active[0].PlacementId, active[^1].PlacementId }), "Shift 토글로 두 영상을 선택하지 못했습니다.");
            CheckGroupSingleCommandState(window, false);
            Invoke(window, "TogglePlacementSelection", active[^1].PlacementId);
            Check(selection.Count == 1 && selection.Contains(active[0].PlacementId), "Shift 재클릭이 해당 영상만 해제하지 못했습니다.");
            CheckGroupSingleCommandState(window, true);
            Invoke(window, "TogglePlacementSelection", active[^1].PlacementId);
            var groupIds = selection.ToArray();
            var canvas = before.CanvasBounds;
            var start = (Point)Invoke(window, "WorldToScreen", canvas.X - 1, canvas.Y - 1)!;
            var end = (Point)Invoke(window, "WorldToScreen", canvas.X + canvas.Width + 1, canvas.Y + canvas.Height + 1)!;
            Invoke(window, "BeginPlacementMarquee", start);
            Invoke(window, "UpdatePlacementMarquee", end);
            Check(selection.Count == active.Length, "사각 선택이 겹치는 활성 영상 전체를 추가하지 못했습니다.");
            Check((bool)Invoke(window, "TryExecuteVideoShortcut", VirtualKey.Escape, VirtualKeyModifiers.None, Get<Grid>(window, "EditorRoot"), false)!, "Escape가 사각 선택을 취소하지 못했습니다.");
            Check(selection.SetEquals(groupIds), "사각 선택 취소가 기존 선택을 복구하지 못했습니다.");
            focusField.SetValue(window, true);
            Check(!(bool)Invoke(window, "SelectAllPlacements", Get<VideoTimelineControl>(window, "Timeline"))!, "타임라인 포커스에서 캔버스 전체 선택을 처리했습니다.");
            Check((bool)Invoke(window, "SelectAllPlacements", Get<Grid>(window, "EditorRoot"))! && selection.Count == active.Length,
                "캔버스 전체 선택이 활성 배치를 선택하지 못했습니다.");
            selection.Clear(); selection.UnionWith(groupIds); selectedField.SetValue(window, active[0].Id);
            Invoke(window, "RefreshEditor");
            Check(Get<Canvas>(window, "CompositionGuides").Children.OfType<Rectangle>()
                .Count(r => Equals(r.Tag, "PlacementMemberOutline")) == 2, "그룹 구성원별 얇은 테두리가 표시되지 않았습니다.");
            Check(Get<Canvas>(window, "CompositionGuides").Children.OfType<Rectangle>()
                .Count(r => Equals(r.Tag, "PlacementResizeHandle")) == 8, "그룹 합집합에 여덟 손잡이가 표시되지 않았습니다.");
            VerifyShiftPlacementClickAndDrag(window);
            var bounds = (VideoPlacement)Invoke(window, "SelectionBounds")!;
            var gesture = Invoke(window, "CreatePlacementGesture", bounds, new Point(0, 0), -1)!;
            gestureField.SetValue(window, gesture);
            await InvokeTask(window, "PreparePlacementFramesAsync", gesture);
            await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
            var session = Get<object>(window, "_canvasInteraction");
            var sources = InteractionField<object>(session, "Sources");
            var pixels = ReadInteractionPixels(window);
            Check(pixels.Length > 0, "선택·미선택 영상의 실제 합성 타일이 준비되지 않았습니다.");
            var zoom = before.CompositionView.Zoom;
            Invoke(window, "UpdatePlacementGesture", new Point(37 * zoom, -19 * zoom), false, false, true);
            await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
            var currents = (IReadOnlyList<VideoPlacement>)gesture.GetType().GetProperty("Currents")!.GetValue(gesture)!;
            Check(currents.All(p => p.X == before.Placements.First(o => o.Id == p.Id).X + 37 &&
                p.Y == before.Placements.First(o => o.Id == p.Id).Y - 19), "선택 영상의 이동량이 서로 다릅니다.");
            Check(ReferenceEquals(session, Get<object>(window, "_canvasInteraction"))
                && ReferenceEquals(sources, InteractionField<object>(session, "Sources")), "그룹 이동 중 준비된 원본 임대를 재생성했습니다.");
            Check(!pixels.AsSpan().SequenceEqual(ReadInteractionPixels(window)), "그룹 이동이 실제 합성 픽셀을 갱신하지 않았습니다.");
            Check(ReferenceEquals(editor.Project, before), "그룹 미리보기가 프로젝트를 미리 확정했습니다.");
            Invoke(window, "CancelPlacementInteraction");
            await CheckInteractionReleasedAsync(window, session);
            await InvokeTask(window, "ApplyPlacementsAsync", currents);
            await UntilAsync(() => Get<bool>(window, "_previewReady") && Get<long>(window, "_savedRevision") == Get<long>(window, "_revision"), window);
            Check(editor.Project.Placements.Where(p => !selection.Contains(p.Id)).SequenceEqual(before.Placements.Where(p => !selection.Contains(p.Id))),
                "그룹 이동이 선택하지 않은 영상을 변경했습니다.");
            await ButtonEditAsync(window, "Undo_Click", before.Clips.Count);
            Check(editor.Project.Placements.SequenceEqual(before.Placements), "한 번 실행 취소로 그룹 전체가 복구되지 않았습니다.");
            Check(editor.Project.CompositionView == before.CompositionView, "그룹 확정과 취소가 보기 배율이나 위치를 바꿨습니다.");
            await VerifyGroupResizeCommitAsync(window, selection, 4, 1.375, 1);
            await VerifyGroupResizeCommitAsync(window, selection, 0, 1.25, 1.25);
            Invoke(window, "Timeline_Requested", Get<VideoTimelineControl>(window, "Timeline"),
                new VideoTimelineRequest("select", active[0].Id, before.Playhead));
            Check(selection.SetEquals(new[] { active[0].PlacementId }), "타임라인 클릭이 단일 선택으로 전환되지 않았습니다.");
            CheckGroupSingleCommandState(window, true);
            await VerifySplitClipSelectionAsync(window);
            Check(!window.AppWindow.IsVisible, "복수 선택 검사 창이 표시됐습니다.");
            Record("복수 토글·사각 취소·캔버스 전체 선택·중간 레이어·그룹 한 번 실행 취소", new { selected = 2, layers = 3 });
        }
        finally
        {
            Invoke(window, "CancelPlacementInteraction");
            editorField.SetValue(window, originalEditor);
            aspectField.SetValue(window, originalAspect);
            selection.Clear(); selection.UnionWith(originalIds);
            selectedField.SetValue(window, originalSelected); focusField.SetValue(window, originalFocus);
            timelineControl.Selection.Restore(originalTimelineSelection);
            SetTrackMoveField(timelineControl, "_explicitSelection", originalExplicitSelection);
            SetClipSpeedCheckField(window, "_timelineSelectionFocus", originalTimelineFocus);
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "SaveProjectAsync");
            await InvokeTask(window, "RebuildProgramAsync");
            await UntilAsync(() => Get<bool>(window, "_previewReady") && Get<long>(window, "_savedRevision") == Get<long>(window, "_revision"), window);
            SetClipSpeedCheckField(window, "_pendingSeek", originalPosition);
            await InvokeTask(window, "RequestStillFrameAsync", originalPosition, CancellationToken.None);
            Check(ReferenceEquals(Editor(window), originalEditor) && originalEditor.Project.Placements.SequenceEqual(before.Placements) &&
                originalEditor.Project.Clips.SequenceEqual(before.Clips) && originalEditor.Project.CompositionView == before.CompositionView,
                "그룹 검사 후 원래 편집기와 편집 상태가 복원되지 않았습니다.");
            var saved = await new VideoProjectStore(System.IO.Path.Combine(Program.Workspace, "current-project.json")).LoadAsync();
            Check(saved is not null && saved.Placements.SequenceEqual(before.Placements) && saved.Clips.SequenceEqual(before.Clips) &&
                saved.CompositionView == before.CompositionView, "그룹 검사 후 원래 저장 상태가 복원되지 않았습니다.");
            if (originalPlaying) Invoke(window, "StartPreparedPlayback");
        }
    }

    // 같은 배치의 개별 컷 선택은 캔버스 토글·탐색·해제로부터 독립적으로 유지합니다.
    private static async Task VerifySplitClipSelectionAsync(VideoEditorWindow window)
    {
        var editor = Editor(window);
        var original = editor.Project;
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var primary = original.Clips.Single(clip => clip.Id == Get<Guid?>(window, "_selectedClip"));
        var start = VideoTimelineLayout.GetClipStart(original, primary);
        var end = VideoTimelineLayout.GetClipEnd(original, primary);
        var splitTime = start + TimeSpan.FromTicks((end - start).Ticks / 2);
        Check(editor.Split(splitTime, primary.Id, true), "선택 표시 검사용 클립을 분할하지 못했습니다.");
        Invoke(window, "RefreshEditor");
        var pieces = editor.Project.Clips.Where(clip => clip.PlacementId == primary.PlacementId).OrderBy(clip => clip.Start).ToArray();
        Check(pieces.Length == 2 && pieces.Select(clip => clip.AssetId).Distinct().Count() == 1,
            "분할 검사가 같은 원본·배치를 공유하는 두 컷을 만들지 못했습니다.");
        timeline.SetTimelineSelection([primary.Id], []);
        Invoke(window, "HandleTimelineSelection");
        VerifyTimelineClipOutlines(window, primary.Id);

        var selectionTime = editor.Project.Playhead;
        timeline.SetTimelineSelection([pieces[1].Id], []);
        Invoke(window, "HandleTimelineSelection");
        VerifyTimelineClipOutlines(window, pieces[1].Id);
        Check(editor.Project.Playhead == selectionTime, "비활성 컷 선택이 현재 시각을 바꿨습니다.");
        var other = VideoTimelineLayout.GetActiveClips(editor.Project, splitTime)
            .First(clip => clip.PlacementId != primary.PlacementId);
        Invoke(window, "TogglePlacementSelection", other.PlacementId);
        VerifyTimelineClipOutlines(window, pieces[1].Id);

        await InvokeTask(window, "SeekProgramAsync", start);
        VerifyTimelineClipOutlines(window, pieces[1].Id);
        await InvokeTask(window, "SeekProgramAsync", splitTime);
        VerifyTimelineClipOutlines(window, pieces[1].Id);
        await CaptureLayoutAsync(window);
        File.Copy(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Program.Report)!, "video-editor-layout.png"),
            System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Program.Report)!, "video-split-clip-selection.png"), true);

        Invoke(window, "ClearPlacementSelection");
        Invoke(window, "RefreshEditor");
        VerifyTimelineClipOutlines(window, pieces[1].Id);
        timeline.SetTimelineSelection([], []);
        Invoke(window, "HandleTimelineSelection");
        VerifyTimelineClipOutlines(window);
        Check(editor.Undo() && editor.Project.Clips.SequenceEqual(original.Clips), "분할 취소로 원래 클립이 복원되지 않았습니다.");
        Invoke(window, "RefreshEditor");
        timeline.SetTimelineSelection([primary.Id], []);
        Invoke(window, "HandleTimelineSelection");
        VerifyTimelineClipOutlines(window, primary.Id);
        Record("동일 원본 컷 선택·현재시각 보존·캔버스 선택과 경계 탐색 독립·명시 해제·취소", new { splitPieces = 2, cases = 7 });
    }

    // 논리 선택과 실제 영상·오디오 사각형의 강조 수가 같은지 비교합니다.
    private static void VerifyTimelineClipOutlines(VideoEditorWindow window, params Guid[] expected)
    {
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var selected = Editor(window).Project.Clips.Where(clip => (bool)Invoke(timeline, "IsClipSelected", clip)!)
            .Select(clip => clip.Id).ToHashSet();
        Check(selected.SetEquals(expected), "선택 테두리가 클릭한 컷 또는 현재 활성인 복수 선택 범위를 벗어났습니다.");
        var outlines = Get<Canvas>(timeline, "_visuals").Children.OfType<Rectangle>()
            .Count(rectangle => rectangle.StrokeThickness == 2);
        Check(outlines == expected.Length * 2, "영상·오디오의 실제 선택 테두리가 컷 단위로 표시되지 않았습니다.");
    }

    // 선택 영상의 Shift 클릭은 토글하고 Shift 드래그는 선택을 보존한 채 축을 고정합니다.
    private static void VerifyShiftPlacementClickAndDrag(VideoEditorWindow window)
    {
        var selection = Get<HashSet<Guid>>(window, "_selectedPlacementIds");
        var ids = selection.ToArray();
        var before = Editor(window).Project;
        var field = typeof(VideoEditorWindow).GetField("_placementGesture", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var toggle = typeof(VideoEditorWindow).GetField("_shiftPlacementToggle", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var bounds = (VideoPlacement)Invoke(window, "SelectionBounds")!;
        field.SetValue(window, Invoke(window, "CreatePlacementGesture", bounds, new Point(0, 0), -1));
        toggle.SetValue(window, ids[0]);
        Check((bool)Invoke(window, "TryCompleteShiftPlacementClick", new Point(1, 1))! && !selection.Contains(ids[0]),
            "Shift 클릭이 선택 영상 하나를 해제하지 못했습니다.");
        Invoke(window, "TogglePlacementSelection", ids[0]);
        bounds = (VideoPlacement)Invoke(window, "SelectionBounds")!;
        var gesture = Invoke(window, "CreatePlacementGesture", bounds, new Point(0, 0), -1)!;
        field.SetValue(window, gesture);
        toggle.SetValue(window, ids[0]);
        Invoke(window, "UpdatePlacementGesture", new Point(10, 3), true, false, true);
        Check(!(bool)Invoke(window, "TryCompleteShiftPlacementClick", new Point(10, 3))! && selection.SetEquals(ids),
            "Shift 드래그가 클릭 토글로 처리됐습니다.");
        var currents = (IReadOnlyList<VideoPlacement>)gesture.GetType().GetProperty("Currents")!.GetValue(gesture)!;
        Check(currents.All(p => p.Y == before.Placements.First(o => o.Id == p.Id).Y &&
            p.X == before.Placements.First(o => o.Id == p.Id).X + 10 / before.CompositionView.Zoom), "Shift 그룹 이동의 축이 고정되지 않았습니다.");
        Invoke(window, "CancelPlacementInteraction");
        Check(ReferenceEquals(before, Editor(window).Project), "취소한 Shift 조작이 편집 이력을 변경했습니다.");
        Record("Shift 클릭 토글·그룹 드래그 축 고정", new { selected = ids.Length });
    }

    // 배속·원본 크기·자르기의 복수 선택 차단 및 단일 선택 복원을 확인합니다.
    private static void CheckGroupSingleCommandState(VideoEditorWindow window, bool enabled)
    {
        foreach (var name in new[] { "ClipSpeedInput", "PlacementResetButton", "CropToolButton" })
            Check(Get<Control>(window, name).IsEnabled == enabled, $"{name}의 선택 개수별 활성 상태가 다릅니다.");
    }

    // 변 중앙과 모서리의 상대 좌표를 독립 계산하여 실제 확정·저장·한 번 실행 취소까지 확인합니다.
    private static async Task VerifyGroupResizeCommitAsync(VideoEditorWindow window, HashSet<Guid> selectedIds, int handle, double scaleX, double scaleY)
    {
        Program.Stage = handle == 4 ? "그룹 변 중앙 비균등 크기 확정" : "그룹 모서리 비율 크기 확정";
        var editor = Editor(window);
        var before = editor.Project;
        var members = before.Placements.Where(p => selectedIds.Contains(p.Id)).ToArray();
        var left = members.Min(p => p.X); var top = members.Min(p => p.Y);
        var width = members.Max(p => p.X + p.Width) - left;
        var height = members.Max(p => p.Y + p.Height) - top;
        var dx = -width * (scaleX - 1);
        var dy = handle == 4 ? 91 : -height / 16;
        var expectedLeft = left - width * (scaleX - 1);
        var expectedTop = top - height * (scaleY - 1);
        var expected = members.Select(p => p with
        {
            X = expectedLeft + (p.X - left) * scaleX, Y = expectedTop + (p.Y - top) * scaleY,
            Width = p.Width * scaleX, Height = p.Height * scaleY, Stretch = true
        }).ToArray();
        var bounds = (VideoPlacement)Invoke(window, "SelectionBounds")!;
        var gesture = Invoke(window, "CreatePlacementGesture", bounds, new Point(0, 0), handle)!;
        typeof(VideoEditorWindow).GetField("_placementGesture", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, gesture);
        Invoke(window, "UpdatePlacementGesture", new Point(dx * before.CompositionView.Zoom, dy * before.CompositionView.Zoom), handle == 4, false, true);
        var actual = (IReadOnlyList<VideoPlacement>)gesture.GetType().GetProperty("Currents")!.GetValue(gesture)!;
        foreach (var target in expected)
        {
            var p = actual.Single(p => p.Id == target.Id);
            Check(Math.Abs(p.X - target.X) < .000001 && Math.Abs(p.Y - target.Y) < .000001 &&
                Math.Abs(p.Width - target.Width) < .000001 && Math.Abs(p.Height - target.Height) < .000001 &&
                p.PreserveAspect == target.PreserveAspect && p.Stretch,
                "그룹 크기 조절이 각 영상의 상대 좌표·크기 또는 개별 비율 옵션을 다르게 적용했습니다.");
        }
        Check(ReferenceEquals(editor.Project, before), "그룹 크기 미리보기가 확정 전에 편집본을 변경했습니다.");
        Invoke(window, "CancelPlacementInteraction");
        await InvokeTask(window, "ApplyPlacementsAsync", actual);
        await UntilAsync(() => Get<bool>(window, "_previewReady") && Get<long>(window, "_savedRevision") == Get<long>(window, "_revision"), window);
        Check(editor.Project.Placements.Where(p => !selectedIds.Contains(p.Id)).SequenceEqual(before.Placements.Where(p => !selectedIds.Contains(p.Id))),
            "그룹 크기 확정이 선택하지 않은 영상을 변경했습니다.");
        Check(actual.All(p => editor.Project.Placements.Single(saved => saved.Id == p.Id) == p), "그룹 크기 확정 결과가 모델에 저장되지 않았습니다.");
        await ButtonEditAsync(window, "Undo_Click", before.Clips.Count);
        await UntilAsync(() => Get<long>(window, "_savedRevision") == Get<long>(window, "_revision"), window);
        Check(editor.Project.Placements.SequenceEqual(before.Placements) && editor.Project.CompositionView == before.CompositionView,
            "그룹 크기 조절이 한 번 실행 취소로 전체 배치와 보기를 복원하지 못했습니다.");
        Record("그룹 크기 UI 확정·한 번 실행 취소", new { handle, scaleX, scaleY, members = members.Length });
    }

}
