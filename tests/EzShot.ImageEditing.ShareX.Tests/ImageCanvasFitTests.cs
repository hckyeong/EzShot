using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class ImageCanvasFitTests
{
    // 네 방향으로 확장한 사진을 원본 안으로 옮기면 자동 여백과 원점 보정이 함께 제거됩니다.
    [Theory]
    [InlineData(-30, 0)]
    [InlineData(40, 0)]
    [InlineData(0, -25)]
    [InlineData(0, 30)]
    [InlineData(-30, -25)]
    public void MovingInsideShrinksCanvasAndRestoresOriginalOrigin(int x, int y)
    {
        using var session = new ShareXEditorSession(Png(20, 16, SKColors.Red));
        session.InsertImage(Png(8, 6, SKColors.Blue), new(x, y));
        var image = Assert.IsType<ImageAnnotation>(session.Core.SelectedAnnotation);
        var expanded = session.RenderPng();
        var expandedSize = (session.Width, session.Height);
        var originalBounds = session.Core.SourceContentBounds;
        session.MoveImage(image.Id, new(originalBounds.Left + 4, originalBounds.Top + 4));
        Assert.Equal((20, 16), (session.Width, session.Height));
        Assert.Equal(new SKRect(0, 0, 20, 16), session.Core.SourceContentBounds);
        Assert.Equal(new SKPoint(4, 4), session.Core.SelectedAnnotation!.StartPoint);
        Assert.Equal(SKColors.Red, session.Core.SourceImage!.GetPixel(0, 0));
        using (var rendered = session.Render()) Assert.Equal(SKColors.Blue, rendered.GetPixel(5, 5));
        var fitted = session.RenderPng();
        session.Undo();
        Assert.Equal(expandedSize, (session.Width, session.Height));
        Assert.Equal(originalBounds, session.Core.SourceContentBounds);
        Assert.Equal(expanded, session.RenderPng());
        session.Redo();
        Assert.Equal(fitted, session.RenderPng());
        Assert.Equal((20, 16), (session.Width, session.Height));
    }

    // 여러 사진 중 움직인 사진의 이전 위치를 빼고 남은 사진들과 새 위치만 합칩니다.
    [Fact]
    public void MultipleImagesKeepOnlyTheirCurrentUnion()
    {
        using var session = new ShareXEditorSession(Png(20, 16, SKColors.Red));
        session.InsertImage(Png(8, 6, SKColors.Blue), new(60, 0));
        var rightId = session.Core.SelectedAnnotation!.Id;
        session.InsertImage(Png(10, 5, SKColors.Green), new(-20, -10));
        Assert.Equal((88, 26), (session.Width, session.Height));
        session.MoveImage(rightId, new(24, 14));
        Assert.Equal((40, 26), (session.Width, session.Height));
        var leftImage = session.Core.Annotations.OfType<ImageAnnotation>().Single(image => image.Id != rightId);
        session.Core.Select(leftImage);
        session.DeleteSelected();
        Assert.Equal((20, 16), (session.Width, session.Height));
        Assert.Equal(new SKPoint(4, 4), session.Core.Annotations.Single().StartPoint);
        session.Undo();
        Assert.Equal((40, 26), (session.Width, session.Height));
        session.Redo();
        session.InsertImage(Png(3, 3, SKColors.Yellow), new(21, 0));
        Assert.Equal((24, 16), (session.Width, session.Height));
    }

    // 가장 바깥 사진을 삭제하면 원본으로 축소되고 한 번의 이력으로 사진·좌표까지 복원됩니다.
    [Fact]
    public void DeletingOuterImageFitsCanvasInOneHistoryStep()
    {
        using var session = new ShareXEditorSession(Png(20, 16, SKColors.Transparent));
        session.InsertImage(Png(8, 6, SKColors.Blue), new(-25, 30));
        var before = session.RenderPng();
        var id = session.Core.SelectedAnnotation!.Id;
        session.DeleteSelected();
        Assert.Empty(session.Core.Annotations);
        Assert.Equal((20, 16), (session.Width, session.Height));
        Assert.Null(session.Core.SelectedAnnotation);
        session.Undo();
        Assert.Equal(before, session.RenderPng());
        Assert.Equal(id, session.Core.SelectedAnnotation!.Id);
        session.Redo();
        Assert.Equal((20, 16), (session.Width, session.Height));
        session.InsertImage(Png(3, 3, SKColors.Green), new(22, 0));
        Assert.Equal((25, 16), (session.Width, session.Height));
    }

    // 드래그 가이드와 이동 확정이 같은 바운드를 사용하고 조회는 문서와 이력을 바꾸지 않습니다.
    [Fact]
    public void PreviewBoundsMatchCommitWithoutMutation()
    {
        using var session = new ShareXEditorSession(Png(20, 16, SKColors.Red));
        session.InsertImage(Png(8, 6, SKColors.Blue), new(-30, -20));
        var id = session.Core.SelectedAnnotation!.Id;
        var revision = session.Revision;
        var expected = session.GetImageCompositionBounds(new SKRect(34, 24, 42, 30), id);
        Assert.Equal(new SKRect(30, 20, 50, 36), expected);
        Assert.Equal(revision, session.Revision);
        var offset = session.MoveImage(id, new(34, 24));
        Assert.Equal(new SKPoint(-expected.Left, -expected.Top), offset);
        Assert.Equal(((int)expected.Width, (int)expected.Height), (session.Width, session.Height));
    }

    // 이미지 손잡이 축소와 자동 캔버스 축소를 한 번의 실행 취소로 되돌립니다.
    [Fact]
    public void ResizingImageFitsCanvasInSinglePointerHistory()
    {
        using var session = new ShareXEditorSession(Png(80, 80, SKColors.Red));
        session.InsertImage(Png(60, 40, SKColors.Blue), new(70, 10));
        var image = Assert.IsType<ImageAnnotation>(session.Core.SelectedAnnotation);
        var before = session.RenderPng();
        session.SelectTool("Select");
        session.Core.Select(image);
        session.PointerPressed(image.EndPoint);
        session.PointerMoved(new(105, 35));
        session.PointerReleased(new(105, 35));
        var bounds = session.Core.SelectedAnnotation!.GetBounds();
        Assert.Equal((int)Math.Ceiling(Math.Max(80, bounds.Right)), session.Width);
        Assert.True(session.Width < 130);
        var after = session.RenderPng();
        session.Undo();
        Assert.Equal(before, session.RenderPng());
        Assert.Equal((130, 80), (session.Width, session.Height));
        session.Redo();
        Assert.Equal(after, session.RenderPng());
    }

    // 사진 밖에 그린 주석은 사진을 옮긴 뒤에도 잘리지 않도록 현재 표시 영역을 보존합니다.
    [Fact]
    public void VisibleAnnotationsSurviveAutomaticFit()
    {
        using var session = new ShareXEditorSession(Png(20, 16, SKColors.Red));
        session.InsertImage(Png(8, 6, SKColors.Blue), new(40, 0));
        var id = session.Core.SelectedAnnotation!.Id;
        session.Core.AddAnnotation(new RectangleAnnotation { StartPoint = new(30, 2), EndPoint = new(36, 8) });
        session.MoveImage(id, new(2, 2));
        Assert.Equal((40, 16), (session.Width, session.Height));
        Assert.Equal(2, session.Core.Annotations.Count);
        using var rendered = session.Render();
        Assert.True(rendered.GetPixel(36, 5).Alpha > 0);
    }

    // 작은 단색 또는 투명 사진을 생성해 원본 영역 보존과 합성 픽셀을 검사합니다.
    private static byte[] Png(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
