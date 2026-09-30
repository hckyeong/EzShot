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
    // 기존 숨김 창에서 복수 선택·사각 선택·레이어 순서와 그룹 한 번 실행 취소를 검증합니다.
    private static async Task VideoGroupSelectionChecksAsync(VideoEditorWindow window)
    {
        Program.Stage = "복수 선택과 그룹 배치";
        var originalEditor = Editor(window);
        var before = originalEditor.Project;
        var editor = new VideoTimelineEditor(before);
        var editorField = typeof(VideoEditorWindow).GetField("_editor", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var aspectField = typeof(VideoEditorWindow).GetField("_groupPreserveAspect", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var originalAspect = aspectField.GetValue(window);
        var originalPosition = Player(window).PlaybackSession.Position;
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
            var layers = Get<List<(Image Image, VideoPlacement Bounds, bool Selected)>>(window, "_frozenLayers");
            Check(layers.Count == 3 && layers[0].Selected && !layers[1].Selected && layers[2].Selected,
                "선택·미선택·선택의 표시 순서가 보존되지 않았습니다.");
            Check(layers[0].Bounds.Id == active[0].PlacementId && layers[2].Bounds.Id == active[^1].PlacementId,
                "독립 선택 레이어의 배치 식별자가 다릅니다.");
            var images = layers.Select(l => l.Image.Source).ToArray();
            var zoom = before.CompositionView.Zoom;
            Invoke(window, "UpdatePlacementGesture", new Point(37 * zoom, -19 * zoom), false, false, true);
            var currents = (IReadOnlyList<VideoPlacement>)gesture.GetType().GetProperty("Currents")!.GetValue(gesture)!;
            Check(currents.All(p => p.X == before.Placements.First(o => o.Id == p.Id).X + 37 &&
                p.Y == before.Placements.First(o => o.Id == p.Id).Y - 19), "선택 영상의 이동량이 서로 다릅니다.");
            Check(layers.Select(l => l.Image.Source).SequenceEqual(images), "드래그 중 정지 프레임을 재생성했습니다.");
            Check(ReferenceEquals(editor.Project, before), "그룹 미리보기가 프로젝트를 미리 확정했습니다.");
            Invoke(window, "CancelPlacementInteraction");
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
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "SaveProjectAsync");
            await InvokeTask(window, "RebuildProgramAsync");
            await UntilAsync(() => Get<bool>(window, "_previewReady") && Get<long>(window, "_savedRevision") == Get<long>(window, "_revision"), window);
            Player(window).PlaybackSession.Position = originalPosition;
            Check(ReferenceEquals(Editor(window), originalEditor) && originalEditor.Project.Placements.SequenceEqual(before.Placements) &&
                originalEditor.Project.Clips.SequenceEqual(before.Clips) && originalEditor.Project.CompositionView == before.CompositionView,
                "그룹 검사 후 원래 편집기와 편집 상태가 복원되지 않았습니다.");
            var saved = await new VideoProjectStore(System.IO.Path.Combine(Program.Workspace, "current-project.json")).LoadAsync();
            Check(saved is not null && saved.Placements.SequenceEqual(before.Placements) && saved.Clips.SequenceEqual(before.Clips) &&
                saved.CompositionView == before.CompositionView, "그룹 검사 후 원래 저장 상태가 복원되지 않았습니다.");
            if (originalPlaying) Player(window).Play();
        }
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
