using EzShot.ImageEditing.ShareX;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class PixelSelectionTests
{
    // 이동은 선택 픽셀만 옮기고 원래 자리를 투명하게 비우며 합성 전 객체까지 한 번에 복원합니다.
    [Fact]
    public void MoveMergedPixelsPreservesUntouchedPixelsAndSingleUndo()
    {
        using var session = CreateSession();
        session.SelectTool("Rectangle"); session.SetOption("Rectangle.fill", "단색");
        session.SetOption("color", "#FF00FF00");
        session.PointerPressed(new(12,12)); session.PointerReleased(new(20,20));
        var id = Assert.Single(session.Core.Annotations).Id;
        var original = session.RenderPng();
        long version = session.ContentVersion;
        using var transform = session.BeginPixelTransform(Rectangle(10,10,30,30));
        Assert.Equal(original, session.RenderPng());
        transform.Nudge(new(40,0));
        Assert.Equal(version, session.ContentVersion);
        Assert.True(session.CommitPixelTransform(transform));
        using var rendered = session.Render();
        Assert.Equal((byte)0, rendered.GetPixel(15,15).Alpha);
        using var before = SKBitmap.Decode(original);
        Assert.Equal(before.GetPixel(15,15), rendered.GetPixel(55,15));
        Assert.Equal(before.GetPixel(5,5), rendered.GetPixel(5,5));
        Assert.Empty(session.Core.Annotations);
        var changed = session.RenderPng();
        session.Undo();
        Assert.Equal(original, session.RenderPng());
        Assert.Equal(id, Assert.Single(session.Core.Annotations).Id);
        session.Redo();
        Assert.Equal(changed, session.RenderPng());
    }

    // 올가미 바깥 픽셀은 선택 사각형 안에서도 보존하고 잘라낸 조각의 바깥은 투명합니다.
    [Fact]
    public void LassoUsesPolygonInsteadOfBoundingRectangle()
    {
        using var session = CreateSession();
        using var before = session.Render();
        using var transform = session.BeginPixelTransform([new(10,10),new(30,10),new(10,30)]);
        Assert.Equal((byte)0, transform.Pixels.GetPixel(17,17).Alpha);
        transform.Nudge(new(40,0)); session.CommitPixelTransform(transform);
        using var after = session.Render();
        Assert.Equal((byte)0, after.GetPixel(12,12).Alpha);
        Assert.Equal(before.GetPixel(27,27), after.GetPixel(27,27));
        Assert.Equal(before.GetPixel(12,12), after.GetPixel(52,12));
        Assert.Equal(before.GetPixel(67,27), after.GetPixel(67,27));
    }

    // 반투명·오목한 올가미도 분리 후 원위치 재합성하면 경계의 알파와 색상이 바뀌지 않습니다.
    [Fact]
    public void ConcaveSelectionPreservesAlphaWithoutSeams()
    {
        using var bitmap = new SKBitmap(80,60,SKColorType.Bgra8888,SKAlphaType.Premul);
        bitmap.Erase(new SKColor(180,100,60,128));
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png,100);
        using var session = new ShareXEditorSession(data.ToArray());
        using var before = session.Render();
        using var transform = session.BeginPixelTransform([new(5.2f,6.7f),new(60.3f,8.1f),new(20.5f,20.7f),new(55.4f,45.3f),new(5.1f,40.9f)]);
        using var recomposed = transform.Background.Copy();
        using (var canvas = new SKCanvas(recomposed)) canvas.DrawBitmap(transform.Pixels,transform.Bounds.Left,transform.Bounds.Top);
        Assert.True(before.GetPixelSpan().SequenceEqual(recomposed.GetPixelSpan()));
    }

    // 무변경 확정과 작업 폐기는 주석·픽셀·실행 취소 이력을 만들지 않습니다.
    [Fact]
    public void CancelAndNoOpDoNotFlattenOrCreateHistory()
    {
        using var session = CreateSession();
        var before = session.RenderPng();
        using (var transform = session.BeginPixelTransform(Rectangle(10,10,30,30)))
            Assert.False(session.CommitPixelTransform(transform));
        using (var transform = session.BeginPixelTransform(Rectangle(10,10,30,30))) transform.Nudge(new(20,0));
        Assert.Equal(before, session.RenderPng()); Assert.False(session.CanUndo);
    }

    // 모서리 비율·Shift 해제·Alt 중심과 회전 후 모서리 고정이 일관된 좌표를 사용합니다.
    [Fact]
    public void TransformHandlesRespectModifiersAndRotation()
    {
        using var session = CreateSession();
        using var transform = session.BeginPixelTransform(Rectangle(10,10,30,20));
        Assert.True(transform.BeginDrag(new(30,20), 2));
        transform.UpdateDrag(new(50,30), false, false); transform.EndDrag();
        Assert.Equal(new SKRect(10,10,50,30), transform.Bounds);
        transform.SetGeometry(new(10,10,30,20),0);
        transform.BeginDrag(new(30,20),2); transform.UpdateDrag(new(40,50),true,false); transform.EndDrag();
        Assert.Equal(new SKRect(10,10,40,50),transform.Bounds);
        transform.SetGeometry(new(10,10,30,20),0);
        transform.BeginDrag(new(30,20),2); transform.UpdateDrag(new(40,25),false,true); transform.EndDrag();
        Assert.Equal(new SKRect(0,5,40,25),transform.Bounds);
        transform.SetGeometry(new(20,20,60,40),90);
        var anchor = transform.GetHandles(2)[0].Point;
        var moving = transform.GetHandles(2)[4].Point;
        transform.BeginDrag(moving,2); transform.UpdateDrag(moving+new SKPoint(-10,20),false,false); transform.EndDrag();
        Assert.InRange((transform.GetHandles(2)[0].Point-anchor).Length,0,.001f);
    }

    // 오래된 문서·다른 세션의 작업은 적용하지 않고 잘못된 선택은 할당 전에 거부합니다.
    [Fact]
    public void InvalidAndStaleTransformsCannotChangeDocument()
    {
        using var session = CreateSession(); using var other = CreateSession();
        Assert.Throws<ArgumentException>(() => session.BeginPixelTransform([]));
        Assert.Throws<ArgumentException>(() => session.BeginPixelTransform([new(float.NaN,0),new(1,1),new(2,2)]));
        using var transform = session.BeginPixelTransform(Rectangle(10,10,30,30));
        transform.Nudge(new(1,0));
        Assert.Throws<InvalidOperationException>(() => other.CommitPixelTransform(transform));
        session.CommitText(new(0,0),"변경");
        var before = session.RenderPng();
        Assert.Throws<InvalidOperationException>(() => session.CommitPixelTransform(transform));
        Assert.Equal(before,session.RenderPng());
    }

    // 선택이 일부 캔버스 밖이어도 클립하고 비율·회전 변형 뒤에도 출력 해상도는 유지합니다.
    [Fact]
    public void RotationAndScalingKeepCanvasAndReleasePixels()
    {
        using var session = CreateSession();
        var transform = session.BeginPixelTransform(Rectangle(-5,-5,20,20));
        Assert.Equal(new SKRect(0,0,20,20),transform.Bounds);
        transform.SetGeometry(new(30,20,70,60),90);
        session.CommitPixelTransform(transform);
        using var result = session.Render();
        Assert.Equal(100,result.Width); Assert.Equal(80,result.Height);
        Assert.Equal((byte)0,result.GetPixel(5,5).Alpha);
        transform.Dispose(); transform.Dispose();
        Assert.Throws<ObjectDisposedException>(() => transform.Nudge(new(1,0)));
    }

    // 변형 전·이동 후 삭제 모두 원래 선택 위치만 비우며 한 번의 이력으로 복원합니다.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeleteFloatingPixelsRemovesOriginalAreaAndCanUndo(bool moved)
    {
        using var session=CreateSession();
        var original=session.RenderPng();
        using var transform=session.BeginPixelTransform(Rectangle(10,10,30,30));
        if(moved) transform.SetGeometry(new(50,30,90,70),45);
        Assert.True(session.DeletePixelTransform(transform));
        using var result=session.Render(); using var before=SKBitmap.Decode(original);
        Assert.Equal((byte)0,result.GetPixel(15,15).Alpha);
        Assert.Equal(before.GetPixel(55,35),result.GetPixel(55,35));
        session.Undo(); Assert.Equal(original,session.RenderPng());
    }

    // 선택 즉시 삭제는 사각형·올가미 마스크를 따르며 변형 없이 한 번에 되돌립니다.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeleteSelectionWithoutTransformPreservesOutsideAndUndo(bool lasso)
    {
        using var session = CreateSession();
        var original = session.RenderPng();
        var points = lasso ? new SKPoint[] { new(10,10), new(30,10), new(10,30) } : Rectangle(10,10,30,30);
        Assert.True(session.DeletePixelSelection(points));
        using var result = session.Render(); using var before = SKBitmap.Decode(original);
        Assert.Equal((byte)0, result.GetPixel(12,12).Alpha);
        if (lasso) Assert.Equal(before.GetPixel(27,27), result.GetPixel(27,27));
        else Assert.Equal((byte)0, result.GetPixel(27,27).Alpha);
        Assert.Equal(before.GetPixel(35,35), result.GetPixel(35,35));
        var deleted = session.RenderPng();
        session.Undo(); Assert.Equal(original, session.RenderPng());
        session.Redo(); Assert.Equal(deleted, session.RenderPng());
    }

    // 합성 영역 복사는 올가미 투명 경계와 기존 객체를 보존하며 반복 붙여넣기는 독립 객체가 됩니다.
    [Fact]
    public void CopyMergedSelectionKeepsDocumentAndPastesIndependentImages()
    {
        using var session = CreateSession();
        session.SelectTool("Rectangle"); session.SetOption("Rectangle.fill", "단색");
        session.SetOption("color", "#FF00FF00");
        session.PointerPressed(new(12,12)); session.PointerReleased(new(20,20));
        var original = session.RenderPng(); long version = session.ContentVersion;
        var id = Assert.Single(session.Core.Annotations).Id;
        var bytes = session.CopyPixelSelection([new(10,10), new(30,10), new(10,30)]);
        using var pixels = SKBitmap.Decode(bytes); using var before = SKBitmap.Decode(original);
        Assert.Equal(20, pixels.Width); Assert.Equal(20, pixels.Height);
        Assert.Equal(before.GetPixel(14,14), pixels.GetPixel(4,4));
        Assert.Equal((byte)0, pixels.GetPixel(17,17).Alpha);
        Assert.Equal(version, session.ContentVersion); Assert.Equal(original, session.RenderPng());
        Assert.Equal(id, Assert.Single(session.Core.Annotations).Id);
        session.InsertImage(bytes, new(50,40));
        var first = Assert.IsType<ImageAnnotation>(session.Core.SelectedAnnotation);
        Assert.Equal(new SKRect(50,40,70,60), first.GetBounds());
        session.InsertImage(bytes, new(70,40));
        var second = Assert.IsType<ImageAnnotation>(session.Core.SelectedAnnotation);
        Assert.NotEqual(first.Id, second.Id); Assert.NotSame(first.ImageBitmap, second.ImageBitmap);
        using var pasted = session.Render();
        Assert.Equal(before.GetPixel(14,14), pasted.GetPixel(54,44));
        Assert.Equal(before.GetPixel(67,57), pasted.GetPixel(67,57));
        session.Undo(); session.Undo(); Assert.Equal(original, session.RenderPng());
    }

    // 이동·확대·회전된 전경 복사는 배경을 포함하지 않고 진행 중 변형도 확정하지 않습니다.
    [Fact]
    public void CopyFloatingPixelsIncludesTransformAndPreservesPendingWork()
    {
        using var session = CreateSession();
        using var transform = session.BeginPixelTransform(Rectangle(10,10,30,20));
        transform.SetGeometry(new(40,20,80,40),90);
        long version = session.ContentVersion;
        using var copy = SKBitmap.Decode(transform.CopyPixelsPng());
        Assert.Equal(20, copy.Width); Assert.Equal(40, copy.Height);
        Assert.True(copy.GetPixel(10,20).Alpha > 0);
        Assert.Equal(new SKRect(40,20,80,40), transform.Bounds);
        Assert.Equal(90, transform.Rotation); Assert.Equal(version, session.ContentVersion);
        Assert.False(session.CanUndo);
    }

    // 빈 영역이나 잘못된 경계의 복사·삭제는 문서와 이력을 변경하지 않습니다.
    [Fact]
    public void InvalidSelectionClipboardAndDeleteKeepDocument()
    {
        using var session = CreateSession(); var original = session.RenderPng();
        Assert.Throws<ArgumentException>(() => session.CopyPixelSelection([]));
        Assert.Throws<ArgumentException>(() => session.DeletePixelSelection(Rectangle(200,200,220,220)));
        Assert.Equal(original, session.RenderPng()); Assert.False(session.CanUndo);
    }

    // 비교하기 쉬운 불투명 색상 격자를 메모리에서 생성합니다.
    private static ShareXEditorSession CreateSession()
    {
        using var bitmap = new SKBitmap(100,80);
        for(int y=0;y<80;y++) for(int x=0;x<100;x++) bitmap.SetPixel(x,y,new SKColor((byte)(x*2),(byte)(y*3),90,255));
        using var image = SKImage.FromBitmap(bitmap); using var data = image.Encode(SKEncodedImageFormat.Png,100);
        return new ShareXEditorSession(data.ToArray());
    }

    // 사각형 경계를 닫힌 선택 다각형으로 반환합니다.
    private static SKPoint[] Rectangle(float left,float top,float right,float bottom) => [new(left,top),new(right,top),new(right,bottom),new(left,bottom)];
}
