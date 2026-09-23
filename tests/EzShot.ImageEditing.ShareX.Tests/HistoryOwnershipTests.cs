using EzShot.ImageEditing.ShareX;
using ShareX.ImageEditor.Core.Annotations;
using ShareX.ImageEditor.Core.Editor;
using ShareX.ImageEditor.Core.History;
using ShareX.ImageEditor.Core.ImageEffects;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class HistoryOwnershipTests
{
    // 이력 스냅샷을 해제해도 복원된 캔버스와 이미지 주석의 독립 픽셀은 살아 있습니다.
    [Fact]
    public void RestoredStateOwnsIndependentNativeBitmaps()
    {
        using var source = CreateBitmap();
        using var core = new EditorCore();
        core.LoadImage(source.Copy());
        var originalAnnotation = new ImageAnnotation { StartPoint = new(0, 0), EndPoint = new(16, 16) };
        var snapshotImage = source.Copy();
        originalAnnotation.SetImage(snapshotImage);
        var snapshotCanvas = source.Copy();
        var memento = new EditorMemento([originalAnnotation], new SKSize(32, 32), snapshotCanvas);
        core.RestoreState(memento);
        var restored = Assert.IsType<ImageAnnotation>(Assert.Single(core.Annotations));
        Assert.NotSame(snapshotImage, restored.ImageBitmap);
        Assert.NotSame(snapshotCanvas, core.SourceImage);
        memento.Dispose();
        Assert.Equal(IntPtr.Zero, snapshotImage.Handle);
        Assert.Equal(IntPtr.Zero, snapshotCanvas.Handle);
        Assert.Equal(SKColors.Red, restored.ImageBitmap!.GetPixel(0, 0));
        Assert.Equal(SKColors.Red, core.SourceImage!.GetPixel(0, 0));
        var restoredImage = restored.ImageBitmap;
        var restoredCanvas = core.SourceImage;
        core.Dispose();
        Assert.Equal(IntPtr.Zero, restoredImage.Handle);
        Assert.Equal(IntPtr.Zero, restoredCanvas.Handle);
    }

    // 이미지·효과가 섞인 이력을 반복 복원해도 픽셀이 유지되고 제거된 활성 비트맵은 해제됩니다.
    [Fact]
    public void ImageAndEffectSurviveRepeatedUndoRedoAndDispose()
    {
        using var source = CreateBitmap();
        using var image = SKImage.FromBitmap(source);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        var session = new ShareXEditorSession(png.ToArray());
        session.InsertImage(png.ToArray());
        var insertedBitmap = Assert.IsType<ImageAnnotation>(session.Core.SelectedAnnotation).ImageBitmap!;
        session.SelectTool("Blur");
        session.PointerPressed(new SKPoint(1, 1)); session.PointerReleased(new SKPoint(20, 20));
        byte[] expected = session.RenderPng();
        for (int i = 0; i < 12; i++)
        {
            session.Undo();
            session.Redo();
            Assert.Equal(expected, session.RenderPng());
        }
        Assert.Equal(IntPtr.Zero, insertedBitmap.Handle);
        var currentImage = session.Core.Annotations.OfType<ImageAnnotation>().Single().ImageBitmap!;
        var currentCanvas = session.Core.SourceImage!;
        session.Dispose();
        Assert.Equal(IntPtr.Zero, currentImage.Handle);
        Assert.Equal(IntPtr.Zero, currentCanvas.Handle);
    }

    // 원본의 문맥 기반 효과에 미리보기 플래그와 취소 토큰을 실제로 전달합니다.
    [Fact]
    public async Task ContextualEffectReceivesPreviewAndCancellation()
    {
        using var source = CreateBitmap();
        using var image = SKImage.FromBitmap(source);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        using var session = new ShareXEditorSession(png.ToArray());
        using var cancellation = new CancellationTokenSource();
        var effect = new ContextEffect();
        using var preview = await session.PreviewEffectAsync(effect, cancellation.Token);
        Assert.True(effect.Context!.IsPreview);
        Assert.Equal(cancellation.Token, effect.Context.CancellationToken);
        Assert.True(await session.ApplyEffectAsync(effect, cancellation.Token));
        Assert.False(effect.Context!.IsPreview);
    }

    // 검사에서 소유권을 추적할 작은 빨간색 비트맵을 만듭니다.
    private static SKBitmap CreateBitmap()
    {
        var bitmap = new SKBitmap(32, 32); bitmap.Erase(SKColors.Red); return bitmap;
    }

    private sealed class ContextEffect : ImageEffectBase
    {
        public ImageEffectContext? Context { get; private set; }
        public override string Id => "context_test";
        public override string Name => "문맥 검사";
        public override string IconKey => "";
        public override ImageEffectCategory Category => ImageEffectCategory.Filters;

        // 문맥 없는 호출을 실패시켜 실제 문맥 오버로드 사용 여부를 검사합니다.
        public override SKBitmap Apply(SKBitmap source) => throw new InvalidOperationException("문맥이 필요합니다.");

        // 받은 실행 문맥을 기록하고 독립 비트맵을 반환합니다.
        public override SKBitmap Apply(SKBitmap source, ImageEffectContext context)
        {
            Context = context; context.CancellationToken.ThrowIfCancellationRequested(); return source.Copy();
        }
    }
}
