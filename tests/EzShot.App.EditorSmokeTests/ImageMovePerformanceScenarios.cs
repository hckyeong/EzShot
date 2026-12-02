using EzShot.App.Views;
using EzShot.App.Services;
using EzShot.Core.History;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;
using Windows.Foundation;

internal sealed partial class SmokeApplication
{
    // 실제 입력의 후보·임계값·스냅·확정 경로와 이동 표시 자원 재사용을 배율별로 검증합니다.
    private static async Task OptimizedImageMove(ImageEditorWindow window, ShareXEditorSession session, double zoom)
    {
        await Step(window, session, "이미지 네 장 준비", () =>
        {
            var png = CreateMovingImagePng();
            for (int i = 0; i < 4; i++) session.InsertImage(png, new SKPoint(30 + i * 10, 30 + i * 10));
            Invoke(window, "SelectEditorUiTool", "Select");
            Invoke(window, "ApplyImageSurfaceZoom", zoom);
        });
        var before = session.RenderPng();
        var target = session.Core.Annotations.OfType<ImageAnnotation>().Last();
        var pixels = target.ImageBitmap;
        var bounds = target.GetBounds();
        var start = new SKPoint(bounds.MidX, bounds.MidY);
        await CenterDropTestPoint(window, start);
        long version = session.ContentVersion;
        await Step(window, session, "미선택 본문과 클릭 임계값", () =>
        {
            Check((bool)Invoke(window, "TryPrepareImageMoveAt", start)!, "미선택 이미지를 이동 후보로 잡지 못했습니다.");
            var pressed = (Point)Field(window, "_capturePressPoint")!;
            Invoke(window, "TryStartPendingImageMove", new Point(pressed.X + 3, pressed.Y));
            Check(!(bool)Field(window, "_dropActive")!, "임계값 전 이미지 표시를 준비했습니다.");
            Check(session.ContentVersion == version, "클릭이 이미지 내용을 변경했습니다.");
        });
        await Step(window, session, "드래그 시작과 반복 좌표 변경", () =>
        {
            var pressed = (Point)Field(window, "_capturePressPoint")!;
            Invoke(window, "TryStartPendingImageMove", new Point(pressed.X + 8, pressed.Y));
            Check((bool)Field(window, "_dropActive")!, "임계값 이후 이미지 이동이 시작되지 않았습니다.");
            var uploaded = Field(window, "_moveMovingBitmap");
            long revision = session.Revision;
            for (int i = 0; i < 20; i++) Invoke(window, "UpdateImageDrop", new Point(pressed.X + 8 + i % 3, pressed.Y));
            Check(ReferenceEquals(uploaded, Field(window, "_moveMovingBitmap")), "이동 중 픽셀 업로드를 교체했습니다.");
            Check(session.Revision == revision && session.ContentVersion == version, "미리보기가 문서를 변경했습니다.");
            Check(ReferenceEquals(pixels, target.ImageBitmap) && target.GetBounds() == bounds, "미리보기 중 원본 객체를 변경했습니다.");
            Check(((Image)Field(window, "SourceImage")!).Visibility == Visibility.Collapsed, "원래 위치의 이미지가 중복 표시됩니다.");
        });
        var cached = Field(window, "_moveMovingBitmap");
        await Step(window, session, "취소와 동일 자원 재사용", () =>
        {
            Invoke(window, "CancelImageDrop");
            CheckPixels(before, session.RenderPng());
            Check((bool)Invoke(window, "BeginImageMove", target.Id, new SKPoint(64, 48))!, "다시 이동을 시작하지 못했습니다.");
            Check(ReferenceEquals(cached, Field(window, "_moveMovingBitmap")), "취소 후 동일 이미지 표시를 다시 만들었습니다.");
            Invoke(window, "CancelImageDrop");
            session.Core.Select(null);
        });
        await CenterDropTestPoint(window, start);
        await Step(window, session, "다음 입력 좌표 준비", () =>
        {
            Check((bool)Invoke(window, "TryPrepareImageMoveAt", start)!, "확정 검사 이동 후보 실패");
        });
        await Step(window, session, "확정 검사 드래그 시작", () =>
        {
            var pressed = (Point)Field(window, "_capturePressPoint")!;
            Invoke(window, "TryStartPendingImageMove", new Point(pressed.X + 8, pressed.Y));
            Check((bool)Field(window, "_dropActive")!, "확정 검사 이동이 시작되지 않았습니다.");
        });
        var released = start + new SKPoint((float)(8 / zoom), 0);
        await CenterDropTestPoint(window, released);
        await Step(window, session, "캔버스 내부 이동 확정", () =>
        {
            var surface = (FrameworkElement)Field(window, "ImageSurface")!;
            var viewer = (ScrollViewer)Field(window, "EditorScrollViewer")!;
            var point = surface.TransformToVisual(viewer).TransformPoint(new Point(released.X * zoom, released.Y * zoom));
            // 실제 포인터 해제처럼 마지막 화면 좌표를 갱신한 다음 확정합니다.
            Invoke(window, "UpdateImageDrop", point);
            Check((bool)Field(window, "_dropInside")!, "확정 좌표가 작업 영역 밖입니다.");
            Invoke(window, "CompleteImageDrop");
            Check(session.Width == 320 && session.Height == 240, "내부 이동이 캔버스 크기를 변경했습니다.");
            var moved = session.Core.Annotations.OfType<ImageAnnotation>().Last();
            var expectedX = zoom == .1 ? 158 : zoom == .25 ? 96 : bounds.Left + 8 / zoom;
            Check(Math.Abs(moved.StartPoint.X - expectedX) < .05, "배율과 정렬 스냅을 반영한 이동 좌표 불일치");
            Check(ReferenceEquals(pixels, moved.ImageBitmap), "내부 이동에서 이미지 픽셀을 복제했습니다.");
        });
        await Step(window, session, "확정 후 캐시 재사용과 실행 취소", () =>
        {
            Check((bool)Invoke(window, "BeginImageMove", target.Id, new SKPoint(64, 48))!, "확정 후 이동 시작 실패");
            Check(ReferenceEquals(cached, Field(window, "_moveMovingBitmap")), "내부 이동 확정 후 정지 캐시를 다시 업로드했습니다.");
            Invoke(window, "CancelImageDrop");
            session.Undo();
            CheckPixels(before, session.RenderPng());
            Check(Math.Abs((double)Field(window, "_imageZoom")! - zoom) < .001, "확정 또는 실행 취소가 배율을 변경했습니다.");
        });
    }

    // 반복 취소와 원본 보기·효과 전환에서 미리보기 연결 및 자원이 남지 않는지 확인합니다.
    private static async Task ImageMoveLifetime(ImageEditorWindow window, ShareXEditorSession session)
    {
        await Step(window, session, "반복 이동 준비", () =>
        {
            session.InsertImage(CreateMovingImagePng(), new SKPoint(30, 30));
            Invoke(window, "SelectEditorUiTool", "Select");
            session.Core.Select(session.Core.Annotations.Last());
        });
        var target = session.Core.Annotations.OfType<ImageAnnotation>().Last();
        byte[] before = session.RenderPng();
        await Step(window, session, "백 회 취소와 자원 재사용", () =>
        {
            object? cached = null;
            for (int i = 0; i < 100; i++)
            {
                Check((bool)Invoke(window, "BeginImageMove", target.Id, new SKPoint(40, 40))!, "반복 이동 시작 실패");
                var current = Field(window, "_moveMovingBitmap");
                if (i == 0) cached = current;
                else Check(ReferenceEquals(cached, current), "반복 취소에서 캐시가 계속 재생성됩니다.");
                Invoke(window, "CancelImageDrop");
                Check(Field(window, "_dropScrollTimer") == null && ((Canvas)Field(window, "ImageDropOverlay")!).Children.Count == 0, "취소 후 표시 또는 타이머 잔류");
            }
            CheckPixels(before, session.RenderPng());
        });
        await Step(window, session, "원본 보기 진입 시 이동 취소", () =>
        {
            Check((bool)Invoke(window, "BeginImageMove", target.Id, new SKPoint(40, 40))!, "원본 보기 전 이동 시작 실패");
            var button = (ToggleButton)Field(window, "OriginalViewButton")!;
            button.IsChecked = true;
            Invoke(window, "OriginalViewButton_Click", button, new RoutedEventArgs());
            Check(!(bool)Field(window, "_dropActive")! && Field(window, "_moveMovingBitmap") == null, "원본 보기 전환 후 이동 캐시가 남습니다.");
            Check(Field(window, "_dropScrollTimer") == null, "원본 보기에서 이동 타이머가 남습니다.");
            button.IsChecked = false;
            Invoke(window, "OriginalViewButton_Click", button, new RoutedEventArgs());
            CheckPixels(before, session.RenderPng());
        });
        await Step(window, session, "효과 진입 시 이동 취소", () =>
        {
            session.Core.Select(target);
            Check((bool)Invoke(window, "BeginImageMove", target.Id, new SKPoint(40, 40))!, "효과 전 이동 시작 실패");
            Invoke(window, "OpenEditorEffectPanel", ImageEditorUiCatalog.FindTool("Background")!);
            Check(!(bool)Field(window, "_dropActive")! && Field(window, "_moveMovingBitmap") == null, "효과 전환 후 이동 캐시가 남습니다.");
            Invoke(window, "CloseEditorEffectPanel");
            CheckPixels(before, session.RenderPng());
        });
    }

    // 사용자 파일을 읽지 않는 작은 반투명 이미지 표본을 만듭니다.
    private static byte[] CreateMovingImagePng()
    {
        using var bitmap = new SKBitmap(128, 96, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(50, 160, 220, 170));
            using var paint = new SKPaint { Color = SKColors.Orange };
            canvas.DrawRect(16, 16, 48, 40, paint);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    // 이동 준비 중 기록을 백 회 교체하며 이전 세션의 표시 참조와 타이머가 해제되는지 검증합니다.
    private static async Task ImageMoveRecordLifetime(ImageEditorWindow window, ShareXEditorSession session)
    {
        var basePng = CreatePng();
        var imagePng = CreateMovingImagePng();
        var current = session;
        for (int i = 0; i < 100; i++)
        {
            await Queue(() =>
            {
                current.InsertImage(imagePng, new SKPoint(30, 30));
                Invoke(window, "SelectEditorUiTool", "Select");
                current.Core.Select(current.Core.Annotations.Last());
                Check((bool)Invoke(window, "BeginImageMove", current.Core.SelectedAnnotation!.Id, new SKPoint(40, 40))!, "기록 전환 전 이동 준비 실패");
                Check(Field(window, "_moveMovingBitmap") is not null, "기록 전환 전에 이동 자원이 생성되지 않았습니다.");
                var item = ScreenshotHistoryItem.Create("이동 수명 검사", basePng, false, DateTimeOffset.Now);
                AppServices.History.Add(item);
                Invoke(window, "SetSourceItem", item, false);
            });
            await ((Task)Field(window, "_sourceImageLoadTask")!).WaitAsync(StageTimeout);
            current = (ShareXEditorSession)Field(window, "_session")!;
            await Step(window, current, $"이동 중 기록 전환 {i + 1}회", () =>
            {
                Check(!(bool)Field(window, "_dropActive")! && Field(window, "_pendingImageMove") is null, "이전 기록의 이동 상태가 남았습니다.");
                Check(Field(window, "_moveDisplaySession") is null && Field(window, "_moveDisplayImageIdentity") is null, "이전 세션이나 원본 비트맵 참조가 남았습니다.");
                Check(Field(window, "_moveMovingBitmap") is null && Field(window, "_moveBelowBitmap") is null && Field(window, "_moveAboveBitmap") is null, "이전 표시 캐시가 남았습니다.");
                Check(Field(window, "_dropScrollTimer") is null && ((Canvas)Field(window, "ImageDropOverlay")!).Children.Count == 0, "이전 타이머나 표시 레이어가 남았습니다.");
                Check(current.Core.Annotations.Count == 0 && !current.CanUndo, "이전 문서의 이미지나 이력이 새 기록에 남았습니다.");
            });
        }
    }
}
