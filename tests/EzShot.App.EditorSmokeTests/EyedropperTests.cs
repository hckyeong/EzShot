using EzShot.App.Views;
using EzShot.Core.History;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ShareX.ImageEditor.Core.ImageEffects.Parameters;
using SkiaSharp;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

internal sealed partial class SmokeApplication
{
    // 배율·스크롤 좌표와 합성 결과를 비교하고 반투명 색상은 알파 역변환까지 확인합니다.
    private static async Task EyedropperPixels(ImageEditorWindow window, ShareXEditorSession session)
    {
        using var expected = SKBitmap.Decode(session.RenderPng());
        foreach (var zoom in new[] { 0.1d, 0.25d, 1d, 2d })
            await Step(window, session, $"{zoom}배 픽셀과 경계", () =>
            {
                Invoke(window, "ApplyImageSurfaceZoom", zoom);
                var surface = (FrameworkElement)Field(window, "ImageSurface")!;
                var viewer = (ScrollViewer)Field(window, "EditorScrollViewer")!;
                viewer.ChangeView(70d, 40d, null, true);
                viewer.UpdateLayout();
                var local = new Point(173.5 * zoom, 113.5 * zoom);
                var viewport = surface.TransformToVisual(viewer).TransformPoint(local);
                var mapped = viewer.TransformToVisual(surface).TransformPoint(viewport);
                AssertSample((Color)Invoke(window, "SampleDisplayedColor", mapped)!, expected.GetPixel(173, 113));
                foreach (var point in new[] { new Point(-1, 10), new Point(10, -1), new Point(320 * zoom, 0), new Point(0, 240 * zoom), new Point(double.NaN, 2) })
                    Check(Invoke(window, "SampleDisplayedColor", point) is null, "이미지 밖에서 색을 추출했습니다.");
            });
        await Step(window, session, "반투명·투명 픽셀", () =>
        {
            using var bitmap = new SKBitmap(new SKImageInfo(320, 240, SKColorType.Bgra8888, SKAlphaType.Premul));
            bitmap.Erase(SKColors.Transparent);
            bitmap.SetPixel(10, 20, new SKColor(128, 64, 32, 128));
            Invoke(window, "PresentBitmap", bitmap);
            var zoom = (double)Field(window, "_imageZoom")!;
            AssertSample((Color)Invoke(window, "SampleDisplayedColor", new Point(10.5 * zoom, 20.5 * zoom))!, new SKColor(128, 64, 32, 128), 1);
            AssertSample((Color)Invoke(window, "SampleDisplayedColor", new Point(0, 0))!, new SKColor(0, 0, 0, 0));
        });
        await Step(window, session, "확정 주석의 합성 색상", () =>
        {
            Invoke(window, "SelectEditorUiTool", "Rectangle");
            session.SetOption("color", "#FF123456");
            session.PointerPressed(new SKPoint(40, 40));
            session.PointerMoved(new SKPoint(140, 120));
            session.PointerReleased(new SKPoint(140, 120));
            Invoke(window, "RenderSession");
            using var composite = SKBitmap.Decode(session.RenderPng());
            var zoom = (double)Field(window, "_imageZoom")!;
            AssertSample((Color)Invoke(window, "SampleDisplayedColor", new Point(80.5 * zoom, 40.5 * zoom))!, composite.GetPixel(80, 40));
        });
    }

    // 실제 공통 버튼으로 추출한 색상이 선택 주석과 이력에 한 번만 적용되는지 확인합니다.
    private static async Task EyedropperTool(ImageEditorWindow window, ShareXEditorSession session)
    {
        await Step(window, session, "주석 준비", () =>
        {
            Invoke(window, "SelectEditorUiTool", "Rectangle");
            session.PointerPressed(new SKPoint(20, 20));
            session.PointerMoved(new SKPoint(100, 100));
            session.PointerReleased(new SKPoint(100, 100));
            Invoke(window, "SelectEditorUiTool", "Select");
            session.Core.Select(session.Core.Annotations[0]);
        });
        var before = session.RenderPng();
        var oldColor = session.Core.SelectedAnnotation!.StrokeColor;
        using var bitmap = SKBitmap.Decode(before);
        var wanted = bitmap.GetPixel(200, 160);
        await Queue(() => InvokeButton((Button)Field(window, "CommonEyedropperButton")!));
        await Queue(() => { });
        await Step(window, session, "공통 버튼과 선택 주석 적용", () =>
        {
            Check(Field(window, "_eyedropperApply") is not null, "공통 스포이드 버튼이 동작하지 않았습니다.");
            Check(!(bool)Invoke(window, "CompleteEyedropper", new Point(-1, -1))!, "이미지 밖 클릭이 확정됐습니다.");
            var zoom = (double)Field(window, "_imageZoom")!;
            Check((bool)Invoke(window, "CompleteEyedropper", new Point(200.5 * zoom, 160.5 * zoom))!, "선택 색상 확정 실패");
            Check(session.Core.Annotations.Count == 1, "색상 선택이 그리기 객체를 추가했습니다.");
            Check(SKColor.Parse(session.Core.SelectedAnnotation!.StrokeColor) == wanted, "추출 색상이 선택 주석에 반영되지 않았습니다.");
            Check(Field(window, "_eyedropperApply") is null, "확정 뒤 추출 상태가 남았습니다.");
            Check((string)Field(window, "_selectedUiToolId")! == "Select", "추출이 선택 도구를 변경했습니다.");
            session.Undo();
            Check(session.Core.Annotations.Count == 1 && session.Core.Annotations[0].StrokeColor == oldColor, "색상 변경이 한 번의 실행 취소로 복원되지 않았습니다.");
            CheckPixels(before, session.RenderPng());
        });
        await Step(window, session, "새 펜 색상 적용 준비", () => Invoke(window, "SelectEditorUiTool", "Pen"));
        await Queue(() => InvokeButton((Button)Field(window, "CommonEyedropperButton")!));
        await Queue(() => { });
        await Step(window, session, "다음 그리기 색상 유지", () =>
        {
            var zoom = (double)Field(window, "_imageZoom")!;
            Check((bool)Invoke(window, "CompleteEyedropper", new Point(200.5 * zoom, 160.5 * zoom))!, "새 도구 색상 확정 실패");
            session.PointerPressed(new SKPoint(40, 150));
            session.PointerMoved(new SKPoint(80, 190));
            session.PointerReleased(new SKPoint(80, 190));
            Check(SKColor.Parse(session.Core.Annotations.Last().StrokeColor) == wanted, "다음 펜에 추출 색상이 적용되지 않았습니다.");
        });
    }

    // 배경·보조 색상의 팝업 버튼과 효과 색상 입력기를 실제 이벤트 경로로 연결합니다.
    private static async Task EyedropperColorInputs(ImageEditorWindow window, ShareXEditorSession session)
    {
        await Step(window, session, "배경 설정 열기", () => Invoke(window, "SelectEditorUiTool", "Background"));
        foreach (var pair in new[] { ("배경색", "Background.color"), ("보조 색상", "Background.color2") })
        {
            var button = EyedropperDescendants((DependencyObject)Field(window, "EffectPropertiesPanel")!)
                .OfType<Button>().First(item => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(item) == pair.Item1);
            var panel = (StackPanel)((Flyout)button.Flyout).Content;
            var picker = panel.Children.OfType<ColorPicker>().Single();
            await Queue(() => InvokeButton(panel.Children.OfType<Button>().Single()));
            await Queue(() => { });
            await Step(window, session, pair.Item1 + " 추출 적용", () =>
            {
                Check(Field(window, "_eyedropperApply") is not null, "배경색 스포이드를 시작하지 못했습니다.");
                var point = new Point(160.5 * (double)Field(window, "_imageZoom")!, 120.5 * (double)Field(window, "_imageZoom")!);
                var expected = (Color)Invoke(window, "SampleDisplayedColor", point)!;
                Check((bool)Invoke(window, "CompleteEyedropper", point)!, "배경색 추출을 확정하지 못했습니다.");
                Check(picker.Color.Equals(expected), "색상 선택창 값이 다릅니다.");
                Check(SKColor.Parse((string)session.GetOption(pair.Item2)!) == new SKColor(expected.R, expected.G, expected.B, expected.A), "배경 엔진 설정값이 다릅니다.");
            });
        }
        await Step(window, session, "색상 효과 설정", () =>
        {
            Invoke(window, "SelectEditorUiTool", "Effects");
            var effect = ShareXEffectCatalog.All.First(item => item.Parameters.Any(parameter => parameter is ColorEffectParameter));
            Invoke(window, "ConfigureEffect", effect);
        });
        var effectsPanel = (Panel)Field(window, "EffectPropertiesPanel")!;
        var colorPanel = effectsPanel.Children.OfType<StackPanel>().First(panel => panel.Children.OfType<ColorPicker>().Any());
        await Queue(() => InvokeButton(colorPanel.Children.OfType<Button>().Single()));
        await Queue(() => { });
        await Step(window, session, "효과 색상 추출 적용", () =>
        {
            var point = new Point(160.5 * (double)Field(window, "_imageZoom")!, 120.5 * (double)Field(window, "_imageZoom")!);
            var expected = (Color)Invoke(window, "SampleDisplayedColor", point)!;
            Check((bool)Invoke(window, "CompleteEyedropper", point)!, "효과 색상을 확정하지 못했습니다.");
            var effect = (ShareXEffectDefinition)Field(window, "_selectedEffect")!;
            var key = effect.Parameters.First(parameter => parameter is ColorEffectParameter).Key;
            var values = (Dictionary<string, object>)Field(window, "_effectValues")!;
            Check((SKColor)values[key] == new SKColor(expected.R, expected.G, expected.B, expected.A), "효과 엔진 설정값이 다릅니다.");
        });
    }

    // 취소·패널 닫기·도구 및 기록 전환에서 오래된 콜백을 차단하고 실제 Esc 반복을 검사합니다.
    private static async Task EyedropperLifetime(ImageEditorWindow window, ShareXEditorSession session)
    {
        var applied = 0;
        Action<Color> apply = _ => applied++;
        await Step(window, session, "취소와 편집 버전 보호", () =>
        {
            Invoke(window, "BeginEyedropper", "검사", apply);
            Invoke(window, "CancelEyedropper", true);
            Check(!(bool)Invoke(window, "CompleteEyedropper", new Point(30, 30))! && applied == 0, "취소한 색상이 적용됐습니다.");
            Invoke(window, "BeginEyedropper", "검사", apply);
            session.SetOption("color", "#123456");
            Check(!(bool)Invoke(window, "CompleteEyedropper", new Point(30, 30))! && applied == 0, "다른 편집 뒤 오래된 색상이 적용됐습니다.");
            Invoke(window, "BeginEyedropper", "검사", apply);
            Invoke(window, "SelectEditorUiTool", "Pen");
            Check(Field(window, "_eyedropperApply") is null, "도구 전환 뒤 추출이 남았습니다.");
            Invoke(window, "SelectEditorUiTool", "Background");
            Invoke(window, "BeginEyedropper", "검사", apply);
            Invoke(window, "CloseEditorEffectPanel");
            Check(Field(window, "_eyedropperApply") is null, "패널을 닫은 뒤 추출이 남았습니다.");
        });
        var root = (UIElement)Field(window, "IntegratedResultRoot")!;
        var keyEvents = 0;
        root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, args) => { if (args.Key == VirtualKey.Escape) keyEvents++; }), true);
        Invoke(window, "SelectEditorUiTool", "Select");
        Invoke(window, "BeginEyedropper", "검사", apply);
        var inputSite = FindEscapeInputSite(window);
        await SendEscapeKey(inputSite, () => keyEvents, false, false);
        Check(Field(window, "_eyedropperApply") is null && !(bool)Field(window, "_isClosed")!, "Esc가 추출만 취소하지 않았습니다.");
        await SendEscapeKey(inputSite, () => keyEvents, true, true);
        Check(!(bool)Field(window, "_isClosed")! && applied == 0, "Esc 반복이 창을 닫거나 색상을 적용했습니다.");
        await Queue(() =>
        {
            Invoke(window, "BeginEyedropper", "검사", apply);
            var item = ScreenshotHistoryItem.Create("스포이드 교체 검사", CreatePng(), false, DateTimeOffset.Now);
            Invoke(window, "SetSourceItem", item, false);
            Check(Field(window, "_eyedropperApply") is null && applied == 0, "기록 교체 뒤 이전 색상 콜백이 남았습니다.");
        });
        Program.Results.Add(new { @case = Program.Case, stage = "취소·실제 Esc 반복·기록 교체 수명", pass = true });
        Program.Save(false);
    }

    // 색상 비교는 사전 곱한 알파로 인한 반올림 오차만 지정한 만큼 허용합니다.
    private static void AssertSample(Color actual, SKColor expected, int tolerance = 0) =>
        Check(actual.A == expected.Alpha && Math.Abs(actual.R - expected.Red) <= tolerance &&
            Math.Abs(actual.G - expected.Green) <= tolerance && Math.Abs(actual.B - expected.Blue) <= tolerance,
            $"추출 색상 불일치: {actual} / {expected}");

    // 동적으로 생성된 색상 버튼을 부모 패널의 실제 시각 트리에서 찾습니다.
    private static IEnumerable<DependencyObject> EyedropperDescendants(DependencyObject parent)
    {
        yield return parent;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            foreach (var item in EyedropperDescendants(VisualTreeHelper.GetChild(parent, index))) yield return item;
    }
}
