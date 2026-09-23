using EzShot.ImageEditing.ShareX.Rendering;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests.Rendering;

public sealed class ImageMovePreviewTests
{
    /// <summary>같은 Z 순서, 스포트라이트, 원본 기반 효과를 분리해도 원래 장면의 픽셀을 보존합니다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SplitLayersPreserveScene(bool effectAbove)
    {
        using var source = CreateSource();
        using var moving = CreateImage();
        var lower = new RectangleAnnotation { StartPoint = new(0, 0), EndPoint = new(80, 80), FillColor = "#FF0000", StrokeWidth = 0 };
        var upper = new RectangleAnnotation { StartPoint = new(60, 60), EndPoint = new(90, 90), FillColor = "#0000FF", StrokeWidth = 0 };
        using var effect = new PixelateAnnotation { StartPoint = new(45, 45), EndPoint = new(85, 85), Amount = 8 };
        var spotlight = new SpotlightAnnotation { StartPoint = new(10, 10), EndPoint = new(80, 80), DarkenOpacity = 90 };
        Annotation[] annotations = effectAbove ? [lower, moving, upper, effect, spotlight] : [lower, effect, moving, upper, spotlight];
        using var expected = ShareXSceneRenderer.Render(source, annotations);
        using var layers = ShareXSceneRenderer.CreateImageMovePreview(source, annotations, moving.Id, new(0, 0, 100, 100), 1024 * 1024);
        using var actual = Compose(layers, 0, 0);
        Assert.Equal(1, layers.PixelScale);
        Assert.Equal(expected.Bytes, actual.Bytes);
    }

    /// <summary>이동 레이어 재배치가 원래 자리에 잔상을 남기지 않고 회전과 그림자를 보존합니다.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(35, true)]
    public void TranslationReusesPixelsWithoutGhosts(float angle, bool shadow)
    {
        using var source = CreateSource();
        using var moving = CreateImage();
        moving.RotationAngle = angle;
        moving.ShadowEnabled = shadow;
        moving.ShadowBlurRadius = 8;
        moving.ShadowOffsetX = -5;
        moving.ShadowOffsetY = 8;
        using var layers = ShareXSceneRenderer.CreateImageMovePreview(source, [moving], moving.Id, new(0, 0, 100, 100), 1024 * 1024);
        byte[] pixels = layers.Moving.Bytes;
        moving.StartPoint += new SKPoint(15, -10);
        moving.EndPoint += new SKPoint(15, -10);
        using var expected = ShareXSceneRenderer.Render(source, [moving]);
        using var actual = Compose(layers, 15, -10);
        // 별도 투명 레이어 합성의 정수 알파 반올림 차이만 허용합니다.
        byte[] expectedBytes = expected.Bytes, actualBytes = actual.Bytes;
        Assert.Equal(expectedBytes.Length, actualBytes.Length);
        for (int i = 0; i < expectedBytes.Length; i++) Assert.InRange(Math.Abs(expectedBytes[i] - actualBytes[i]), 0, 1);
        Assert.Equal(pixels, layers.Moving.Bytes);
    }

    /// <summary>큰 원본의 좁은 표시 예산에서도 전체 크기 버퍼 없이 지정된 상한 안에 준비합니다.</summary>
    [Fact]
    public void BudgetLimitsAllAllocatedLayers()
    {
        using var source = new SKBitmap(7680, 4320, SKColorType.Bgra8888, SKAlphaType.Premul);
        source.Erase(SKColors.White);
        using var moving = CreateImage();
        moving.EndPoint = new(6000, 3000);
        var upper = new RectangleAnnotation { StartPoint = new(20, 20), EndPoint = new(60, 60) };
        const long budget = 1024 * 1024;
        using var layers = ShareXSceneRenderer.CreateImageMovePreview(source, [moving, upper], moving.Id,
            new(0, 0, source.Width, source.Height), budget);
        Assert.InRange(layers.ByteCount, 1, budget);
        Assert.InRange(layers.PixelScale, 0.001f, 0.99f);
        Assert.True(layers.Below.Width < source.Width);
        Assert.NotNull(layers.Above);
        var spotlight = new SpotlightAnnotation { StartPoint = new(0, 0), EndPoint = new(100, 100), BlurAmount = 10 };
        Assert.Throws<ArgumentOutOfRangeException>(() => ShareXSceneRenderer.CreateImageMovePreview(source, [moving, spotlight], moving.Id,
            new(0, 0, source.Width, source.Height), budget));
    }

    /// <summary>부분 영역 표시와 원본 해제가 서로 다른 소유 비트맵의 수명을 침범하지 않습니다.</summary>
    [Fact]
    public void RegionPixelsAreIndependentOfSourceLifetime()
    {
        var source = CreateSource();
        var moving = CreateImage();
        using var full = ShareXSceneRenderer.Render(source, [moving]);
        using var layers = ShareXSceneRenderer.CreateImageMovePreview(source, [moving], moving.Id, new(20, 25, 80, 90), 1024 * 1024);
        source.Dispose();
        moving.Dispose();
        using var actual = Compose(layers, 0, 0);
        for (int y = 0; y < actual.Height; y++)
            for (int x = 0; x < actual.Width; x++) Assert.Equal(full.GetPixel(x + 20, y + 25), actual.GetPixel(x, y));
        layers.Dispose();
        layers.Dispose();
    }

    /// <summary>손상된 이동 경계와 지나치게 작은 예산을 할당 전에 거부합니다.</summary>
    [Fact]
    public void InvalidBoundsAndBudgetAreRejected()
    {
        using var source = CreateSource();
        using var moving = CreateImage();
        Assert.Throws<ArgumentOutOfRangeException>(() => ShareXSceneRenderer.CreateImageMovePreview(source, [moving], moving.Id, new(0, 0, 100, 100), 1));
        moving.RotationAngle = float.NaN;
        Assert.Throws<ArgumentException>(() => ShareXSceneRenderer.CreateImageMovePreview(source, [moving], moving.Id, new(0, 0, 100, 100), 1024 * 1024));
    }

    /// <summary>원본 좌표에서 레이어를 합쳐 기준 렌더와 비교할 비트맵을 만듭니다.</summary>
    private static SKBitmap Compose(ImageMovePreviewLayers layers, float dx, float dy)
    {
        var result = new SKBitmap(layers.Region.Width, layers.Region.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(layers.Below, 0, 0);
        canvas.DrawBitmap(layers.Moving, layers.MovingBounds.Left - layers.Region.Left + dx, layers.MovingBounds.Top - layers.Region.Top + dy);
        if (layers.Above != null) canvas.DrawBitmap(layers.Above, 0, 0);
        canvas.Flush();
        return result;
    }

    /// <summary>효과의 원본 의존성을 확인할 교차 색상 원본을 생성합니다.</summary>
    private static SKBitmap CreateSource()
    {
        var bitmap = new SKBitmap(100, 100, SKColorType.Bgra8888, SKAlphaType.Premul);
        for (int y = 0; y < 100; y++)
            for (int x = 0; x < 100; x++) bitmap.SetPixel(x, y, (x + y) % 2 == 0 ? SKColors.White : SKColors.Yellow);
        return bitmap;
    }

    /// <summary>반투명 가장자리와 비정수 배율을 가진 이미지 주석을 생성합니다.</summary>
    private static ImageAnnotation CreateImage()
    {
        var bitmap = new SKBitmap(17, 19, SKColorType.Bgra8888, SKAlphaType.Premul);
        bitmap.Erase(new SKColor(0, 170, 90, 160));
        var annotation = new ImageAnnotation();
        annotation.SetImage(bitmap);
        annotation.StartPoint = new(25, 25);
        annotation.EndPoint = new(65, 68);
        return annotation;
    }
}
