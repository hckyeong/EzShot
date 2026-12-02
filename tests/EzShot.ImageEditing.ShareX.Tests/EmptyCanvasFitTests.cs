using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class EmptyCanvasFitTests
{
    // 빈 작업에서 단일 사진을 어느 방향으로 옮겨도 사진 크기와 픽셀이 유지됩니다.
    [Theory]
    [InlineData(30, 25)]
    [InlineData(-30, -25)]
    [InlineData(-30, 25)]
    [InlineData(30, -25)]
    [InlineData(30.25f, -25.5f)]
    [InlineData(-30.75f, 25.125f)]
    public void SingleImageMoveKeepsTightCanvas(float x, float y)
    {
        using var session = Empty();
        session.InsertImage(Png(20, 16, SKColors.Blue), new(0, 0));
        var id = session.Core.SelectedAnnotation!.Id;
        var before = session.RenderPng();
        var preview = session.GetImageCompositionBounds(new SKRect(x, y, x + 20, y + 16), id);
        Assert.Equal(new SKRect(x, y, x + 20, y + 16), preview);
        Assert.Equal(new SKPoint(-x, -y), session.MoveImage(id, new(x, y)));
        Assert.Equal((20, 16), (session.Width, session.Height));
        Assert.Equal(SKRect.Empty, session.Core.SourceContentBounds);
        Assert.Equal(before, session.RenderPng());
        session.Undo();
        Assert.Equal(before, session.RenderPng());
        session.Redo();
        Assert.Equal(before, session.RenderPng());
        Assert.Equal(SKRect.Empty, session.Core.SourceContentBounds);
    }

    // 사진 묶음의 합집합이 축소·이동하며 마지막 삭제와 다시 붙여넣기도 낡은 영역을 남기지 않습니다.
    [Fact]
    public void ImageGroupFitsAfterMoveDeleteUndoAndRepaste()
    {
        using var session = Empty();
        session.InsertImage(Png(20, 16, SKColors.Blue), new(0, 0));
        var first = session.Core.SelectedAnnotation!.Id;
        session.InsertImage(Png(10, 8, SKColors.Red), new(40, -10));
        var second = session.Core.SelectedAnnotation!.Id;
        Assert.Equal((50, 26), (session.Width, session.Height));
        session.MoveImage(first, new(30, 0));
        Assert.Equal((20, 16), (session.Width, session.Height));
        Assert.Equal(new SKPoint(10, 0), session.Core.Annotations.Single(a => a.Id == second).StartPoint);
        session.DeleteSelected();
        Assert.Equal((10, 8), (session.Width, session.Height));
        session.Undo();
        Assert.Equal((20, 16), (session.Width, session.Height));
        session.Redo();
        session.Core.Select(session.Core.Annotations.Single());
        session.DeleteSelected();
        Assert.Empty(session.Core.Annotations);
        Assert.Equal(SKRect.Empty, session.Core.SourceContentBounds);
        session.InsertImage(Png(7, 9, SKColors.Green), new(100, 100));
        Assert.Equal((7, 9), (session.Width, session.Height));
        Assert.Equal(new SKPoint(0, 0), session.Core.SelectedAnnotation!.StartPoint);
    }

    // 직접 늘린 여백·테두리·배경은 고정 원본이 되어 다른 사진을 옮겨도 제거되지 않습니다.
    [Theory]
    [InlineData("expand")]
    [InlineData("Padding")]
    [InlineData("Shadow")]
    [InlineData("Background")]
    public void IntentionalCanvasEditsRemainFixed(string operation)
    {
        using var session = Empty();
        session.InsertImage(Png(20, 16, SKColors.Blue), new(0, 0));
        if (operation == "expand") Assert.True(session.ExpandCanvas(5, 6, 7, 8));
        else Assert.True(session.Execute(operation));
        var retained = new SKRect(0, 0, session.Width, session.Height);
        Assert.Equal(retained, session.Core.SourceContentBounds);
        session.InsertImage(Png(4, 4, SKColors.Red), new(session.Width + 30, 0));
        session.MoveImage(session.Core.SelectedAnnotation!.Id, new(2, 2));
        Assert.Equal(((int)retained.Width, (int)retained.Height), (session.Width, session.Height));
        Assert.Equal(retained, session.Core.SourceContentBounds);
    }

    // 투명 파일 자체는 원본 크기를 유지하고 빈 작업을 초기화하면 자동 맞춤으로 복귀합니다.
    [Fact]
    public void ImportedTransparencyAndCommittedEditsKeepTheirBounds()
    {
        var png = Png(20, 16, SKColors.Transparent);
        using var imported = new ShareXEditorSession(png);
        Assert.Equal(new SKRect(0, 0, 20, 16), imported.Core.SourceContentBounds);
        using var restored = new ShareXEditorSession(png, Png(30, 26, SKColors.Blue), true);
        Assert.Equal(new SKRect(0, 0, 30, 26), restored.Core.SourceContentBounds);
        restored.Reset();
        Assert.Equal(new SKRect(0, 0, 20, 16), restored.Core.SourceContentBounds);
        Assert.True(restored.IsAwaitingFirstImage);
        restored.InsertImage(Png(7, 9, SKColors.Red), new(50, 50));
        Assert.Equal((7, 9), (restored.Width, restored.Height));
    }

    // 원본 픽셀이 없는 작업만 첫 이미지 자동 맞춤을 허용해 생성합니다.
    private static ShareXEditorSession Empty() => new(Png(20, 16, SKColors.Transparent), null, true);

    // 독립된 단색 이미지를 만들어 바운드와 픽셀 보존을 검사합니다.
    private static byte[] Png(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
