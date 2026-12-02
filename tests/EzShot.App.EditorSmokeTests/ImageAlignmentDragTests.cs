using EzShot.App.Views;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using SkiaSharp;
using Windows.Foundation;

internal sealed partial class SmokeApplication
{
    // 실제 드래그 경로에서 배율별 정렬·가이드·확정 좌표와 취소 시 자원 정리를 확인합니다.
    private static async Task ImageAlignmentDrag(ImageEditorWindow window, ShareXEditorSession session, double zoom)
    {
        await Step(window, session, "이동 준비", () =>
        {
            session.InsertImage(CreateMovingImagePng(), new SKPoint(40, 40));
            Invoke(window, "SelectEditorUiTool", "Select");
            Invoke(window, "ApplyImageSurfaceZoom", zoom);
            session.Core.Select(session.Core.Annotations.Single());
            Check((bool)Invoke(window, "BeginImageMove", session.Core.Annotations.Single().Id, new SKPoint(0, 0))!, "이미지 이동을 시작하지 못했습니다.");
        });
        var requested = new SKPoint(320 + (float)(2 / zoom), (float)(2 / zoom));
        await CenterDropTestPoint(window, requested);
        await Step(window, session, "가장자리 정렬과 가이드", () =>
        {
            var surface = (FrameworkElement)Field(window, "ImageSurface")!;
            var viewer = (ScrollViewer)Field(window, "EditorScrollViewer")!;
            var revision = session.Revision;
            var point = surface.TransformToVisual(viewer).TransformPoint(new Point(requested.X * zoom, requested.Y * zoom));
            Invoke(window, "UpdateImageDrop", point);
            Check((bool)Field(window, "_dropInside")!, "스냅 검사 위치가 화면 밖입니다.");
            var position = (SKPoint)Field(window, "_dropPosition")!;
            Check(Math.Abs(position.X - 320) < .01 && Math.Abs(position.Y) < .01, "오른쪽 가장자리·윗변 정렬이 맞지 않습니다.");
            Check(session.Revision == revision && session.Width == 320, "정렬 미리보기가 문서를 바꿨습니다.");
            var vertical = (Line)Field(window, "_imageSnapVertical")!;
            var horizontal = (Line)Field(window, "_imageSnapHorizontal")!;
            var origin = surface.TransformToVisual((Canvas)Field(window, "ImageDropOverlay")!).TransformPoint(new Point());
            Check(vertical.Visibility == Visibility.Visible && horizontal.Visibility == Visibility.Visible, "정렬 안내선이 보이지 않습니다.");
            Check(Math.Abs(vertical.X1 - (origin.X + 320 * zoom)) < .01 && Math.Abs(horizontal.Y1 - origin.Y) < .01, "안내선과 이미지의 정렬 좌표가 다릅니다.");
            Invoke(window, "CompleteImageDrop");
            Check(session.Width == 448 && session.Height == 240, "확정된 캔버스 바운드가 다릅니다.");
            Check(session.Core.SelectedAnnotation!.StartPoint == new SKPoint(320, 0), "놓은 이미지에 스냅이 적용되지 않았습니다.");
            Check(((Canvas)Field(window, "ImageDropOverlay")!).Children.Count == 0 && vertical.Visibility == Visibility.Collapsed, "완료 후 안내선이 남습니다.");
            session.Undo();
            Check(session.Width == 320 && session.Core.SelectedAnnotation!.StartPoint == new SKPoint(40, 40), "스냅 이동을 한 번에 취소하지 못했습니다.");
        });
        await Step(window, session, "자유 이동과 축 고정", () =>
        {
            Check((bool)Invoke(window, "BeginImageMove", session.Core.SelectedAnnotation!.Id, new SKPoint(0, 0))!, "스냅 해제 검사 시작 실패");
            var bounds = new SKRect(323, 2, 451, 98);
            var bypass = (SKRect)Invoke(window, "SnapImageDrop", bounds, new Point(), true, true, true)!;
            Check(bypass == bounds, "Ctrl 자유 이동이 정렬되었습니다.");
            Check(((Line)Field(window, "_imageSnapVertical")!).Visibility == Visibility.Collapsed, "자유 이동에 안내선이 남습니다.");
            var locked = (SKRect)Invoke(window, "SnapImageDrop", bounds, new Point(), true, false, false)!;
            Check(locked.Left == 320 && locked.Top == 2, "Shift 고정 축이 정렬 때문에 움직였습니다.");
            Invoke(window, "UpdateImageDrop", new Point(-1, -1));
            Check(((Line)Field(window, "_imageSnapVertical")!).Visibility == Visibility.Collapsed, "화면 이탈 후 안내선이 남습니다.");
            Invoke(window, "CancelImageDrop");
            Check(((Canvas)Field(window, "ImageDropOverlay")!).Children.Count == 0, "취소 후 안내선이 남습니다.");
        });
    }
}
