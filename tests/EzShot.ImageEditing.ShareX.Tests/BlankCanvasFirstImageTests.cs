using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class BlankCanvasFirstImageTests
{
    // 편집 전 첫 이미지만 기본 크기를 대체하며 한 번의 취소·다시 실행으로 복원됩니다.
    [Theory]
    [InlineData(320, 240)]
    [InlineData(90, 170)]
    [InlineData(2000, 1500)]
    public void FirstImageFitsAndUndoRestoresDefault(int width, int height)
    {
        using var session = Blank();
        Assert.True(session.IsAwaitingFirstImage);
        Assert.Empty(session.GetImageAlignmentBounds());
        var position = new SKPoint(10, 20);
        Assert.Equal(new SKRect(10, 20, 10 + width, 20 + height), session.GetImageCompositionBounds(new(10, 20, 10 + width, 20 + height)));
        session.InsertImage(Png(width, height, SKColors.Blue), position);
        Assert.Equal((width, height), (session.Width, session.Height));
        Assert.Equal(SKRect.Empty, session.Core.SourceContentBounds);
        Assert.False(session.IsAwaitingFirstImage);
        session.Undo();
        Assert.Equal((2000, 1500), (session.Width, session.Height));
        Assert.Empty(session.Core.Annotations);
        Assert.True(session.IsAwaitingFirstImage);
        session.Redo();
        Assert.Equal((width, height), (session.Width, session.Height));
        Assert.Single(session.Core.Annotations);
        Assert.False(session.IsAwaitingFirstImage);
    }

    // 기본 캔버스와 크기·원점이 같아도 바탕 보존 상태가 실행 취소 이력에 저장됩니다.
    [Fact]
    public void SameSizeAtOriginAlsoRestoresCanvasPolicy()
    {
        using var session = Blank();
        session.InsertImage(Png(2000, 1500, SKColors.Blue), new(0, 0));
        Assert.Equal(SKRect.Empty, session.Core.SourceContentBounds);
        session.Undo();
        Assert.Equal(new SKRect(0, 0, 2000, 1500), session.Core.SourceContentBounds);
        Assert.True(session.IsAwaitingFirstImage);
        session.Redo();
        Assert.Equal(SKRect.Empty, session.Core.SourceContentBounds);
    }

    // 도형·펜·텍스트를 먼저 작성하면 캔버스와 기존 객체의 좌표를 유지하며 이미지를 추가합니다.
    [Theory]
    [InlineData("Rectangle")]
    [InlineData("Pen")]
    [InlineData("Text")]
    public void DrawingBeforePastePreservesDefaultCanvas(string tool)
    {
        using var session = Blank();
        if (tool == "Text") session.CommitText(new(100, 100), "기존 글자");
        else
        {
            session.SelectTool(tool);
            session.PointerPressed(new(100, 100)); session.PointerMoved(new(400, 300)); session.PointerReleased(new(400, 300));
        }
        Assert.False(session.IsAwaitingFirstImage);
        var original = Assert.Single(session.Core.Annotations);
        var bounds = original.GetBounds();
        session.InsertImage(Png(320, 240, SKColors.Blue), new(840, 630));
        Assert.Equal((2000, 1500), (session.Width, session.Height));
        Assert.Equal(bounds, session.Core.Annotations.Single(a => a.Id == original.Id).GetBounds());
        Assert.IsType<ImageAnnotation>(session.Core.SelectedAnnotation);
        session.Undo();
        Assert.Single(session.Core.Annotations);
        Assert.False(session.IsAwaitingFirstImage);
        session.Undo();
        Assert.True(session.IsAwaitingFirstImage);
    }

    // 그린 뒤 삭제한 작업과 확정 편집본은 픽셀이 투명해도 기본 크기를 보존합니다.
    [Fact]
    public void DeletedDrawingAndRestoredEditsAreNotPristine()
    {
        using var session = Blank();
        session.Core.AddAnnotation(new RectangleAnnotation { StartPoint = new(100, 100), EndPoint = new(200, 200) });
        session.Core.Select(session.Core.Annotations.Single());
        session.DeleteSelected();
        Assert.False(session.IsAwaitingFirstImage);
        session.InsertImage(Png(320, 240, SKColors.Blue), new(0, 0));
        Assert.Equal((2000, 1500), (session.Width, session.Height));
        var blank = Png(2000, 1500, SKColors.Transparent);
        using var restored = new ShareXEditorSession(blank, blank, true);
        Assert.False(restored.IsAwaitingFirstImage);
        restored.InsertImage(Png(320, 240, SKColors.Blue), new(0, 0));
        Assert.Equal((2000, 1500), (restored.Width, restored.Height));
        restored.Reset();
        Assert.True(restored.IsAwaitingFirstImage);
    }

    // 배경 채움과 수동 확장도 편집으로 인식해 첫 이미지가 작업 영역을 줄이지 않게 합니다.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BackgroundAndCanvasEditsPreventFirstImageFit(bool expand)
    {
        using var session = Blank();
        if (expand) session.ExpandCanvas(10, 20, 30, 40);
        else session.Execute("Background");
        var size = (session.Width, session.Height);
        Assert.False(session.IsAwaitingFirstImage);
        session.InsertImage(Png(320, 240, SKColors.Blue), new(0, 0));
        Assert.Equal(size, (session.Width, session.Height));
    }

    // 제품 기본 해상도의 투명 작업을 생성합니다.
    private static ShareXEditorSession Blank() => new(Png(2000, 1500, SKColors.Transparent), null, true);

    // 테스트가 사용자 이미지에 의존하지 않도록 단색 PNG를 생성합니다.
    private static byte[] Png(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height); bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
