using System.Reflection;
using System.Text.Json;
using EzShot.App.Services;
using EzShot.App.Views;
using EzShot.Core.History;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using ShareX.ImageEditor.Core.ImageEffects.Parameters;
using SkiaSharp;
using Windows.Foundation;

internal static class Program
{
    internal static readonly List<object> Results = [];
    internal static string Case = "초기화", Stage = "시작";
    internal static bool Failed;
    internal static readonly string CasePrefix = Environment.GetEnvironmentVariable("EZSHOT_EDITOR_SMOKE_CASE_PREFIX") ?? "";
    internal static readonly bool ContinueOnFailure = Environment.GetEnvironmentVariable("EZSHOT_EDITOR_SMOKE_CONTINUE_ON_FAILURE") == "1";
    private static string _report = "";

    // 제품 자원을 사용하는 별도 숨김 프로세스를 시작하고 실패 종료 코드를 보존합니다.
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1) return 2;
        _report = Path.GetFullPath(args[0]);
        try
        {
            Save(false);
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(parameters =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                _ = new SmokeApplication();
            });
        }
        catch (Exception exception) { Failure(exception); }
        return Failed || !File.Exists(_report) ? 1 : Environment.ExitCode;
    }

    // 단계별 판정과 마지막 정상 완료 여부를 원자적으로 기록합니다.
    internal static void Save(bool completed)
    {
        var json = JsonSerializer.Serialize(new
        {
            schemaVersion = 1, completed, passed = completed && !Failed,
            casePrefix = CasePrefix,
            limitations = new[] { "창 활성화 및 실제 포인터 입력 미검사", "파일 선택기와 실제 한글 IME 입력 미검사", "배율은 좌표 변환 및 오버레이 수치 검사이며 실제 모니터 DPI 검사 아님" },
            results = Results
        }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_report + ".tmp", json);
        File.Move(_report + ".tmp", _report, true);
    }

    // 예외를 성공으로 처리하지 않고 현재 단계의 실패와 비정상 종료 코드를 남깁니다.
    internal static void Failure(Exception exception)
    {
        Failed = true;
        Environment.ExitCode = 1;
        Results.Add(new { @case = Case, stage = Stage, pass = false, error = (exception.InnerException ?? exception).ToString() });
        Save(false);
    }
}

internal sealed partial class SmokeApplication : EzShot.App.App
{
    private static readonly TimeSpan StageTimeout = TimeSpan.FromSeconds(15);
    private static readonly string[] Transforms = ["Rotate", "Flip", "Resize", "CanvasSize", "AutoCrop"];

    // 제품 App의 InitializeComponent를 그대로 사용하고 미처리 예외는 차단 없이 실패로 기록합니다.
    public SmokeApplication() => UnhandledException += (_, args) => Program.Failure(args.Exception);

    // 숨김 편집 동작을 검사하며 캔버스 조건은 같은 창에서 원본을 복원해 연속 검증합니다.
    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var lifetime = new Window();
        lifetime.AppWindow.Hide();
        try
        {
            Check(ImageEditorUiCatalog.Tools.Count == 33, "도구 카탈로그가 33개가 아닙니다.");
            await WithWindow("외부 사진 열기/확인·취소·교체", ExternalImageOpen);
            await WithWindow("외부 사진 열기/형식", ExternalImageFormats);
            await WithWindow("외부 사진 열기/방향과 비트맵", ExternalImageOrientation);
            await WithWindow("외부 사진 열기/종료 취소", ExternalImageCancellation);
            await WithWindow("스포이드/픽셀·배율·알파", EyedropperPixels);
            await WithWindow("스포이드/도구·선택 주석·이력", EyedropperTool);
            await WithWindow("스포이드/배경·그라데이션·효과", EyedropperColorInputs);
            await WithWindow("스포이드/취소·키 반복·수명", EyedropperLifetime);
            await WithWindow("기록 전환/자동 확정·원본 보존", HistoryAutoCommit);
            foreach (var tool in new[] { "Rectangle", "Crop", "Padding" })
                await WithWindow("기록 전환/미확정 " + tool, (window, session) => HistoryPendingCommit(window, session, tool));
            await WithWindow("기록 전환/확정 실패 보존", HistoryCommitFailure);
            foreach (var scenario in new[] { "선택 기본", "선택 숫자 포커스", "선택 속성 버튼", "도구 전환과 키 반복", "효과 패널", "인라인 입력 취소" })
                await WithWindow("Esc/" + scenario, (window, session) => EscapeKeyboard(window, session, scenario));
            foreach (var tool in ImageEditorUiCatalog.Tools)
                await WithWindow("기본/" + tool.Id, (window, session) => Basic(window, session, tool.Id));
            foreach (var tool in new[] { "Highlight", "Blur", "Pixelate", "Magnify" })
                foreach (var mode in new[] { "완료", "취소", "성장" })
                    await WithWindow("미세영역/" + tool + "/" + mode, (window, session) => Fine(window, session, tool, mode));
            foreach (var scale in new[] { 1d, 1.25d, 1.5d, 2d })
                foreach (var tool in new[] { "Crop", "CutOut" })
                    foreach (var vertical in new[] { false, true })
                        await WithWindow($"선택/{tool}/{vertical}/{scale}", (window, session) => Selection(window, session, tool, vertical, scale));
            await WithWindow("연속변형", Continuous);
            await WithWindow("주석·효과/배율별 이력", AnnotationPreviewHistory);
            foreach (var tool in new[] { "Crop", "CutOut" })
                foreach (var release in new[] { false, true })
                    await WithWindow($"기록교체/{tool}/{release}", (window, session) => ReplaceRecord(window, session, tool, release));
            await WithWindow("숫자입력/일반 옵션", (window, session) => NumberInput(window, session, false));
            await WithWindow("숫자입력/저장 기본값 복원", ImagePreferencesRestore);
            await WithWindow("숫자입력/효과 옵션", (window, session) => NumberInput(window, session, true));
            await WithWindow("숫자입력/선 굵기", (window, session) => CommonNumberInput(window, session, false));
            await WithWindow("숫자입력/글자 크기", (window, session) => CommonNumberInput(window, session, true));
            await WithWindow("텍스트/직접 여러 줄 입력", InlineText);
            await WithWindow("사진 편집 추가/텍스트 크기 재편집", SelectedTextFontResize);
            await WithWindow("사진 편집 추가/창 크기 화면 맞춤", ImageWindowResizeFit);
            await WithWindow("픽셀 선택/사각형과 자유 변형", PixelSelectionRectangle);
            await WithWindow("픽셀 선택/올가미 취소와 수명", PixelSelectionLasso);
            await WithWindow("채우기/스포이드와 선택 영역", BucketFillAndEyedropper);
            await WithWindow("채우기/변형 픽셀 삭제", DeletePixelSelection);
            await WithWindow("영역 클립보드/변형 없이 삭제", DeleteUntransformedSelection);
            await WithWindow("영역 클립보드/복사와 붙여넣기", PixelSelectionClipboard);
            await WithWindow("영역 클립보드/실패와 수명", PixelClipboardLifetime);
            await WithWindow("빈 캔버스·붙여넣기/생성과 기존 편집 보존", BlankCanvasCreation);
            await WithWindow("빈 캔버스·붙여넣기/파일 묶음", ClipboardImageFiles);
            await WithWindow("빈 캔버스·붙여넣기/편집 후 이미지 추가", EditedBlankCanvasPaste);
            foreach (var zoom in new[] { .1d, .25d, 1d, 2d })
                await WithWindow($"이미지 정렬 스냅/{zoom}", (window, session) => ImageAlignmentDrag(window, session, zoom));
            await WithWindow("목록 이미지 합성", CaptureListImageDrop);
            await WithWindow("캡처 묶음/복수 선택과 삭제", HistoryMultiSelection);
            await WithWindow("캡처 묶음/Windows 파일 전달", HistoryTransferPackage);
            await WithWindow("캡처 묶음/내부 드롭 연결", HistoryNativeDropBridge);
            foreach (var zoom in new[] { .1d, .25d, 1d, 2d })
                await WithWindow($"이미지 이동 최적화/{zoom}", (window, session) => OptimizedImageMove(window, session, zoom));
            await WithWindow("이미지 이동 취소·자원 수명", ImageMoveLifetime);
            await WithWindow("이동 중 기록 교체 수명", ImageMoveRecordLifetime);
            await WithWindow("그리기 부분 표시·출력·취소", DrawingPreviewLifetime);
            await WithWindow("직선 픽셀 확정/연속 입력과 이력", RasterizedLineDrawing);
            foreach (var tool in new[] { "Rectangle", "Text" })
                foreach (var zoom in new[] { 0.1d, 0.25d, 1d, 2d })
                    await WithWindow($"선택 판정/{tool}/{zoom}", (window, session) => SelectionTargets(window, session, tool, zoom));
            await WithWindow("캔버스 확장", async (window, session) =>
            {
                foreach (var axis in new[] { "left", "right", "top", "bottom", "top-left", "top-right", "bottom-left", "bottom-right" })
                    foreach (var zoom in new[] { 0.1d, 0.25d, 2d })
                    {
                        Program.Case = $"캔버스 확장/{axis}/{zoom}";
                        await Step(window, session, "원본 초기화", session.Reset);
                        await CanvasResize(window, session, axis, zoom);
                    }
            });
        }
        catch (Exception exception) { Program.Failure(exception); }
        finally
        {
            Program.Save(true);
            lifetime.Close();
            Exit();
        }
    }

    // 각 시나리오를 숨김 창에서 격리하고 요청 시 실패를 기록한 채 다음 검사도 수행합니다.
    private static async Task WithWindow(string name, Func<ImageEditorWindow, ShareXEditorSession, Task> test)
    {
        if (!name.StartsWith(Program.CasePrefix, StringComparison.Ordinal)) return;
        Program.Case = name;
        Program.Stage = "창 생성";
        ImageEditorWindow? window = null;
        try
        {
            AppServices.History.Clear();
            var item = ScreenshotHistoryItem.Create("회귀검사 합성 표본", CreatePng(), false, DateTimeOffset.Now);
            AppServices.History.Add(item);
            window = (ImageEditorWindow)Activator.CreateInstance(typeof(ImageEditorWindow), BindingFlags.NonPublic | BindingFlags.Instance, null, [item], null)!;
            window.AppWindow.Hide();
            await ((Task)Field(window, "_sourceImageLoadTask")!).WaitAsync(StageTimeout);
            var session = Field(window, "_session") as ShareXEditorSession ?? throw new InvalidOperationException("제품 이미지 로드가 실패했습니다.");
            await Step(window, session, "로드 완료", () => Check(session.Width == 320 && session.Height == 240, "원본 크기 불일치"));
            await test(window, session);
        }
        catch (Exception exception) when (Program.ContinueOnFailure) { Program.Failure(exception); }
        finally
        {
            if (window is not null && !(bool)Field(window, "_isClosed")!) window.Close();
            await Queue(() => { });
            AppServices.History.Clear();
        }
    }

    // 실제 드래그 경로에서 배율별 삽입·자동 확장·축소와 단일 이력 및 기록 전환 방지를 확인합니다.
    // 목록 드롭의 배율별 스냅·합성·자동 축소와 원본 보존을 검증합니다.
    private static async Task CaptureListImageDrop(ImageEditorWindow window, ShareXEditorSession session)
    {
        var original = session.RenderPng();
        var target = Field(window, "_sourceItem");
        var source = ScreenshotHistoryItem.Create("드래그 원본", CreatePng(), false, DateTimeOffset.Now);
        await Step(window, session, "드래그 기록 준비", () => AppServices.History.Add(source));
        foreach (var zoom in new[] { 0.1d, 0.25d, 1d, 2d })
        {
            await Step(window, session, $"{zoom}배 드래그 시작", () =>
            {
                session.Reset();
                Invoke(window, "SelectEditorUiTool", "Select");
                Invoke(window, "ApplyImageSurfaceZoom", zoom);
                Check((bool)Invoke(window, "BeginImageDrop", source, new SKPoint(0, 0))!, "목록 이미지 드래그를 시작하지 못했습니다.");
            });
            await CenterDropTestPoint(window, new SKPoint(-20, -15));
            await Step(window, session, $"{zoom}배 바깥 배치 미리보기", () =>
            {
                var surface = (FrameworkElement)Field(window, "ImageSurface")!;
                var viewer = (ScrollViewer)Field(window, "EditorScrollViewer")!;
                viewer.UpdateLayout();
                var point = surface.TransformToVisual(viewer).TransformPoint(new Point(-20 * zoom, -15 * zoom));
                Check(point.X >= 0 && point.Y >= 0 && point.X < viewer.ActualWidth && point.Y < viewer.ActualHeight,
                    "목록 드롭 검사 좌표가 실제 뷰포트 밖입니다.");
                Invoke(window, "UpdateImageDrop", point);
                Check(ReferenceEquals(target, Field(window, "_sourceItem")), "드래그 중 편집 대상이 전환됐습니다.");
                Check(!session.CanUndo && session.Width == 320 && session.Height == 240, "미리보기가 캔버스나 이력을 변경했습니다.");
                Invoke(window, "CompleteImageDrop");
            });
            await Step(window, session, $"{zoom}배 합성 결과", () =>
            {
                Check(session.Width == (zoom <= .25 ? 320 : 340) && session.Height == (zoom <= .25 ? 240 : 255), "스냅을 반영한 좌상단 드롭의 합집합 크기가 다릅니다.");
                Check(session.Core.Annotations.Count == 1 && session.Core.SelectedAnnotation is not null, "삽입 이미지가 선택 객체로 남지 않았습니다.");
                Check(Math.Abs((double)Field(window, "_imageZoom")! - zoom) < 0.0001, "합성 후 배율이 변경됐습니다.");
                session.Undo();
                CheckPixels(original, session.RenderPng());
                Check(!session.CanUndo && session.Core.Annotations.Count == 0, "한 번의 취소로 삽입과 확장이 복원되지 않았습니다.");
                session.Redo();
                Check(session.Width == (zoom <= .25 ? 320 : 340) && session.Height == (zoom <= .25 ? 240 : 255) && session.Core.Annotations.Count == 1, "합성 다시 실행이 다릅니다.");
                session.Reset();
                Check((bool)Invoke(window, "BeginImageDrop", source, new SKPoint(0, 0))!, "취소 검사 드래그 시작 실패");
                Invoke(window, "CancelImageDrop");
                CheckPixels(original, session.RenderPng());
                Check(!session.CanUndo, "취소가 이력을 추가했습니다.");
            });
        }
        await Step(window, session, "편집 버전 변경 시 드롭 취소", () =>
        {
            Check((bool)Invoke(window, "BeginImageDrop", source, new SKPoint(0, 0))!, "버전 검사 드래그 시작 실패");
            var viewer = (ScrollViewer)Field(window, "EditorScrollViewer")!;
            Invoke(window, "UpdateImageDrop", new Point(viewer.ActualWidth / 2, viewer.ActualHeight / 2));
            session.SetOption("color", "#123456");
            Invoke(window, "CompleteImageDrop");
            CheckPixels(original, session.RenderPng());
            Check(session.Core.Annotations.Count == 0 && !session.CanUndo, "오래된 드롭이 적용됐습니다.");
        });
        await Step(window, session, "삽입 이미지 이동 준비", () =>
        {
            session.InsertImage(source.PngBytes, new SKPoint(0, 0));
            Invoke(window, "ApplyImageSurfaceZoom", 0.25d);
            var id = session.Core.SelectedAnnotation!.Id;
            Check((bool)Invoke(window, "BeginImageMove", id, new SKPoint(0, 0))!, "이미지 이동 시작 실패");
        });
        await CenterDropTestPoint(window, new SKPoint(-40, -20));
        await Step(window, session, "기존 이미지 바깥 이동", () =>
        {
            var surface = (FrameworkElement)Field(window, "ImageSurface")!;
            var viewer = (ScrollViewer)Field(window, "EditorScrollViewer")!;
            viewer.UpdateLayout();
            var point = surface.TransformToVisual(viewer).TransformPoint(new Point(-10, -5));
            Check(point.X >= 0 && point.Y >= 0 && point.X < viewer.ActualWidth && point.Y < viewer.ActualHeight,
                "이미지 이동 검사 좌표가 실제 뷰포트 밖입니다.");
            Invoke(window, "UpdateImageDrop", point);
            Invoke(window, "CompleteImageDrop");
            Check(session.Width == 360 && session.Height == 240 && session.Core.Annotations.Count == 1, "스냅 후 이동 확장이 다르거나 이미지가 복제됐습니다.");
            session.Undo();
            Check(session.Width == 320 && session.Height == 240 && session.Core.Annotations.Count == 1, "이동 한 번의 취소가 다릅니다.");
        });
        await Step(window, session, "확장 사진 안쪽 이동 준비", () =>
        {
            session.Redo();
            Check(session.Width == 360 && session.Height == 240, "축소 전 확장 상태가 다릅니다.");
            Check((bool)Invoke(window, "BeginImageMove", session.Core.SelectedAnnotation!.Id, new SKPoint(0, 0))!, "축소 드래그 시작 실패");
        });
        await CenterDropTestPoint(window, new SKPoint(40, 20));
        await Step(window, session, "사진 바운드 축소 미리보기와 확정", () =>
        {
            var surface = (FrameworkElement)Field(window, "ImageSurface")!;
            var viewer = (ScrollViewer)Field(window, "EditorScrollViewer")!;
            var point = surface.TransformToVisual(viewer).TransformPoint(new Point(10, 5));
            Invoke(window, "UpdateImageDrop", point);
            var outline = (Border)Field(window, "_dropOutline")!;
            Check(Math.Abs(outline.Width - 80) < .01 && Math.Abs(outline.Height - 60) < .01,
                "축소 예정 가이드가 현재 사진 바운드와 다릅니다.");
            Check(session.Width == 360 && session.Height == 240, "축소 미리보기가 실제 캔버스를 변경했습니다.");
            Invoke(window, "CompleteImageDrop");
            Check(session.Width == 320 && session.Height == 240, "안쪽 이동 후 자동 여백이 제거되지 않았습니다.");
            Check(Math.Abs((double)Field(window, "_imageZoom")! - .25) < .0001, "자동 축소가 표시 배율을 변경했습니다.");
            var fitted = session.RenderPng();
            session.Undo();
            Check(session.Width == 360 && session.Height == 240, "축소 취소가 이전 캔버스를 복원하지 못했습니다.");
            session.Redo();
            CheckPixels(fitted, session.RenderPng());
        });
        await Step(window, session, "현재 목록 항목 재클릭", () =>
        {
            var list = (ListView)Field(window, "RecentCaptureListView")!;
            Invoke(window, "SelectCaptureClick", list.SelectedItem!);
            Check(ReferenceEquals(session, Field(window, "_session")), "현재 항목을 클릭해 편집 세션이 초기화됐습니다.");
        });
        await Step(window, session, "삭제된 목록 항목 클릭 무시", () =>
        {
            var list = (ListView)Field(window, "RecentCaptureListView")!;
            var stale = list.Items.Cast<object>().First(entry => ((ScreenshotHistoryItem)entry.GetType().GetProperty("Item")!.GetValue(entry)!).Id == source.Id);
            AppServices.History.RemoveMany([source]);
            Invoke(window, "SelectCaptureClick", stale);
            Check(ReferenceEquals(session, Field(window, "_session")), "삭제된 목록 항목이 편집 대상을 바꿨습니다.");
            AppServices.History.Add(source);
        });
        await Queue(() =>
        {
            Program.Stage = "빈 편집창 드롭";
            Invoke(window, "ClearCurrentSourceItem");
            Check((bool)Invoke(window, "BeginImageDrop", source, new SKPoint(0, 0))!, "빈 편집창에서 드래그를 시작하지 못했습니다.");
            var viewer = (ScrollViewer)Field(window, "EditorScrollViewer")!;
            viewer.UpdateLayout();
            Invoke(window, "UpdateImageDrop", new Point(viewer.ActualWidth / 2, viewer.ActualHeight / 2));
            Invoke(window, "CompleteImageDrop");
        });
        await ((Task)Field(window, "_sourceImageLoadTask")!).WaitAsync(StageTimeout);
        var newSession = (ShareXEditorSession)Field(window, "_session")!;
        await Step(window, newSession, "빈 편집창 원본 생성", () =>
        {
            Check(newSession.Width == 320 && newSession.Height == 240, "빈 편집창 원본 치수가 다릅니다.");
            CheckPixels(source.PngBytes, newSession.RenderPng());
        });
    }

    // 검사할 원본 좌표를 실제 뷰포트 중앙에 놓고 스크롤 반영 뒤 다음 입력을 진행합니다.
    private static async Task CenterDropTestPoint(ImageEditorWindow window, SKPoint imagePoint)
    {
        await Queue(() =>
        {
            var viewer = (ScrollViewer)Field(window, "EditorScrollViewer")!;
            var surface = (FrameworkElement)Field(window, "ImageSurface")!;
            viewer.UpdateLayout();
            Check(viewer.ActualWidth > 0 && viewer.ActualHeight > 0, "드롭 검사 뷰포트 레이아웃이 준비되지 않았습니다.");
            var zoom = (double)Field(window, "_imageZoom")!;
            var point = surface.TransformToVisual(viewer).TransformPoint(new Point(imagePoint.X * zoom, imagePoint.Y * zoom));
            viewer.ChangeView(viewer.HorizontalOffset + point.X - viewer.ActualWidth / 2,
                viewer.VerticalOffset + point.Y - viewer.ActualHeight / 2, null, true);
        });
        await Queue(() => ((ScrollViewer)Field(window, "EditorScrollViewer")!).UpdateLayout());
    }

    // 픽셀 영역 도구와 기존 주석·효과 도구의 실제 화면 진입 경로를 순회합니다.
    private static async Task Basic(ImageEditorWindow window, ShareXEditorSession session, string id)
    {
        await Step(window, session, "도구 선택", () => Invoke(window, "SelectEditorUiTool", id));
        if (id is "MarqueeSelection" or "LassoSelection")
            await Step(window, session, "픽셀 영역 선택", () =>
            {
                Invoke(window, "TryBeginPixelPointer", new SKPoint(30,30));
                Invoke(window, "UpdatePixelPointer", new SKPoint(160,30));
                Invoke(window, "CompletePixelPointer", new SKPoint(160,110));
                Check(Field(window, "_pixelSelection") is not null, "픽셀 영역 선택이 생성되지 않았습니다.");
            });
        else if (id == "BucketFill")
        {
            await (Task<bool>)Invoke(window,"ApplyBucketFillAsync",new SKPoint(30,30))!;
            await Step(window,session,"클릭 채우기",()=>Check(session.HasChanges,"채우기가 적용되지 않았습니다."));
        }
        else if (id == "Image")
            await Step(window, session, "합성 이미지 직접 삽입", () => session.InsertImage(CreatePng()));
        else if (Transforms.Contains(id) || ImageEditorUiCatalog.IsEffectTool(id))
            await Command(window, session, id);
        else if (id != "Select")
        {
            if (id is "Text" or "SpeechBalloon") session.SetOption(id + ".text", "회귀 검사 표본");
            await Drag(window, session, new SKPoint(30, 30), new SKPoint(160, 110));
            if (id is "Crop" or "CutOut") await Command(window, session, id);
            else Check(session.Core.Annotations.Count > 0, "표본 주석이 생성되지 않았습니다.");
        }
    }

    // 손잡이의 화면 크기와 실제 축소 배율 적중 및 텍스트 새 입력 분기를 검증합니다.
    private static async Task SelectionTargets(ImageEditorWindow window, ShareXEditorSession session, string tool, double zoom)
    {
        await Step(window, session, "선택 주석 생성", () =>
        {
            Invoke(window, "SelectEditorUiTool", tool);
            if (tool == "Text") session.SetOption("Text.text", "선택 검사");
            session.PointerPressed(new SKPoint(20, 20));
            session.PointerMoved(new SKPoint(200, 150));
            session.PointerReleased(new SKPoint(200, 150));
        });
        await Step(window, session, "배율과 손잡이 판정", () =>
        {
            Invoke(window, "ApplyImageSurfaceZoom", zoom);
            Invoke(window, "DrawSelectionHandles");
            var canvas = (Canvas)Field(window, "SelectionHandlesCanvas")!;
            var handles = canvas.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().ToArray();
            Check(handles.Length > 0 && handles.All(handle => handle.Width == 10 && handle.Height == 10), "손잡이가 축소 배율에 따라 작아졌습니다.");
            var bounds = session.Core.SelectedAnnotation!.GetBounds();
            var point = new SKPoint(bounds.Right + (float)(5 / zoom), bounds.Bottom);
            Check(session.CanInteractWithSelection(point), "손잡이 주변 5 화면 단위가 선택되지 않습니다.");
            if (tool == "Text")
            {
                Check(!(bool)Invoke(window, "ShouldBeginInlineTextEdit", point)!, "텍스트 손잡이에서 새 입력이 시작됩니다.");
                Check((bool)Invoke(window, "ShouldBeginInlineTextEdit", new SKPoint(-1000, -1000))!, "빈 공간에서 새 텍스트를 입력할 수 없습니다.");
            }
            var original = session.RenderPng();
            session.PointerPressed(point);
            session.PointerMoved(new SKPoint(point.X + 10, point.Y + 10));
            session.PointerReleased(new SKPoint(point.X + 10, point.Y + 10));
            Check(session.Core.Annotations.Count == 1, "크기 조절이 새 주석을 만들었습니다.");
            Check(session.Core.SelectedAnnotation!.GetBounds() != bounds, "손잡이 드래그로 크기가 바뀌지 않았습니다.");
            session.Undo();
            CheckPixels(original, session.RenderPng());
        });
    }

    // 여덟 방향의 축소·확대 확장과 작은 가이드, 원본 이동 보존 및 숫자 입력을 확인합니다.
    private static async Task CanvasResize(ImageEditorWindow window, ShareXEditorSession session, string axis, double zoom)
    {
        var original = session.RenderPng();
        var left = axis.Contains("left") ? (int)Math.Round(40 / zoom) : 0;
        var top = axis.Contains("top") ? (int)Math.Round(60 / zoom) : 0;
        var expectedWidth = 320 + (axis.Contains("left") || axis.Contains("right") ? (int)Math.Round(40 / zoom) : 0);
        var expectedHeight = 240 + (axis.Contains("top") || axis.Contains("bottom") ? (int)Math.Round(60 / zoom) : 0);
        await Step(window, session, "확장 경계 미리보기", () =>
        {
            Invoke(window, "SelectEditorUiTool", "CanvasSize");
            Invoke(window, "ApplyImageSurfaceZoom", zoom);
            Check(((FrameworkElement)Field(window, "CanvasResizeLayer")!).Visibility == Visibility.Visible, "캔버스 손잡이가 표시되지 않았습니다.");
            Invoke(window, "BeginCanvasResize", axis, 100d, 100d);
            Invoke(window, "UpdateCanvasResize", axis.Contains("left") ? 60d : 140d, axis.Contains("top") ? 40d : 160d);
            var preview = (FrameworkElement)Field(window, "CanvasResizePreview")!;
            Check(Math.Abs(Canvas.GetLeft(preview) + left * zoom) < 0.01 && Math.Abs(Canvas.GetTop(preview) + top * zoom) < 0.01, "왼쪽·위쪽 가이드 위치가 다릅니다.");
            var layer = (Grid)Field(window, "CanvasResizeLayer")!;
            var handles = layer.Children.OfType<Border>().ToArray();
            Check(handles.Length == 8 && handles.All(handle => handle.Child is Border visual && visual.Width == 8 && visual.Height == 8), "여덟 방향의 작은 손잡이가 아닙니다.");
            Check(Math.Abs(preview.Width - expectedWidth * zoom) < 0.01 && Math.Abs(preview.Height - expectedHeight * zoom) < 0.01, "축소 배율의 미리보기 경계가 드래그 거리와 다릅니다.");
            Check(session.Width == 320 && session.Height == 240 && !session.CanUndo, "드래그 중 원본이나 이력이 변경되었습니다.");
            Invoke(window, "CompleteCanvasResize");
        });
        await Step(window, session, "확장 적용과 픽셀 보존", () =>
        {
            Check(session.Width == expectedWidth && session.Height == expectedHeight, "배율별 확장 치수가 다릅니다.");
            Check(Math.Abs((double)Field(window, "_imageZoom")! - zoom) < 0.000001, "확장 후 이미지 표시 배율이 바뀌었습니다.");
            using var before = SKBitmap.Decode(original);
            using var after = SKBitmap.Decode(session.RenderPng());
            for (var y = 0; y < before.Height; y++)
                for (var x = 0; x < before.Width; x++) Check(before.GetPixel(x, y) == after.GetPixel(x + left, y + top), "확장이 기존 이미지 픽셀을 변경했습니다.");
            session.Undo();
            CheckPixels(original, session.RenderPng());
            Check(!session.CanUndo, "드래그가 여러 단계 이력을 생성했습니다.");
        });
        await Step(window, session, "취소와 픽셀값 입력", () =>
        {
            Invoke(window, "BeginCanvasResize", axis, 100d, 100d);
            Invoke(window, "UpdateCanvasResize", 500d, 500d);
            Invoke(window, "CancelCanvasResize");
            CheckPixels(original, session.RenderPng());
            var root = (DependencyObject)Field(window, "ToolPropertiesRow")!;
            foreach (var input in Descendants(root).OfType<NumberBox>())
            {
                var name = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(input);
                if (name == "너비 (px)") input.Value = 350;
                if (name == "높이 (px)") input.Value = 280;
            }
            InvokeButton(Descendants(root).OfType<Button>().Single(button => Equals(button.Content, "크기 적용")));
            Check(session.Width == 350 && session.Height == 280, "픽셀값 입력 적용이 실패했습니다.");
        });
    }

    // 여러 줄 확정·선택 전환의 배율 유지와 글자 맞춤, 다음 입력 초기화를 확인합니다.
    private static async Task InlineText(ImageEditorWindow window, ShareXEditorSession session)
    {
        await Step(window, session, "여러 줄 직접 입력 확정", () =>
        {
            Invoke(window, "SelectEditorUiTool", "Text");
            Invoke(window, "ApplyImageSurfaceZoom", 0.75);
            var options = (DependencyObject)Field(window, "ToolPropertiesRow")!;
            Check(!Descendants(options).OfType<TextBox>().Any(box => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(box) == "내용"), "내용 파라미터가 남아 있습니다.");
            Invoke(window, "BeginInlineTextEdit", new SKPoint(30, 30), null!);
            var input = (TextBox)Field(window, "InlineTextEditor")!;
            Check(input.Text == "" && input.AcceptsReturn, "빈 여러 줄 입력기가 아닙니다.");
            input.Text = "첫째 줄\r\n둘째 줄";
            Invoke(window, "CompleteInlineTextEdit");
            var annotation = (ShareX.ImageEditor.Core.Annotations.TextAnnotation)session.Core.Annotations.Single();
            Check(annotation.Text.Replace("\r\n", "\n").Replace('\r', '\n') == "첫째 줄\n둘째 줄", $"줄바꿈이 주석에 반영되지 않았습니다: {JsonSerializer.Serialize(annotation.Text)}");
            Check(input.Text == "" && input.Visibility == Visibility.Collapsed, "확정 후 입력기가 초기화되지 않았습니다.");
            Check(session.Core.SelectedAnnotation is null && ((Canvas)Field(window, "SelectionHandlesCanvas")!).Children.Count == 0, "텍스트 확정 후 선택 손잡이가 남았습니다.");
        });
        await Step(window, session, "확정 후 배율 유지", () =>
        {
            ((FrameworkElement)Field(window, "ImagePreviewLayout")!).UpdateLayout();
            Check(Math.Abs((double)Field(window, "_imageZoom")! - 0.75) < 0.0001, "텍스트 확정 후 배율이 변경됐습니다.");
            Invoke(window, "SelectEditorUiTool", "Select");
        });
        await Step(window, session, "선택 전환 후 배율 유지", () =>
        {
            ((FrameworkElement)Field(window, "ImagePreviewLayout")!).UpdateLayout();
            Check(Math.Abs((double)Field(window, "_imageZoom")! - 0.75) < 0.0001, "선택 도구 전환 후 배율이 변경됐습니다.");
            Invoke(window, "SelectEditorUiTool", "Text");
        });
        await Step(window, session, "다음 입력 초기화와 재편집", () =>
        {
            var annotation = session.Core.Annotations.Single();
            var input = (TextBox)Field(window, "InlineTextEditor")!;
            Invoke(window, "BeginInlineTextEdit", new SKPoint(50, 50), null!);
            Check(input.Text == "", "직전 내용이 다음 입력에 재사용됩니다.");
            Invoke(window, "CancelInlineTextEdit");
            Invoke(window, "BeginInlineTextEdit", new SKPoint(30, 30), annotation);
            Check(input.Text.Contains("둘째 줄"), "기존 주석의 내용을 불러오지 못했습니다.");
            Invoke(window, "CancelInlineTextEdit");
            Check(session.Core.Annotations.Count == 1, "빈 입력이나 취소가 주석을 추가했습니다.");
            session.Core.Select(annotation);
            var oldBounds = annotation.GetBounds();
            Invoke(window, "BeginInlineTextEdit", new SKPoint(30, 30), annotation);
            input.Text = "가";
            Invoke(window, "CompleteInlineTextEdit");
            var bounds = session.Core.Annotations.Single().GetBounds();
            Check(bounds.Width < oldBounds.Width && bounds.Height < oldBounds.Height, "짧게 재편집한 글자에 맞춰 영역이 줄어들지 않았습니다.");
            Check(session.Core.SelectedAnnotation is null, "재편집 확정 후 선택이 남았습니다.");
        });
    }

    // 물리 포인터를 보내지 않고 드래그 연결 후 직접 입력·값 전달·비활성화 정리를 확인합니다.
    private static async Task NumberInput(ImageEditorWindow window, ShareXEditorSession session, bool effectOption)
    {
        NumberBox? input = null;
        object? dragState = null;
        string key = "Highlight.opacity";
        await Step(window, session, "숫자 옵션 생성", () =>
        {
            Invoke(window, "SelectEditorUiTool", effectOption ? "Effects" : "Highlight");
            if (effectOption)
            {
                var effect = ShareXEffectCatalog.All.First(item => item.Parameters.OfType<NumericEffectParameter>().Any());
                key = effect.Parameters.OfType<NumericEffectParameter>().First().Key;
                Invoke(window, "ConfigureEffect", effect);
            }
            var root = (DependencyObject)Field(window, effectOption ? "EffectPropertiesPanel" : "ToolPropertiesRow")!;
            input = Descendants(root).OfType<NumberBox>().First(box => effectOption || Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(box) == "불투명도 (%)");
            input.ApplyTemplate();
            Check(input.SpinButtonPlacementMode == NumberBoxSpinButtonPlacementMode.Hidden, "숫자 입력의 증감 버튼이 숨겨지지 않았습니다.");
        });
        await Step(window, session, "직접 입력과 드래그 값 전달", () =>
        {
            var control = input!;
            Check(control.IsEnabled, "숫자 입력기가 조절 시작 전부터 비활성 상태입니다.");
            var behaviorType = typeof(ImageEditorWindow).Assembly.GetType("EzShot.App.Views.NumberBoxDragBehavior", true)!;
            var table = behaviorType.GetField("Behaviors", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            var lookup = new object?[] { control, null };
            Check((bool)table.GetType().GetMethod("TryGetValue")!.Invoke(table, lookup)!, "숫자 입력칸의 드래그 연결이 없습니다.");
            var behavior = lookup[1]!;
            var state = Field(behavior, "_state")!;
            dragState = state;
            var typed = Math.Clamp(control.Value + control.SmallChange, control.Minimum, control.Maximum);
            control.Text = ((Windows.Globalization.NumberFormatting.INumberFormatter2)control.NumberFormatter).FormatDouble(typed);
            Check(Math.Abs(control.Value - typed) < 0.000001,
                $"드래그 연결 후 직접 숫자 입력이 반영되지 않았습니다. 키={key}, 기대={typed}, 실제={control.Value}, 텍스트={control.Text}, 로드={control.IsLoaded}, 크기={control.ActualWidth}×{control.ActualHeight}, 내부 입력기={Descendants(control).OfType<TextBox>().Count()}");
            Check((bool)Invoke(state, "Begin", control.Value, control.Minimum, control.Maximum, control.SmallChange, 0d, 0d)!, "숫자 드래그 상태를 시작할 수 없습니다.");
            var move = new object[] { 12d, 0d, 0d };
            Check((bool)state.GetType().GetMethod("TryMove", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(state, move)!, "숫자 드래그 계산 실패");
            control.Value = (double)move[2];
            var actual = effectOption
                ? ((System.Collections.IDictionary)Field(window, "_effectValues")!)[key]
                : session.GetOption(key);
            Check(actual is double value && Math.Abs(value - control.Value) < 0.000001, "변경 숫자가 실제 옵션에 전달되지 않았습니다.");
            control.IsEnabled = false;
        });
        await Step(window, session, "비활성화 이벤트 완료 후 상태 정리", () =>
        {
            Check(!input!.IsEnabled, "숫자 입력기의 비활성화가 적용되지 않았습니다.");
            Check(!(bool)dragState!.GetType().GetProperty("IsDragging", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dragState)!, "비활성화 이벤트 후 드래그 상태가 남았습니다.");
            input.IsEnabled = true;
        });
        await Step(window, session, "도구 전환과 일반 입력 복원", () =>
        {
            Invoke(window, "SelectEditorUiTool", "Arrow");
            Check(((FrameworkElement)Field(window, "ToolPropertiesPanel")!).Visibility == Visibility.Visible, "도구 전환 후 일반 속성이 복원되지 않았습니다.");
        });
    }

    // 공통 숫자 입력과 기본 글꼴·일반 굵기가 새 주석에 반영되는지 확인합니다.
    private static async Task CommonNumberInput(ImageEditorWindow window, ShareXEditorSession session, bool font)
    {
        await Step(window, session, "공통 숫자 변경", () =>
        {
            Invoke(window, "SelectEditorUiTool", font ? "Text" : "Pen");
            var input = (NumberBox)Field(window, font ? "TextSizeNumberBox" : "ThicknessNumberBox")!;
            Check(input.SpinButtonPlacementMode == NumberBoxSpinButtonPlacementMode.Hidden, "공통 숫자의 증감 버튼이 숨겨지지 않았습니다.");
            input.Value = font ? 37d : 7d;
            Check(Equals(session.GetOption(font ? "fontSize" : "thickness"), input.Value), "공통 숫자가 엔진에 전달되지 않았습니다.");
            if (font) session.SetOption("Text.text", "글자 크기 검사");
        });
        await Drag(window, session, new SKPoint(30, 30), new SKPoint(160, 110));
        await Step(window, session, "생성 주석에 수치 반영", () =>
        {
            var annotation = session.Core.Annotations.Single();
            if (font) Check(annotation is ShareX.ImageEditor.Core.Annotations.TextAnnotation text && text.FontSize == 37 && text.FontFamily == "Noto Sans KR" && !text.IsBold && text.StrokeWidth == 0, "주석 글자 크기 또는 기본 글꼴·굵기가 다릅니다.");
            else Check(annotation.StrokeWidth == 7, "주석 선 굵기가 입력값과 다릅니다.");
        });
    }

    // 현재 제품 컨트롤의 시각 자식을 순회하여 실제로 생성된 숫자 입력기를 찾습니다.
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    // 소수 픽셀 입력의 각 렌더 단계와 취소·완료·유효 크기 성장을 검사합니다.
    private static async Task Fine(ImageEditorWindow window, ShareXEditorSession session, string id, string mode)
    {
        await Step(window, session, "도구 선택", () => Invoke(window, "SelectEditorUiTool", id));
        await Step(window, session, "누름", () => session.PointerPressed(new SKPoint(30, 30)));
        await Step(window, session, "0.2 픽셀 이동", () => session.PointerMoved(new SKPoint(30.2f, 30.2f)));
        if (mode == "취소")
            await Step(window, session, "취소", session.CancelInteraction);
        else
        {
            var end = mode == "성장" ? new SKPoint(40, 40) : new SKPoint(30.2f, 30.2f);
            if (mode == "성장") await Step(window, session, "1 픽셀 이상 성장", () => session.PointerMoved(end));
            await Step(window, session, "놓기", () => session.PointerReleased(end));
        }
        await Step(window, session, "이력 확인", () =>
        {
            Check(session.Core.Annotations.Count == (mode == "성장" ? 1 : 0), "미세 영역 주석 확정 정책 불일치");
            Check(session.CanUndo == (mode == "성장"), "미세 영역 이력 정책 불일치");
        });
    }

    // 선택 안내의 좌표·유지·출력 제외와 취소 및 실제 적용 버튼의 이력을 검증합니다.
    private static async Task Selection(ImageEditorWindow window, ShareXEditorSession session, string id, bool vertical, double scale)
    {
        await Step(window, session, "선택 도구와 방향", () =>
        {
            Invoke(window, "SelectEditorUiTool", id);
            if (id == "CutOut") session.SetOption("CutOut.direction", vertical ? "세로 구간" : "가로 구간");
        });
        var expected = id == "Crop" ? new SKRect(30, 40, 160, 110)
            : vertical ? new SKRect(30, 0, 160, 240) : new SKRect(0, 40, 320, 110);
        var original = session.RenderPng();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0)
                await Step(window, session, "취소 후 도구 재선택", () =>
                {
                    Invoke(window, "SelectEditorUiTool", id);
                    if (id == "CutOut") session.SetOption("CutOut.direction", vertical ? "세로 구간" : "가로 구간");
                });
            await Step(window, session, "선택 누름", () => session.PointerPressed(new SKPoint(30, 40)));
            await Step(window, session, "선택 드래그", () => session.PointerMoved(new SKPoint(160, 110)));
            await Step(window, session, "드래그 안내 검증", () => CheckSelection(window, session, expected, scale, original));
            await Step(window, session, "선택 놓기", () => session.PointerReleased(new SKPoint(160, 110)));
            await Step(window, session, "놓은 뒤 안내 유지", () => CheckSelection(window, session, expected, scale, original));
            if (attempt == 0)
                await Step(window, session, "선택 취소", () =>
                {
                    Invoke(window, "CropCancelButton_Click", window, new RoutedEventArgs());
                    Check(session.PreviewSelectionRegion is null && !session.CanUndo, "취소 후 영역 또는 이력이 남았습니다.");
                });
        }
        await Command(window, session, id);
        var applied = session.RenderPng();
        await Step(window, session, "변형 크기", () =>
        {
            var width = id == "Crop" ? 130 : vertical ? 190 : 320;
            var height = id == "Crop" ? 70 : vertical ? 240 : 170;
            Check(session.Width == width && session.Height == height, "영역 적용 결과 크기 불일치");
            Check(session.PreviewSelectionRegion is null, "적용 후 선택 안내가 남았습니다.");
        });
        await Step(window, session, "실행 취소", () => InvokeButton((Button)Field(window, "UndoButton")!));
        await Step(window, session, "원본 복원", () => CheckPixels(original, session.RenderPng()));
        await Step(window, session, "다시 실행", () => InvokeButton((Button)Field(window, "RedoButton")!));
        await Step(window, session, "적용 복원", () => CheckPixels(applied, session.RenderPng()));
    }

    // 유효 강조 주석 뒤 다섯 변형을 연속 적용하고 각 변형 전후 픽셀의 이력 복원을 확인합니다.
    private static async Task Continuous(ImageEditorWindow window, ShareXEditorSession session)
    {
        await Basic(window, session, "Highlight");
        foreach (var id in Transforms)
        {
            var before = session.RenderPng();
            await Step(window, session, id + " 선택", () => Invoke(window, "SelectEditorUiTool", id));
            await Command(window, session, id);
            var after = session.RenderPng();
            await Step(window, session, id + " 실행 취소", () => InvokeButton((Button)Field(window, "UndoButton")!));
            await Step(window, session, id + " 이전 픽셀", () => CheckPixels(before, session.RenderPng()));
            await Step(window, session, id + " 다시 실행", () => InvokeButton((Button)Field(window, "RedoButton")!));
            await Step(window, session, id + " 이후 픽셀", () => CheckPixels(after, session.RenderPng()));
        }
    }

    // 실제 창의 기록 로드 경로로 원본을 교체하여 이전 드래그 및 선택 안내가 제거되는지 검사합니다.
    private static async Task ReplaceRecord(ImageEditorWindow window, ShareXEditorSession session, string id, bool release)
    {
        await Step(window, session, "교체 전 선택", () =>
        {
            Invoke(window, "SelectEditorUiTool", id);
            session.PointerPressed(new SKPoint(30, 40));
            session.PointerMoved(new SKPoint(160, 110));
            if (release) session.PointerReleased(new SKPoint(160, 110));
        });
        Check(session.PreviewSelectionRegion is not null, "교체 전 선택 영역이 없습니다.");
        Program.Stage = "실제 창 기록 교체";
        var replacement = ScreenshotHistoryItem.Create("교체용 합성 표본", CreatePng(), false, DateTimeOffset.Now);
        await Queue(() =>
        {
            AppServices.History.Add(replacement);
            Invoke(window, "SetSourceItem", replacement, false);
        });
        await ((Task)Field(window, "_sourceImageLoadTask")!).WaitAsync(StageTimeout);
        var next = Field(window, "_session") as ShareXEditorSession ?? throw new InvalidOperationException("교체한 기록의 세션 로드 실패");
        await Step(window, next, "교체 후 선택 제거", () =>
        {
            Check(!ReferenceEquals(session, next), "기록 교체 후 기존 세션이 남았습니다.");
            Check(next.PreviewSelectionRegion is null && !next.CanUndo, "기록 교체 후 이전 선택 또는 이력이 남았습니다.");
            Check(((Canvas)Field(window, "SelectionHandlesCanvas")!).Children.Count == 0, "기록 교체 후 이전 안내 사각형이 남았습니다.");
        });
    }

    // 실제 동적 버튼 또는 효과 적용 버튼을 호출하고 비동기 적용의 완료와 성공 상태를 확인합니다.
    private static async Task Command(ImageEditorWindow window, ShareXEditorSession session, string id)
    {
        var revision = session.Revision;
        await Step(window, session, id + " 명령", () =>
        {
            if (id is "Resize" or "CanvasSize")
            {
                Invoke(window, "SetEditorOption", id + ".width", 180d);
                Invoke(window, "SetEditorOption", id + ".height", 130d);
            }
            if (id == "Effects") Invoke(window, "ConfigureEffect", ShareXEffectCatalog.All.First());
            if (id == "Crop") InvokeButton((Button)Field(window, "CropApplyButton")!);
            else if (ImageEditorUiCatalog.IsEffectTool(id)) InvokeButton((Button)Field(window, "EffectApplyButton")!);
            else InvokeButton(((Panel)Field(window, "ToolPropertiesRow")!).Children.OfType<Button>().First());
        });
        var deadline = DateTime.UtcNow + StageTimeout;
        while ((bool)Field(window, "_isEffectApplying")!)
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("효과 적용 완료 제한시간 초과");
            await Task.Delay(15);
            await Queue(() => { });
        }
        await Step(window, session, id + " 명령 완료", () =>
        {
            var status = ((TextBlock)Field(window, "EditorStatusText")!).Text;
            Check(!status.Contains("못했습니다") && !status.Contains("없습니다"), "제품 명령 실패: " + status);
            Check(session.CanUndo && session.Revision > revision, "명령이 이력을 만들지 않았습니다.");
            if (ImageEditorUiCatalog.IsEffectTool(id))
                Check(((FrameworkElement)Field(window, "EditorEffectPanel")!).Visibility == Visibility.Collapsed, "효과 적용이 완료되지 않았습니다.");
        });
    }

    // 표본 포인터 입력마다 UI 큐 렌더가 끝난 뒤 다음 단계로 넘어갑니다.
    private static async Task Drag(ImageEditorWindow window, ShareXEditorSession session, SKPoint start, SKPoint end)
    {
        await Step(window, session, "누름", () => session.PointerPressed(start));
        await Step(window, session, "드래그", () => session.PointerMoved(end));
        await Step(window, session, "놓기", () => session.PointerReleased(end));
    }

    // 제품 렌더와 큐 완료 신호 및 PNG 디코딩을 확인한 단계만 성공으로 기록합니다.
    private static async Task Step(ImageEditorWindow window, ShareXEditorSession session, string stage, Action action)
    {
        Program.Stage = stage;
        await Queue(action);
        await Queue(() => Invoke(window, "RenderSession"));
        await Queue(() =>
        {
            using var decoded = SKBitmap.Decode(session.RenderPng());
            Check(decoded is not null && decoded.Width == session.Width && decoded.Height == session.Height, "PNG 출력 크기 불일치");
        });
        Program.Results.Add(new { @case = Program.Case, stage, pass = true, error = (string?)null,
            dimensions = new { width = session.Width, height = session.Height }, annotations = session.Core.Annotations.Count });
        Program.Save(false);
    }

    // 큐에서 발생한 예외를 호출자에게 전달하고 큐 거절과 완료 신호 누락을 실패로 처리합니다.
    private static async Task Queue(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.GetForCurrentThread().TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            try { action(); completion.SetResult(); }
            catch (Exception exception) { completion.SetException(exception); }
        })) throw new InvalidOperationException("UI 큐가 검사를 거절했습니다.");
        await completion.Task.WaitAsync(StageTimeout);
    }

    // 현재 자동 맞춤 배율과 명시적 요청 배율을 같은 UI 콜백에서 따로 검사하고 PNG의 안내 제외를 확인합니다.
    private static void CheckSelection(ImageEditorWindow window, ShareXEditorSession session, SKRect expected, double scale, byte[] original)
    {
        Check(session.PreviewSelectionRegion == expected, "미리보기 선택 영역 불일치");
        var currentScale = (double)Field(window, "_imageZoom")!;
        CheckSelectionOverlay(window, session, expected, currentScale, "현재 배율(자동 맞춤 반영)");
        Invoke(window, "ApplyImageSurfaceZoom", scale);
        Check(Math.Abs((double)Field(window, "_imageZoom")! - scale) < .001, "명시적 요청 배율 적용 불일치");
        CheckSelectionOverlay(window, session, expected, scale, "명시적 요청 배율");
        var mapped = (SKPoint)Invoke(window, "MapPointerToImagePoint", new Point(30 * scale, 40 * scale))!;
        Check(Math.Abs(mapped.X - 30) < .001 && Math.Abs(mapped.Y - 40) < .001, "명시적 요청 배율 좌표 변환 불일치");
        CheckPixels(original, session.RenderPng());
    }

    // 배율 갱신으로 다시 생성된 제품 사각형을 조회하여 해당 배율의 좌표와 크기를 수치로 기록합니다.
    private static void CheckSelectionOverlay(ImageEditorWindow window, ShareXEditorSession session, SKRect expected, double scale, string mode)
    {
        var canvas = (Canvas)Field(window, "SelectionHandlesCanvas")!;
        var rectangle = canvas.Children.OfType<Microsoft.UI.Xaml.Shapes.Rectangle>().FirstOrDefault();
        Check(rectangle is not null, "선택 안내 사각형이 없습니다.");
        Check(Math.Abs(Canvas.GetLeft(rectangle!) - expected.Left * scale) < .01 &&
            Math.Abs(Canvas.GetTop(rectangle!) - expected.Top * scale) < .01 &&
            Math.Abs(rectangle!.Width - expected.Width * scale) < .01 && Math.Abs(rectangle.Height - expected.Height * scale) < .01,
            $"{mode} 선택 안내 Canvas 위치 또는 크기 불일치: 기대 영역=({expected.Left}, {expected.Top}, {expected.Width}, {expected.Height}), " +
            $"실제 Canvas=({Canvas.GetLeft(rectangle!)}, {Canvas.GetTop(rectangle!)}, {rectangle!.Width}, {rectangle.Height}), " +
            $"실제 이미지 배율={Field(window, "_imageZoom")}, 요청 배율={scale}");
        Program.Results.Add(new { @case = Program.Case, stage = Program.Stage + " / " + mode, pass = true, error = (string?)null,
            dimensions = new { width = session.Width, height = session.Height }, scale,
            overlay = new { left = Canvas.GetLeft(rectangle!), top = Canvas.GetTop(rectangle!), width = rectangle!.Width, height = rectangle!.Height } });
    }

    // 인코더 메타데이터와 무관하게 PNG의 실제 크기와 픽셀을 비교합니다.
    private static void CheckPixels(byte[] expected, byte[] actual)
    {
        using var left = SKBitmap.Decode(expected);
        using var right = SKBitmap.Decode(actual);
        Check(left.Width == right.Width && left.Height == right.Height && left.GetPixelSpan().SequenceEqual(right.GetPixelSpan()), "PNG 픽셀 불일치");
    }

    // 숨김 제품 버튼의 실제 Click 경로를 자동화 피어로 호출합니다.
    private static void InvokeButton(Button button)
    {
        Check(button.IsEnabled, "제품 명령 버튼이 비활성 상태입니다.");
        var peer = new ButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    // 제품 공개 API 변경 없이 기존 내부 메서드에 접근합니다.
    private static object? Invoke(object target, string name, params object[] parameters) =>
        (target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance) ?? throw new MissingMethodException(name)).Invoke(target, parameters);

    // 검사에 필요한 제품 상태와 실제 XAML 컨트롤만 읽습니다.
    private static object? Field(object target, string name) =>
        (target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance) ?? throw new MissingFieldException(name)).GetValue(target);

    // 명시적 판정 실패를 검사 종료까지 전파합니다.
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    // 사용자 캡처와 무관한 투명 여백 및 반복 색상 패턴을 메모리에서 생성합니다.
    private static byte[] CreatePng()
    {
        using var bitmap = new SKBitmap(320, 240);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            using var paint = new SKPaint();
            for (var y = 12; y < 228; y += 8)
                for (var x = 12; x < 308; x += 8)
                {
                    paint.Color = new SKColor((byte)(x * 3 % 255), (byte)(y * 5 % 255), (byte)((x + y) % 255));
                    canvas.DrawRect(x, y, Math.Min(8, 308 - x), Math.Min(8, 228 - y), paint);
                }
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
