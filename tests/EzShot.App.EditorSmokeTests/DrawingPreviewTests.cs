using System.Reflection;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using EzShot.App.Views;
using EzShot.App.Services;
using EzShot.Core.History;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

internal sealed partial class SmokeApplication
{
    // 배율별 입력점 보존과 정지층 재사용 및 출력·취소 후 자원 해제를 검사합니다.
    private static async Task DrawingPreviewLifetime(ImageEditorWindow window, ShareXEditorSession session)
    {
        foreach (double zoom in new[] { .1d, .25d, 1d, 2d })
        {
            await Step(window, session, $"{zoom}배 준비", () =>
            {
                session.Reset(); session.InsertImage(CreatePng(), new SKPoint(0, 0));
                Invoke(window, "SelectEditorUiTool", "Pen"); Invoke(window, "ApplyImageSurfaceZoom", zoom);
            });
            string before = DrawingPixels(session);
            var surface = (WriteableBitmap)Field(window, "_surfaceBitmap")!;
            string surfaceBefore = DrawingSurfacePixels(surface);
            await Step(window, session, $"{zoom}배 펜 시작", () =>
            {
                DrawingSet(window, "_pointerActive", true);
                session.PointerPressed(new SKPoint(10, 50));
                Check((bool)Invoke(window, "QueueDrawingDisplay")!, "부분 표시가 시작되지 않았습니다.");
                Invoke(window, "FlushPendingDrawingDisplay");
            });
            var below = ((Image)Field(window, "DrawingBelowImage")!).Source;
            var above = ((Image)Field(window, "DrawingAboveImage")!).Source;
            await Step(window, session, $"{zoom}배 입력점·정지층 보존", () =>
            {
                for (int i = 1; i < 1000; i++) session.PointerMoved(new SKPoint(10 + i * .25f, 50 + i % 50));
                Invoke(window, "QueueDrawingDisplay"); Invoke(window, "FlushPendingDrawingDisplay");
                var pending = session.Core.PendingAnnotation as FreehandAnnotation;
                Check(pending?.Points.Count == 1000, "입력점이 누락되었습니다.");
                Check(ReferenceEquals(surface, Field(window, "_surfaceBitmap")), "진행 중 전체 비트맵이 교체되었습니다.");
                Check(DrawingSurfacePixels(surface) == surfaceBefore, "진행 중 전체 비트맵 픽셀이 다시 전송되었습니다.");
                Check(ReferenceEquals(below, ((Image)Field(window, "DrawingBelowImage")!).Source) && ReferenceEquals(above, ((Image)Field(window, "DrawingAboveImage")!).Source), "정지층 참조가 변경되었습니다.");
                var tiles = (Canvas)Field(window, "DrawingTilesCanvas")!;
                Check(tiles.Children.Count >= 2, "경계를 넘은 획의 타일이 늘어나지 않았습니다.");
                Check(tiles.Children.OfType<Canvas>().All(tile => tile.Clip is RectangleGeometry clip && clip.Rect.Width > 0 && clip.Rect.Height > 0), "타일 내부 경계 클립이 없습니다.");
                var layer = (FrameworkElement)Field(window, "DrawingCoordinateLayer")!;
                var scale = layer.RenderTransform as ScaleTransform;
                var displayLayer = (FrameworkElement)Field(window, "DrawingDisplayLayer")!;
                Program.Results.Add(new { @case = Program.Case, stage = $"{zoom}배 실제 계층 관측", pass = true,
                    expectedZoom = zoom, scaleX = scale?.ScaleX, scaleY = scale?.ScaleY, imageZoom = Field(window, "_imageZoom"),
                    outerWidth = displayLayer.Width, outerHeight = displayLayer.Height, innerWidth = layer.Width, innerHeight = layer.Height });
                Check(scale is not null && Math.Abs(scale.ScaleX - zoom) < .000001 && Math.Abs(scale.ScaleY - zoom) < .000001,
                    $"내부 원본 좌표층 배율 불일치: 예상={zoom}, 실제={scale?.ScaleX}/{scale?.ScaleY}, 창배율={Field(window, "_imageZoom")}");
                Check(Math.Abs(displayLayer.Width - session.Width * zoom) < .000001 && Math.Abs(displayLayer.Height - session.Height * zoom) < .000001,
                    $"외부 표시층 크기 불일치: 실제={displayLayer.Width}/{displayLayer.Height}, 예상={session.Width * zoom}/{session.Height * zoom}");
            });
            await Step(window, session, $"{zoom}배 출력 전 확정", () =>
            {
                DrawingSet(window, "_lastPointerPoint", new SKPoint(259.75f, 99));
                Invoke(window, "CommitPendingEditInteractions");
                Check(session.Core.PendingAnnotation is null, "출력 전 입력이 확정되지 않았습니다.");
                Check(Field(window, "_drawingDisplay") is null, "출력 후 표시 자원이 남았습니다.");
                Check(!(bool)Field(window, "_drawingRenderingSubscribed")!, "출력 후 프레임 구독이 남았습니다.");
                using var decoded = SKBitmap.Decode(session.RenderPng());
                Check(decoded.Width == 320 && decoded.Height == 240, "복사·저장 원본 크기가 달라졌습니다.");
            });
            string completed = DrawingPixels(session);
            await Step(window, session, $"{zoom}배 이력·취소", () =>
            {
                session.Undo(); Check(DrawingPixels(session) == before, "실행 취소 원본이 다릅니다.");
                session.Redo(); Check(DrawingPixels(session) == completed, "다시 실행 원본이 다릅니다.");
                for (int repeat = 0; repeat < 12; repeat++)
                {
                    DrawingSet(window, "_pointerActive", true); session.PointerPressed(new SKPoint(20, 20)); session.PointerMoved(new SKPoint(80, 80));
                    Invoke(window, "QueueDrawingDisplay"); Invoke(window, "FlushPendingDrawingDisplay"); Invoke(window, "CancelPointerInteraction");
                    Check(Field(window, "_drawingDisplay") is null, "취소 후 부분 표시 자원이 남았습니다.");
                    Check(!(bool)Field(window, "_drawingRenderingSubscribed")!, "취소 후 프레임 구독이 남았습니다.");
                }
                Check(DrawingPixels(session) == completed, "취소된 획이 원본에 남았습니다.");
            });
            await Step(window, session, $"{zoom}배 원본 보기·복원", () =>
            {
                DrawingStart(window, session);
                var button = (ToggleButton)Field(window, "OriginalViewButton")!;
                button.IsChecked = true; Invoke(window, "OriginalViewButton_Click", button, new RoutedEventArgs());
                DrawingCleared(window);
                button.IsChecked = false; Invoke(window, "OriginalViewButton_Click", button, new RoutedEventArgs());
                Check(DrawingPixels(session) == completed, "원본 보기에서 취소된 획이 남았습니다.");
                DrawingStart(window, session);
                session.Core.Undo();
                Invoke(window, "FlushPendingDrawingDisplay");
                DrawingCleared(window);
                Invoke(window, "CancelPointerInteraction");
            });
        }
        for (int repeat = 0; repeat < 8; repeat++)
        {
            await Queue(() =>
            {
                DrawingStart(window, session);
                var item = ScreenshotHistoryItem.Create("그리기 기록 교체", CreatePng(), false, DateTimeOffset.Now);
                AppServices.History.Add(item); Invoke(window, "SetSourceItem", item, false);
            });
            await ((Task)Field(window, "_sourceImageLoadTask")!).WaitAsync(StageTimeout);
            session = (ShareXEditorSession)Field(window, "_session")!;
            await Step(window, session, $"기록 교체 {repeat}", () =>
            {
                DrawingCleared(window);
                Check(session.Core.Annotations.Count == 0 && !session.CanUndo, "새 기록에 이전 획이나 이력이 남았습니다.");
            });
        }
    }
    // 수명 검사용 짧은 획과 부분 표시를 시작합니다.
    private static void DrawingStart(ImageEditorWindow window, ShareXEditorSession session)
    {
        Invoke(window, "SelectEditorUiTool", "Pen"); DrawingSet(window, "_pointerActive", true);
        session.PointerPressed(new SKPoint(20, 20)); session.PointerMoved(new SKPoint(80, 80));
        Invoke(window, "QueueDrawingDisplay"); Invoke(window, "FlushPendingDrawingDisplay");
    }
    // 표시 자원과 레이어 및 프레임 구독이 모두 해제됐는지 검사합니다.
    private static void DrawingCleared(ImageEditorWindow window)
    {
        Check(Field(window, "_drawingDisplay") is null && Field(window, "_drawingSession") is null, "그리기 상태가 남았습니다.");
        Check(!(bool)Field(window, "_drawingRenderingSubscribed")!, "그리기 프레임 구독이 남았습니다.");
        Check(((Canvas)Field(window, "DrawingTilesCanvas")!).Children.Count == 0, "이전 그리기 타일이 남았습니다.");
        Check(((Image)Field(window, "DrawingBelowImage")!).Source is null && ((Image)Field(window, "DrawingAboveImage")!).Source is null, "이전 그리기 정지층이 남았습니다.");
    }
    // 출력 경로의 원본 픽셀 해시를 반환합니다.
    private static string DrawingPixels(ShareXEditorSession session) { using var bitmap = session.Render(); return Convert.ToHexString(SHA256.HashData(bitmap.GetPixelSpan())); }
    // 표시 비트맵에 실제로 기록된 픽셀 해시를 반환합니다.
    private static string DrawingSurfacePixels(WriteableBitmap bitmap) { using var stream = bitmap.PixelBuffer.AsStream(); return Convert.ToHexString(SHA256.HashData(stream)); }
    // 실제 포인터 처리와 동일하게 검사창의 입력 필드를 지정합니다.
    private static void DrawingSet(ImageEditorWindow window, string name, object value) => typeof(ImageEditorWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
}
