using System.Reflection;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

internal sealed partial class VideoSmokeApplication
{
    // 실제 손잡이 판정·드래그·정렬선과 확정 후 저장·실행 취소를 숨김 편집창에서 확인합니다.
    private static async Task MultitrackResizeChecksAsync(VideoEditorWindow window)
    {
        Program.Stage = "변 중앙 손잡이와 크기 조절 스냅";
        var originalEditor = Editor(window);
        var originalProject = originalEditor.Project;
        var selectedField = typeof(VideoEditorWindow).GetField("_selectedClip", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var originalSelection = selectedField.GetValue(window);
        var editorField = typeof(VideoEditorWindow).GetField("_editor", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var gestureField = typeof(VideoEditorWindow).GetField("_placementGesture", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        var assetId = originalProject.Clips.First().AssetId;
        editor.Insert(assetId, TimeSpan.FromSeconds(5), TimeSpan.Zero, 200, 100, 100, 100);
        editor.Insert(assetId, TimeSpan.FromSeconds(5), TimeSpan.Zero, 100, 100, 500, 300);
        var selected = editor.Project.Placements[0];
        try
        {
            editorField.SetValue(window, editor);
            selectedField.SetValue(window, editor.Project.Clips[0].Id);
            foreach (var zoom in new[] { .05, .25, 2 })
            {
                editor.SetCompositionView(new(zoom, 70, 40));
                Invoke(window, "RefreshComposition");
                var handles = Get<Canvas>(window, "CompositionGuides").Children.OfType<Rectangle>()
                    .Where(handle => Equals(handle.Tag, "PlacementResizeHandle")).ToArray();
                Check(handles.Length == 8, "모서리와 변 중앙에 여덟 손잡이가 표시되지 않았습니다.");
                for (var handle = 0; handle < 8; handle++)
                {
                    var (x, y) = VideoPlacementResize.GetHandlePosition(selected, handle);
                    var screen = (Point)Invoke(window, "WorldToScreen", x, y)!;
                    Check((int)Invoke(window, "HitPlacementHandle", screen)! == handle, "축소된 선택 영역에서 가까운 손잡이를 선택하지 못했습니다.");
                    Check(!(bool)Invoke(window, "TryBeginCompositionPan", screen, true, false)!, "손잡이 클릭이 화면 이동으로 처리됐습니다.");
                }
            }
            Record("여덟 손잡이 표시·5/25/200% 선택·화면 이동 우선순위", new { handles = 8, zooms = 3 });
            editor.SetCompositionView(new(.25, 70, 40));
            var before = editor.Project;
            var gesture = Invoke(window, "CreatePlacementGesture", selected, new Point(0, 0), 5)!;
            gestureField.SetValue(window, gesture);
            Check(gesture.GetType().GetProperty("Snapping")!.GetValue(gesture) is not null, "크기 조절 시작에 스냅 세션이 없습니다.");
            Invoke(window, "UpdatePlacementGesture", new Point(197 * .25, 99 * .25), true, false, false);
            var current = ResizeCurrent(gesture);
            Check(current.X == 100 && current.Y == 100 && current.Width == 400 && current.Height == 100 && current.PreserveAspect,
                "중앙 손잡이가 비율 옵션·Shift를 무시하거나 움직이는 변을 정렬하지 못했습니다.");
            Check(ResizeGuides(window).Length == 1 && ResizeGuides(window)[0].X1 == 195, "크기 조절 안내선이 세계 좌표와 다릅니다.");
            Invoke(window, "UpdatePlacementGesture", new Point(197 * .25, 99 * .25), true, false, true);
            Check(ResizeCurrent(gesture).Width == 397 && ResizeGuides(window).Length == 0, "Ctrl 해제가 크기 조절 원시 위치를 복구하지 못했습니다.");
            gesture = Invoke(window, "CreatePlacementGesture", selected, new Point(0, 0), 5)!;
            gestureField.SetValue(window, gesture);
            Invoke(window, "UpdatePlacementGesture", new Point(196 * .25, 0), false, true, false);
            current = ResizeCurrent(gesture);
            Check(current.X == -100 && current.Width == 600 && current.Y == 100 && current.Height == 100,
                "Alt 중앙 핸들 정렬이 고정 중심이나 반대 축을 바꿨습니다.");
            gesture = Invoke(window, "CreatePlacementGesture", selected, new Point(0, 0), 3)!;
            gestureField.SetValue(window, gesture);
            Invoke(window, "UpdatePlacementGesture", new Point(197 * .25, 0), false, false, false);
            current = ResizeCurrent(gesture);
            Check(current.Width == 400 && current.Height == 200 && ResizeGuides(window).Length == 2, "모서리 비율 정렬 또는 양축 안내가 다릅니다.");
            Check(ReferenceEquals(editor.Project, before), "크기 조절 미리보기가 프로젝트를 확정했습니다.");
            Invoke(window, "CancelPlacementInteraction");
            Check(gestureField.GetValue(window) is null && ResizeGuides(window).Length == 0, "크기 조절 취소 후 임시 상태가 남았습니다.");
            Record("중앙·모서리 크기 스냅·비율·Ctrl·Alt·취소", new { preservedAspectOption = true, deferredCommit = true });
        }
        finally
        {
            Invoke(window, "CancelPlacementInteraction");
            editorField.SetValue(window, originalEditor);
            selectedField.SetValue(window, originalSelection);
            Invoke(window, "RefreshComposition");
        }

        var placement = originalProject.Placements[0];
        selectedField.SetValue(window, originalProject.Clips.First(c => c.PlacementId == placement.Id).Id);
        var realGesture = Invoke(window, "CreatePlacementGesture", placement, new Point(0, 0), 5)!;
        gestureField.SetValue(window, realGesture);
        Invoke(window, "UpdatePlacementGesture", new Point(20, 10), false, false, true);
        var resized = ResizeCurrent(realGesture);
        Invoke(window, "CancelPlacementInteraction");
        await InvokeTask(window, "ApplyPlacementAsync", resized);
        await UntilAsync(() => Get<bool>(window, "_previewReady") && Get<long>(window, "_savedRevision") == Get<long>(window, "_revision"), window);
        var saved = await new VideoProjectStore(System.IO.Path.Combine(Program.Workspace, "current-project.json")).LoadAsync();
        Check(saved is not null && saved.Placements.Single(p => p.Id == placement.Id) == resized && resized.Height == placement.Height,
            "실제 영상의 한 축 크기 조절 결과가 저장되지 않았습니다.");
        await ButtonEditAsync(window, "Undo_Click", originalProject.Clips.Count);
        Check(originalEditor.Project.Placements.SequenceEqual(originalProject.Placements), "크기 조절 실행 취소가 이전 배치를 복구하지 못했습니다.");
        selectedField.SetValue(window, originalSelection);
        Invoke(window, "RefreshComposition");
        Record("중앙 핸들 확정·실제 미리보기·저장·실행 취소", new { originalWidth = placement.Width, resized.Width });
    }

    // 실제 드래그 세션이 계산한 임시 크기를 읽습니다.
    private static VideoPlacement ResizeCurrent(object gesture) =>
        (VideoPlacement)gesture.GetType().GetProperty("Current")!.GetValue(gesture)!;

    // 화면에 표시된 공간 스냅 안내선만 읽습니다.
    private static Line[] ResizeGuides(VideoEditorWindow window) => Get<Canvas>(window, "CompositionGuides").Children
        .OfType<Line>().Where(line => Equals(line.Tag, "PlacementSnapGuide")).ToArray();
}
