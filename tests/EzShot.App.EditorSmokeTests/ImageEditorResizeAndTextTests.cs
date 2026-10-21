using EzShot.App.Views;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;
using Windows.Foundation;

internal sealed partial class SmokeApplication
{
    // 기존 글자 크기 입력기가 확정 텍스트의 경계와 픽셀을 바꾸고 재편집 중에도 같은 객체에 연결됩니다.
    private static async Task SelectedTextFontResize(ImageEditorWindow window, ShareXEditorSession session)
    {
        SKRect originalBounds = default;
        Guid id = default;
        await Step(window, session, "기존 텍스트 선택과 크기 입력", () =>
        {
            session.CommitText(new SKPoint(20, 20), "한글\n문장");
            var annotation = (TextAnnotation)session.Core.Annotations.Single();
            id = annotation.Id;
            originalBounds = annotation.GetBounds();
            session.Core.Select(annotation);
            Invoke(window, "SynchronizeSelectedAnnotation");
            Check(((FrameworkElement)Field(window, "TextSizePropertyPanel")!).Visibility == Visibility.Visible, "선택 텍스트의 크기 입력이 숨겨졌습니다.");
            ((NumberBox)Field(window, "TextSizeNumberBox")!).Value = 48;
            Invoke(window, "EndAnnotationOptionDisplay");
        });
        await Step(window, session, "글자 경계 확대와 실행 취소", () =>
        {
            var annotation = (TextAnnotation)session.Core.Annotations.Single();
            Check(annotation.FontSize == 48 && annotation.GetBounds().Width > originalBounds.Width && annotation.GetBounds().Height > originalBounds.Height,
                "글자 크기만 바뀌고 선택 경계가 이전 크기에 남았습니다.");
            session.Undo();
            Check(((TextAnnotation)session.Core.Annotations.Single()).FontSize == 24 && session.Core.Annotations.Single().GetBounds() == originalBounds, "한 번의 실행 취소로 글자와 경계를 복원하지 못했습니다.");
            session.Redo();
        });
        await Step(window, session, "내용 편집에서 속성으로 이동", () =>
        {
            var annotation = (TextAnnotation)session.Core.Annotations.Single();
            session.Core.Select(annotation);
            Invoke(window, "BeginInlineTextEdit", annotation.StartPoint, annotation);
            var input = (TextBox)Field(window, "InlineTextEditor")!;
            input.Text = "새 내용";
            var size = (NumberBox)Field(window, "TextSizeNumberBox")!;
            Invoke(window, "BeginAnnotationOptionInput", size);
            size.Value = 18;
            Invoke(window, "EndAnnotationOptionDisplay");
            var updated = (TextAnnotation)session.Core.Annotations.Single();
            Check(updated.Id == id && updated.Text == "새 내용" && updated.FontSize == 18, "속성 이동 뒤 같은 텍스트에 새 크기가 반영되지 않았습니다.");
            Check(session.Core.SelectedAnnotation?.Id == id && input.Visibility == Visibility.Collapsed, "속성 편집을 위한 선택 유지가 실패했습니다.");
        });
    }

    // 숨김 창의 실제 XAML 배치를 바꿔 맞춤·입력 위치·도구 전환 배율 보존과 타이머 해제를 확인합니다.
    private static async Task ImageWindowResizeFit(ImageEditorWindow window, ShareXEditorSession session)
    {
        var root = (FrameworkElement)Field(window, "IntegratedResultRoot")!;
        var viewer = (ScrollViewer)Field(window, "EditorScrollViewer")!;
        await Step(window, session, "최초 배치", () => ArrangeImageRoot(root, 1200, 900));
        await Task.Delay(300);
        foreach (var dimensions in new[] { new Size(900, 650), new Size(1400, 1000), new Size(1100, 800) })
        {
            await Step(window, session, $"창 배치 변경 {dimensions}", () =>
            {
                Invoke(window, "ApplyImageSurfaceZoom", .75);
                ArrangeImageRoot(root, dimensions.Width, dimensions.Height);
            });
            await Task.Delay(300);
            await Step(window, session, "새 크기에 화면 맞춤", () =>
            {
                var expected = Math.Clamp(Math.Min((viewer.ActualWidth - 24) / session.Width, (viewer.ActualHeight - 24) / session.Height), .05, 8);
                Check(viewer.ActualWidth > 24 && viewer.ActualHeight > 24, "검사 표시 영역이 배치되지 않았습니다.");
                Check(Math.Abs((double)Field(window, "_imageZoom")! - expected) < .001, "창 크기 변경 후 화면에 맞춰지지 않았습니다.");
            });
        }
        await Step(window, session, "텍스트 입력 중 크기 변경", () =>
        {
            Invoke(window, "SelectEditorUiTool", "Text");
            Invoke(window, "BeginInlineTextEdit", new SKPoint(30, 40), null!);
            ((TextBox)Field(window, "InlineTextEditor")!).Text = "입력 유지";
            ArrangeImageRoot(root, 1000, 720);
        });
        await Task.Delay(300);
        await Step(window, session, "입력 위치와 내용 유지", () =>
        {
            var input = (TextBox)Field(window, "InlineTextEditor")!;
            var zoom = (double)Field(window, "_imageZoom")!;
            Check(input.Text == "입력 유지" && Math.Abs(Canvas.GetLeft(input) - 30 * zoom) < .001 && Math.Abs(Canvas.GetTop(input) - 40 * zoom) < .001,
                "화면 맞춤 후 텍스트 입력 위치 또는 내용이 바뀌었습니다.");
            Invoke(window, "CompleteInlineTextEdit");
            Invoke(window, "ApplyImageSurfaceZoom", .75);
            Invoke(window, "SelectEditorUiTool", "Select");
            root.UpdateLayout();
        });
        await Task.Delay(300);
        await Step(window, session, "도구 전환 배율 유지", () =>
            Check(Math.Abs((double)Field(window, "_imageZoom")! - .75) < .001, "도구 전환이 화면 맞춤을 실행했습니다."));
        await Step(window, session, "닫기 전 예약", () => ArrangeImageRoot(root, 950, 700));
        var timer = (DispatcherQueueTimer)Field(window, "_imageWindowFitTimer")!;
        window.Close();
        Check(!timer.IsRunning && Field(window, "_imageWindowFitTimer") is null, "닫힌 창의 맞춤 예약이 남았습니다.");
    }

    // 창을 표시하거나 활성화하지 않고 크기가 다른 루트의 측정·배치 이벤트를 발생시킵니다.
    private static void ArrangeImageRoot(FrameworkElement root, double width, double height)
    {
        root.Width = width;
        root.Height = height;
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
    }
}
