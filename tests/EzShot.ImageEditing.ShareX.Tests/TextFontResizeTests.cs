using EzShot.ImageEditing.ShareX;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class TextFontResizeTests
{
    // 확정 텍스트의 크기를 다시 바꿀 때 잘림 없이 새 경계와 픽셀을 만들고 한 번에 복원합니다.
    [Theory]
    [InlineData(12d)]
    [InlineData(48d)]
    public void SelectedFontSizeRefitsTextAndRestoresWithUndo(double size)
    {
        using var bitmap = new SKBitmap(640, 480);
        bitmap.Erase(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var session = new ShareXEditorSession(data.ToArray());
        session.CommitText(new SKPoint(20, 25), "크기 변경\n두 번째 줄");
        var original = Assert.IsType<TextAnnotation>(Assert.Single(session.Core.Annotations));
        var originalBounds = original.GetBounds();
        var originalPixels = session.RenderPng();
        session.Core.Select(original);
        session.SetOption("fontSize", size);
        var resized = Assert.IsType<TextAnnotation>(session.Core.SelectedAnnotation);
        Assert.Equal((float)size, resized.FontSize);
        Assert.Equal(original.Id, resized.Id);
        Assert.Equal(original.Text, resized.Text);
        Assert.Equal(original.StartPoint, resized.StartPoint);
        Assert.Equal(original.FontFamily, resized.FontFamily);
        Assert.Equal(original.IsBold, resized.IsBold);
        Assert.True(size > 24 ? resized.GetBounds().Width > originalBounds.Width : resized.GetBounds().Width < originalBounds.Width);
        Assert.True(size > 24 ? resized.GetBounds().Height > originalBounds.Height : resized.GetBounds().Height < originalBounds.Height);
        var resizedPixels = session.RenderPng();
        using var reference = new ShareXEditorSession(data.ToArray());
        reference.SetOption("fontSize", size);
        reference.CommitText(new SKPoint(20, 25), original.Text);
        Assert.Equal(reference.RenderPng(), resizedPixels);
        session.Undo();
        Assert.Equal(originalPixels, session.RenderPng());
        Assert.Equal(originalBounds, Assert.Single(session.Core.Annotations).GetBounds());
        session.Redo();
        Assert.Equal(resizedPixels, session.RenderPng());
    }
}
