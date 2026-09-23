using EzShot.ImageEditing.ShareX.Rendering;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests.Rendering;

public sealed class ShareXSceneRendererTransientAnnotationTests
{
    /// <summary>효과 종류별로 경계 크기와 역방향 및 소수 시작 좌표를 조합합니다.</summary>
    public static IEnumerable<object[]> EffectRegions()
    {
        foreach (string kind in new[] { "Blur", "Pixelate", "Highlight", "Magnify" })
        foreach (var size in new[] { (0f, 0f), (0.2f, 0.2f), (0.99f, 0.99f), (1f, 1f),
            (0.2f, 12f), (12f, 0.2f), (0f, 12f), (12f, 0f), (13.5f, 11.25f) })
        foreach (bool reverse in new[] { false, true })
        foreach (float start in new[] { 8f, 8.75f })
            yield return [kind, size.Item1, size.Item2, reverse, start];
    }

    /// <summary>미세 영역은 원본을 보존하고 유효 영역은 원본 효과 계산과 같은 픽셀을 생성하는지 검사합니다.</summary>
    [Theory]
    [MemberData(nameof(EffectRegions))]
    public void EffectRegionsMatchUpstreamPixels(string kind, float width, float height, bool reverse, float start)
    {
        using var source = CreateSource();
        SKColor[] before = source.Pixels;
        using var effect = CreateEffect(kind);
        var first = new SKPoint(start, start);
        var second = new SKPoint(start + width, start + height);
        effect.StartPoint = reverse ? second : first;
        effect.EndPoint = reverse ? first : second;
        var originalBounds = effect.GetBounds();

        using var expected = source.Copy();
        using var originalEffect = (BaseEffectAnnotation)effect.Clone();
        originalEffect.UpdateEffect(source);
        if (width >= 1 && height >= 1)
        {
            Assert.NotNull(originalEffect.EffectBitmap);
            using var canvas = new SKCanvas(expected);
            canvas.DrawBitmap(originalEffect.EffectBitmap, originalBounds);
            canvas.Flush();
        }
        else
        {
            Assert.Null(originalEffect.EffectBitmap);
        }

        using var actual = ShareXSceneRenderer.Render(source, [effect]);
        using var png = actual.Encode(SKEncodedImageFormat.Png, 100);
        using var decoded = SKBitmap.Decode(png);
        Assert.Equal(expected.Pixels, actual.Pixels);
        Assert.Equal(expected.Pixels, decoded.Pixels);
        Assert.Equal(before, source.Pixels);
        Assert.Equal(originalBounds, effect.GetBounds());
        Assert.Null(effect.EffectBitmap);
    }

    /// <summary>잘라내기 선택 주석은 다른 영구 주석과 함께 있어도 저장 PNG에 합성되지 않는지 검사합니다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectionOnlyAnnotationsDoNotChangePng(bool withPermanentAnnotation)
    {
        using var source = CreateSource();
        SKColor[] before = source.Pixels;
        var permanent = new RectangleAnnotation { StartPoint = new(2, 2), EndPoint = new(14, 14),
            FillColor = "#FF0000", StrokeWidth = 0 };
        Annotation[] baseline = withPermanentAnnotation ? [permanent] : [];
        var crop = new CropAnnotation { StartPoint = new(4.75f, 4.75f), EndPoint = new(24.25f, 24.25f), IsSelected = true };
        var cutOut = new CutOutAnnotation { StartPoint = new(26.25f, 26.25f), EndPoint = new(6.75f, 6.75f), IsSelected = true };
        using var expected = ShareXSceneRenderer.Render(source, baseline);
        using var actual = ShareXSceneRenderer.Render(source, [crop, .. baseline, cutOut]);
        using var png = actual.Encode(SKEncodedImageFormat.Png, 100);
        using var decoded = SKBitmap.Decode(png);
        Assert.Equal(expected.Pixels, decoded.Pixels);
        Assert.Equal(before, source.Pixels);
    }

    /// <summary>유한하지 않은 영역이나 정규화되지 않은 역방향 사각형을 유효 픽셀로 처리하지 않는지 검사합니다.</summary>
    [Theory]
    [InlineData(float.NaN, 0, 2, 2)]
    [InlineData(0, float.NegativeInfinity, 2, 2)]
    [InlineData(0, 0, float.PositiveInfinity, 2)]
    [InlineData(0, 0, 2, float.NaN)]
    [InlineData(-float.MaxValue, 0, float.MaxValue, 2)]
    [InlineData(2, 2, 0, 0)]
    public void InvalidRegionsHaveNoRenderablePixels(float left, float top, float right, float bottom)
    {
        Assert.False(EffectRegionValidation.HasRenderablePixels(new SKRect(left, top, right, bottom)));
    }

    /// <summary>유효한 영역에서 실제 효과 생성이 실패하면 기존 예외가 유지되는지 검사합니다.</summary>
    [Fact]
    public void ValidRegionWithoutEffectBitmapStillThrows()
    {
        using var source = CreateSource();
        using var effect = new MissingBitmapEffect { StartPoint = new(1, 1), EndPoint = new(2, 2) };
        Assert.Throws<InvalidOperationException>(() => ShareXSceneRenderer.Render(source, [effect]));
    }

    /// <summary>선택 전용으로 명시하지 않은 미지원 주석의 예외가 유지되는지 검사합니다.</summary>
    [Fact]
    public void UnknownAnnotationStillThrows()
    {
        using var source = CreateSource();
        Assert.Throws<NotSupportedException>(() => ShareXSceneRenderer.Render(source, [new UnknownAnnotation()]));
    }

    /// <summary>원본 구현이 비트맵을 만들지 않는 실패 경로를 재현합니다.</summary>
    private sealed class MissingBitmapEffect : BaseEffectAnnotation { }

    private sealed class UnknownAnnotation : Annotation
    {
        public override AnnotationCategory Category => AnnotationCategory.Effects;

        /// <summary>미지원 주석 검사에서는 선택 적중을 사용하지 않습니다.</summary>
        public override bool HitTest(SKPoint point, float tolerance = 10) => false;
    }

    /// <summary>검증할 원본 효과 종류를 생성합니다.</summary>
    private static BaseEffectAnnotation CreateEffect(string kind)
    {
        return kind switch
        {
            "Blur" => new BlurAnnotation(),
            "Pixelate" => new PixelateAnnotation(),
            "Highlight" => new HighlightAnnotation(),
            "Magnify" => new MagnifyAnnotation { Amount = 200 },
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
    }

    /// <summary>원본 보존과 효과 픽셀 비교에 사용할 불투명 체크무늬를 생성합니다.</summary>
    private static SKBitmap CreateSource()
    {
        var bitmap = new SKBitmap(32, 32, SKColorType.Bgra8888, SKAlphaType.Premul);
        for (int y = 0; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
                bitmap.SetPixel(x, y, (x + y) % 2 == 0 ? SKColors.White : SKColors.Black);
        return bitmap;
    }
}
