using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

internal sealed partial class VideoSmokeApplication
{
    // 실제 제품의 숨김 창에서 해상도 대화상자·미리보기·출력·실행 취소를 검증합니다.
    private static async Task CanvasResolutionAsync(VideoAsset[] assets)
    {
        var window = await OpenAsync();
        try
        {
            await RequestAsync(window, "insert", assets[1].Id, TimeSpan.Zero, 1);
            var editor = Editor(window);
            editor.AddEffect(new(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Rectangle, TimeSpan.Zero,
                TimeSpan.FromSeconds(2), 30, 40, 120, 60, new(FillColor: "#FF00FF00")));
            await InvokeTask(window, "CommitChangeAsync", true);
            var original = editor.Project;
            var revision = Get<long>(window, "_revision");
            var button = Get<Button>(window, "CanvasResolutionButton");
            InvokeCanvasButton(button);
            ContentDialog? dialog = null;
            await UntilAsync(() => (dialog = FindCanvasDialog(window)) is not null, window);
            var width = Get<NumberBox>(dialog!, "_width");
            var height = Get<NumberBox>(dialog!, "_height");
            var locked = Get<CheckBox>(dialog!, "_lock");
            Check(locked.IsChecked == true, "해상도 비율 고정이 기본 활성화가 아닙니다.");
            Check(width.SpinButtonPlacementMode == NumberBoxSpinButtonPlacementMode.Hidden, "수치 증감 버튼이 숨겨지지 않았습니다.");
            height.Value = 720;
            Check(Math.Abs(width.Value / 720 - (double)original.CanvasBounds.Width / original.CanvasBounds.Height) < .004, "높이 수정 시 너비 비율이 갱신되지 않았습니다.");
            locked.IsChecked = false;
            width.Value = 1000; height.Value = 500;
            var presets = ((StackPanel)dialog!.Content).Children.OfType<StackPanel>().Single(p => p.Children.OfType<Button>().Any());
            InvokeCanvasButton(presets.Children.OfType<Button>().Single(b => (int)b.Tag == 2880));
            await DispatcherTurnAsync();
            Check(width.Value == 2880 && height.Value == 1440, "비율 잠금 해제 상태의 프리셋이 현재 비율을 보존하지 않았습니다.");
            width.Value = double.NaN;
            Check(!dialog.IsPrimaryButtonEnabled, "빈 입력에서 적용이 허용됐습니다.");
            width.Value = 8192; height.Value = 8192;
            Check(!dialog.IsPrimaryButtonEnabled, "출력 프레임 면적 제한을 넘는 크기가 허용됐습니다.");
            width.Value = 640; height.Value = 360;
            Check(dialog.IsPrimaryButtonEnabled, "유효한 입력으로 복구되지 않았습니다.");
            Check(ReferenceEquals(original, editor.Project) && Get<long>(window, "_revision") == revision,
                "대화상자의 입력만으로 프로젝트가 수정됐습니다.");
            await CaptureCanvasDialogAsync(dialog);
            dialog.Hide();
            await UntilAsync(() => !Get<bool>(window, "_dialogOpen"), window);
            Check(ReferenceEquals(original, editor.Project), "대화상자 취소가 프로젝트를 수정했습니다.");
            Record("숨김 해상도 창 입력과 취소", new { preset = "2880 × 1440", inputValidation = true, cancelled = true });

            InvokeCanvasButton(button);
            await UntilAsync(() => (dialog = FindCanvasDialog(window)) is not null, window);
            Get<CheckBox>(dialog!, "_lock").IsChecked = false;
            Get<NumberBox>(dialog!, "_width").Text = "640";
            Get<NumberBox>(dialog!, "_height").Text = "360";
            dialog!.UpdateLayout();
            var apply = FindCanvasVisual<Button>(dialog, b => b.Name == "PrimaryButton") ?? throw new InvalidOperationException("적용 버튼이 없습니다.");
            InvokeCanvasButton(apply);
            await UntilAsync(() => !Get<bool>(window, "_dialogOpen"), window);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            Check(editor.Project.CanvasBounds == new VideoCanvasBounds(0, 0, 640, 360), "적용된 캔버스 크기가 다릅니다.");
            Check(Get<long>(window, "_revision") == revision + 1, "해상도 적용이 여러 편집 이력을 만들었습니다.");
            Check(Get<TextBlock>(window, "CanvasSizeText").Text == "캔버스 640 × 360 px", "표시 해상도가 갱신되지 않았습니다.");
            var coordinator = Get<object>(window, "_frameCoordinator");
            var plan = (VideoPreviewRenderPlan)coordinator.GetType().GetProperty("Plan")!.GetValue(coordinator)!;
            var expected = VideoPreviewQuality.GetDimensions(640, 360, Get<int>(window, "_previewQualityDivisor"));
            Check(plan.Profile.Width == expected.Width && plan.Profile.Height == expected.Height,
                $"미리보기가 변경한 캔버스와 화질을 따르지 않았습니다: {plan.Profile}");
            Check(editor.Project.Effects[0].Width != original.Effects[0].Width, "효과가 함께 변환되지 않았습니다.");
            var output = Path.Combine(Path.GetDirectoryName(Program.Report)!, "canvas-640x360.mp4");
            await ((Task)Invoke(window, "ExportSnapshotAsync", output, new VideoTimelineExportOptions { FrameRate = 10, VideoBitrate = 1_000_000 })!).WaitAsync(TimeSpan.FromSeconds(60));
            Check(File.Exists(output) && Get<TextBlock>(window, "StatusText").Text.StartsWith("내보내기 완료"), "해상도 변경 후 출력에 실패했습니다.");
            Record("해상도 적용·미리보기·출력", new { bounds = editor.Project.CanvasBounds, plan.Profile, output });
            await InvokeTask(window, "CommitChangeAsync", editor.Undo());
            Check(editor.Project.CanvasBounds == original.CanvasBounds && editor.Project.Effects.SequenceEqual(original.Effects), "실행 취소가 전체 구성을 복구하지 않았습니다.");
            await InvokeTask(window, "CommitChangeAsync", editor.Redo());
            Check(editor.Project.CanvasBounds.Width == 640, "다시 실행이 해상도를 복구하지 않았습니다.");
            Record("실행 취소와 다시 실행", new { restored = true });
            await InvokeTask(window, "ChangePreviewSettingsAsync", 1, 10);
            var fullCoordinator = Get<object>(window, "_frameCoordinator");
            var fullPlan = (VideoPreviewRenderPlan)fullCoordinator.GetType().GetProperty("Plan")!.GetValue(fullCoordinator)!;
            Check(fullPlan.Profile.Width == 640 && fullPlan.Profile.Height == 360, "1/1 미리보기 해상도가 캔버스와 다릅니다.");
            Record("1/1 미리보기 해상도", new { fullPlan.Profile });
            Check(!window.AppWindow.IsVisible, "검사 창이 전경에 표시됐습니다.");
            CheckFocus();
        }
        finally { await CloseAsync(window); }
    }

    // 별도 팝업 표면의 대화상자를 화면 표시 없이 PNG로 렌더합니다.
    private static async Task CaptureCanvasDialogAsync(ContentDialog dialog)
    {
        dialog.UpdateLayout();
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(dialog);
        Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, "해상도 창의 렌더 크기가 없습니다.");
        var pixels = await bitmap.GetPixelsAsync();
        var bytes = new byte[pixels.Length];
        using (var reader = DataReader.FromBuffer(pixels)) reader.ReadBytes(bytes);
        var path = Path.Combine(Path.GetDirectoryName(Program.Report)!, "canvas-resolution-dialog.png");
        await File.WriteAllBytesAsync(path, []);
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, bytes);
        await encoder.FlushAsync();
        Record("숨김 해상도 창 캡처", new { path, bitmap.PixelWidth, bitmap.PixelHeight });
    }

    // 실제 XAML 버튼의 자동화 호출로 연결된 클릭 이벤트를 실행합니다.
    private static void InvokeCanvasButton(Button button) =>
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();

    // 검사 창의 XAML 루트에 열린 해상도 대화상자만 반환합니다.
    private static ContentDialog? FindCanvasDialog(EzShot.App.Views.VideoEditorWindow window) =>
        VisualTreeHelper.GetOpenPopupsForXamlRoot(Get<FrameworkElement>(window, "EditorRoot").XamlRoot)
            .Select(p => FindCanvasVisual<ContentDialog>(p.Child, d => d.Title?.ToString() == "캔버스 해상도")).FirstOrDefault(d => d is not null);

    // 검사 창의 시각 트리에서 조건에 맞는 컨트롤을 찾습니다.
    private static T? FindCanvasVisual<T>(DependencyObject root, Func<T, bool> predicate) where T : DependencyObject
    {
        if (root is T match && predicate(match)) return match;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindCanvasVisual(VisualTreeHelper.GetChild(root, i), predicate) is { } child) return child;
        return null;
    }
}
