using System.Reflection;
using EzShot.App.Services;
using EzShot.App.Views;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml.Controls;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

internal sealed partial class SmokeApplication
{
    // 기본 2000×1500 작업의 첫 붙여넣기 맞춤과 취소 복원·잘못된 입력 보존을 확인합니다.
    private static async Task BlankCanvasCreation(ImageEditorWindow window, ShareXEditorSession session)
    {
        var previousId = AppServices.History.Items[0].Id;
        session.CommitText(new SKPoint(25, 25), "기존 편집 보존");
        var previous = session.RenderPng();
        Check(await (Task<bool>)Invoke(window, "CreateBlankCanvasAsync")!, "빈 캔버스 생성 실패");
        var created = (ShareXEditorSession)Field(window, "_session")!;
        Check(created.Width == 2000 && created.Height == 1500 && created.IsAwaitingFirstImage, "기본 4:3 빈 캔버스가 생성되지 않았습니다.");
        Check(AppServices.History.Items.Count == 2, "빈 캔버스의 독립 기록이 생성되지 않았습니다.");
        Check(((UserControl)Field(window, "ToolSelectionPanel")!).IsEnabled, "빈 캔버스의 편집 도구가 비활성화되어 있습니다.");
        CheckPixels(previous, AppServices.History.Items.Single(i => i.Id == previousId).DisplayPngBytes);
        Check(((Button)Field(window, "BlankCanvasButton")!).IsEnabled, "생성 후 버튼이 잠겨 있습니다.");
        Check(await (Task<bool>)Invoke(window, "PasteImageFromAsync", new Func<Task<byte[]?>>(() => Task.FromResult<byte[]?>(CreatePng())))!, "빈 캔버스 붙여넣기 실패");
        var blank = (ShareXEditorSession)Field(window, "_session")!;
        Check(ReferenceEquals(created, blank), "첫 붙여넣기가 기존 작업을 버리고 새 세션을 만들었습니다.");
        await Step(window, blank, "붙여넣기와 투명 배경 복원", () =>
        {
            Check(blank.Width == 320 && blank.Height == 240, "첫 붙여넣기 이미지와 캔버스 크기가 다릅니다.");
            Check(AppServices.History.Items.Count == 2 && AppServices.History.Items[0].Id != previousId, "첫 이미지의 독립 기록이 없습니다.");
            var pasted = blank.Core.SelectedAnnotation as ImageAnnotation;
            Check(pasted is not null && blank.Core.Annotations.Count == 1, "독립 이미지가 생성되지 않았습니다.");
            using var source = SKBitmap.Decode(CreatePng());
            Check(source.GetPixelSpan().SequenceEqual(pasted!.ImageBitmap!.GetPixelSpan()), "붙여넣은 원본 이미지 픽셀이 바뀌었습니다.");
            using var rendered = blank.Render();
            Check(pasted.GetBounds() == new SKRect(0, 0, 320, 240) && rendered.GetPixel(0, 0).Alpha == 0 &&
                rendered.GetPixel(16, 16) == source.GetPixel(16, 16) && rendered.GetPixel(104, 104) == source.GetPixel(104, 104),
                "붙여넣기 위치·내용·투명 여백이 다릅니다.");
            blank.MoveImage(pasted.Id, new SKPoint(100, -60));
            Check(blank.Width == 320 && blank.Height == 240, "단일 이미지 이동으로 빈 캔버스가 늘어났습니다.");
            Check(blank.Core.SelectedAnnotation!.GetBounds() == new SKRect(0, 0, 320, 240), "단일 이미지의 원점을 바운드에 맞추지 못했습니다.");
            blank.Undo();
            blank.Undo();
            using var restored = blank.Render();
            Check(restored.Width == 2000 && restored.Height == 1500 && restored.GetPixel(160, 120).Alpha == 0 && blank.Core.Annotations.Count == 0 && blank.IsAwaitingFirstImage,
                "실행 취소가 기본 투명 캔버스와 첫 붙여넣기 상태를 복원하지 못했습니다.");
            blank.Redo();
            Check(blank.Width == 320 && blank.Height == 240 && blank.Core.Annotations.Count == 1, "첫 붙여넣기 다시 실행 실패");
        });
        Invoke(window, "ClearCurrentSourceItem");
        Check(await (Task<bool>)Invoke(window, "CreateBlankCanvasAsync")!, "원본이 없는 편집창에서 생성할 수 없습니다.");
        var secondBlank = (ShareXEditorSession)Field(window, "_session")!;
        Check(!await (Task<bool>)Invoke(window, "PasteImageFromAsync", new Func<Task<byte[]?>>(() => Task.FromResult<byte[]?>([1, 2, 3])))!, "잘못된 첫 이미지를 적용했습니다.");
        Check(ReferenceEquals(secondBlank, Field(window, "_session")) && secondBlank.Width == 2000 && secondBlank.Height == 1500 &&
            secondBlank.IsAwaitingFirstImage && AppServices.History.Items.Count == 3, "실패한 붙여넣기가 빈 작업을 바꿨습니다.");
        using var portrait = new SKBitmap(90, 170); portrait.Erase(SKColors.Red);
        using var portraitData = portrait.Encode(SKEncodedImageFormat.Png, 100);
        Check(await (Task<bool>)Invoke(window, "PasteImageFromAsync", new Func<Task<byte[]?>>(() => Task.FromResult<byte[]?>(portraitData.ToArray())))!, "세로 이미지 붙여넣기 실패");
        var portraitSession = (ShareXEditorSession)Field(window, "_session")!;
        await Step(window, portraitSession, "세로 이미지 해상도 결정", () => Check(portraitSession.Width == 90 && portraitSession.Height == 170, "이전 캔버스 크기가 남았습니다."));
    }

    // 빈 작업에 먼저 그린 내용과 원래 크기는 붙여넣기·실행 취소·다시 실행에서 유지됩니다.
    private static async Task EditedBlankCanvasPaste(ImageEditorWindow window, ShareXEditorSession previous)
    {
        Check(await (Task<bool>)Invoke(window, "CreateBlankCanvasAsync")!, "빈 캔버스 생성 실패");
        var session = (ShareXEditorSession)Field(window, "_session")!;
        await Step(window, session, "빈 캔버스에 그리기", () =>
        {
            Invoke(window, "SelectEditorUiTool", "Rectangle");
            session.PointerPressed(new SKPoint(50, 50));
            session.PointerMoved(new SKPoint(250, 200));
            session.PointerReleased(new SKPoint(250, 200));
            Check(session.Core.Annotations.Count == 1 && !session.IsAwaitingFirstImage, "그리기가 일반 이미지 추가 모드로 전환되지 않았습니다.");
        });
        var before = session.RenderPng();
        var rectangle = session.Core.Annotations.Single();
        var bounds = rectangle.GetBounds();
        Check(await (Task<bool>)Invoke(window, "PasteImageFromAsync", new Func<Task<byte[]?>>(() => Task.FromResult<byte[]?>(CreatePng())))!, "그린 캔버스에 붙여넣기 실패");
        await Step(window, session, "기존 편집과 기본 크기 보존", () =>
        {
            Check(session.Width == 2000 && session.Height == 1500, "편집한 빈 캔버스의 크기가 줄었습니다.");
            Check(session.Core.Annotations.Count == 2 && session.Core.Annotations.Single(a => a.Id == rectangle.Id).GetBounds() == bounds, "그린 도형이 사라지거나 이동했습니다.");
            Check(session.Core.SelectedAnnotation is ImageAnnotation image && image.StartPoint == new SKPoint(840, 630), "추가 이미지를 기존 캔버스 중앙에 배치하지 못했습니다.");
            session.Undo();
            CheckPixels(before, session.RenderPng());
            session.Redo();
            Check(session.Width == 2000 && session.Core.Annotations.Count == 2, "이미지 추가 다시 실행이 다릅니다.");
        });
    }

    // 실제 클립보드를 바꾸지 않고 파일 묶음의 형식 판별·일반 캔버스 삽입·이력을 검사합니다.
    private static async Task ClipboardImageFiles(ImageEditorWindow window, ShareXEditorSession session)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "clipboard-image-fixtures");
        Directory.CreateDirectory(folder);
        var first = Path.Combine(folder, "first.png");
        var second = Path.Combine(folder, "second.jpg");
        var text = Path.Combine(folder, "note.txt");
        await File.WriteAllBytesAsync(first, CreatePng());
        using (var bitmap = SKBitmap.Decode(CreatePng()))
        using (var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90)) await File.WriteAllBytesAsync(second, data.ToArray());
        await File.WriteAllTextAsync(text, "이미지가 아닌 파일");
        var package = new DataPackage();
        package.SetStorageItems(new IStorageItem[] { await StorageFile.GetFileFromPathAsync(first),
            await StorageFile.GetFileFromPathAsync(text), await StorageFile.GetFileFromPathAsync(second) }, true);
        var read = typeof(ClipboardService).GetMethod("ReadImagesFromAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var images = await (Task<IReadOnlyList<byte[]>>)read.Invoke(null, [package.GetView()])!;
        Check(images.Count == 2, "복사한 파일 중 이미지 두 개를 읽지 못했습니다.");
        var original = session.RenderPng();
        Check(await (Task<bool>)Invoke(window, "PasteImagesFromAsync", new Func<Task<IReadOnlyList<byte[]>>>(() => Task.FromResult(images)))!, "일반 편집창의 파일 묶음 붙여넣기 실패");
        await Step(window, session, "파일 묶음 삽입과 실행 취소", () =>
        {
            var annotations = session.Core.Annotations.OfType<ImageAnnotation>().ToArray();
            Check(annotations.Length == 2 && annotations[0].Id != annotations[1].Id, "파일별 독립 이미지가 생성되지 않았습니다.");
            Check(annotations[0].StartPoint != annotations[1].StartPoint, "복수 이미지의 위치가 완전히 겹칩니다.");
            session.Undo(); session.Undo(); CheckPixels(original, session.RenderPng());
        });
        var bad = new byte[] { 1, 2, 3 };
        Check(!await (Task<bool>)Invoke(window, "PasteImagesFromAsync", new Func<Task<IReadOnlyList<byte[]>>>(() => Task.FromResult<IReadOnlyList<byte[]>>([images[0], bad])))!, "잘못된 묶음을 적용했습니다.");
        await Step(window, session, "잘못된 파일 묶음 보존", () => CheckPixels(original, session.RenderPng()));
    }
}
