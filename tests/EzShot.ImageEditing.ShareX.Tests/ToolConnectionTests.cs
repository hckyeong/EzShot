using System.Security.Cryptography;
using EzShot.ImageEditing.ShareX;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class ToolConnectionTests
{
    // UI에서 사용하는 모든 주석 도구를 실제 입력·합성·실행 취소·다시 실행 경로로 검사합니다.
    [Theory]
    [InlineData("Pen")]
    [InlineData("Rectangle")]
    [InlineData("Ellipse")]
    [InlineData("Line")]
    [InlineData("Arrow")]
    [InlineData("Text")]
    [InlineData("SpeechBalloon")]
    [InlineData("Step")]
    [InlineData("Image")]
    [InlineData("Emoji")]
    [InlineData("Cursor")]
    [InlineData("Highlight")]
    [InlineData("SmartEraser")]
    [InlineData("Blur")]
    [InlineData("Pixelate")]
    [InlineData("Magnify")]
    [InlineData("Spotlight")]
    public void AnnotationToolsChangePixelsAndRoundTripThroughHistory(string tool)
    {
        var original = CreateFixture();
        var originalHash = SHA256.HashData(original);
        using var session = new ShareXEditorSession(original);
        var baseline = session.RenderPng();
        session.SelectTool(tool);
        if (tool is "Text" or "SpeechBalloon") session.SetOption(tool + ".text", "한글 입력 확인");
        if (tool == "Image") session.InsertImage(original);
        else
        {
            session.PointerPressed(new SKPoint(12, 12));
            session.PointerMoved(new SKPoint(36, 28));
            session.PointerMoved(new SKPoint(84, 70));
            session.PointerReleased(new SKPoint(84, 70));
        }

        Assert.Single(session.Core.Annotations);
        var edited = session.RenderPng();
        Assert.False(baseline.AsSpan().SequenceEqual(edited));
        session.Undo();
        Assert.Empty(session.Core.Annotations);
        Assert.Equal(baseline, session.RenderPng());
        session.Redo();
        Assert.Single(session.Core.Annotations);
        Assert.Equal(edited, session.RenderPng());
        Assert.Equal(originalHash, SHA256.HashData(original));
    }

    // UI의 즉시 변형과 배경 명령도 주석을 합성하고 하나의 실행 취소로 되돌립니다.
    [Theory]
    [InlineData("Rotate")]
    [InlineData("Flip")]
    [InlineData("Resize")]
    [InlineData("CanvasSize")]
    [InlineData("AutoCrop")]
    [InlineData("Background")]
    [InlineData("Padding")]
    [InlineData("RoundedCorners")]
    [InlineData("Shadow")]
    public void ImageCommandsChangePixelsAndRestoreAnnotations(string command)
    {
        using var session = new ShareXEditorSession(CreateFixture());
        session.SelectTool("Rectangle");
        session.PointerPressed(new SKPoint(22, 22));
        session.PointerReleased(new SKPoint(40, 40));
        var before = session.RenderPng();
        session.SelectTool(command);
        session.SetOption("Resize.width", 64);
        session.SetOption("Resize.height", 48);
        session.SetOption("CanvasSize.width", 150);
        session.SetOption("CanvasSize.height", 110);
        session.SetOption("RoundedCorners.radius", 40);
        session.SetOption("Background.color", "#FF0000FF");
        Assert.True(session.Execute(command));
        Assert.Empty(session.Core.Annotations);
        var after = session.RenderPng();
        Assert.False(before.AsSpan().SequenceEqual(after));
        session.Undo();
        Assert.Single(session.Core.Annotations);
        Assert.Equal(before, session.RenderPng());
        session.Redo();
        Assert.Empty(session.Core.Annotations);
        Assert.Equal(after, session.RenderPng());
    }

    // 경계와 투명 여백이 있어 가림·삽입·자동 자르기·배경 효과를 구분할 수 있는 원본을 만듭니다.
    private static byte[] CreateFixture()
    {
        using var bitmap = new SKBitmap(128, 96);
        for (var y = 0; y < bitmap.Height; y++)
            for (var x = 0; x < bitmap.Width; x++)
                bitmap.SetPixel(x, y, x < 8 || y < 8 || x >= 120 || y >= 88 ? SKColors.Transparent :
                    new SKColor((byte)(x * 2), (byte)(y * 2), (byte)(((x / 4 + y / 4) % 2) * 255)));
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
