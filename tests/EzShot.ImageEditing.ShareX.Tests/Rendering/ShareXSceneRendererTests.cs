using EzShot.ImageEditing.ShareX.Rendering;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests.Rendering;

public sealed class ShareXSceneRendererTests
{
    /// <summary>모든 영구 주석이 실제 이미지 픽셀을 바꾸고 원본은 보존하는지 검사합니다.</summary>
    [Theory]
    [InlineData("Rectangle")]
    [InlineData("Ellipse")]
    [InlineData("Line")]
    [InlineData("Freehand")]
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
    public void EveryAnnotationChangesPixelsWithoutMutatingSource(string kind)
    {
        using var source = Checkerboard();
        byte[] before = source.Bytes;
        Annotation annotation = CreateAnnotation(kind);
        try
        {
            using var result = ShareXSceneRenderer.Render(source, [annotation]);
            Assert.NotEqual(before, result.Bytes);
            Assert.Equal(before, source.Bytes);
            Assert.Equal(source.Info.Size, result.Info.Size);
        }
        finally { (annotation as IDisposable)?.Dispose(); }
    }

    /// <summary>주석의 겹침은 목록 순서보다 Z 순서를 우선하고 선택 상태는 저장에 포함하지 않는지 검사합니다.</summary>
    [Fact]
    public void ZOrderAndSelectionProduceExpectedPixels()
    {
        using var source = Solid(SKColors.White);
        var red = new RectangleAnnotation { StartPoint = new(10, 10), EndPoint = new(80, 80), FillColor = "#FF0000", StrokeWidth = 0, ZIndex = 2 };
        var blue = new RectangleAnnotation { StartPoint = new(20, 20), EndPoint = new(90, 90), FillColor = "#0000FF", StrokeWidth = 0, ZIndex = 1 };
        using var normal = ShareXSceneRenderer.Render(source, [red, blue]);
        red.IsSelected = true;
        blue.IsSelected = true;
        using var selected = ShareXSceneRenderer.Render(source, [red, blue]);
        Assert.Equal(SKColors.Red, normal.GetPixel(40, 40));
        Assert.Equal(SKColors.Blue, normal.GetPixel(85, 85));
        Assert.Equal(normal.Bytes, selected.Bytes);
    }

    /// <summary>반투명 채우기와 회전을 적용한 도형의 안팎 픽셀을 검사합니다.</summary>
    [Fact]
    public void RotationAndAlphaAreComposited()
    {
        using var source = Solid(SKColors.White);
        var rectangle = new RectangleAnnotation { StartPoint = new(20, 40), EndPoint = new(80, 60),
            FillColor = "#80FF0000", StrokeWidth = 0, RotationAngle = 90 };
        using var result = ShareXSceneRenderer.Render(source, [rectangle]);
        SKColor center = result.GetPixel(50, 25);
        Assert.Equal((byte)255, center.Red);
        Assert.InRange(center.Green, (byte)126, (byte)128);
        Assert.Equal(SKColors.White, result.GetPixel(25, 50));
    }

    /// <summary>PNG로 인코딩한 결과와 공통 합성 미리보기의 모든 픽셀이 같은지 검사합니다.</summary>
    [Fact]
    public void PngRoundTripMatchesPreview()
    {
        using var source = Checkerboard();
        using var result = ShareXSceneRenderer.Render(source, [CreateAnnotation("Text"), CreateAnnotation("Arrow")]);
        using var encoded = result.Encode(SKEncodedImageFormat.Png, 100);
        using var decoded = SKBitmap.Decode(encoded);
        Assert.Equal(result.Pixels, decoded.Pixels);
    }

    /// <summary>여러 스포트라이트 구멍은 합집합이며 도형보다 아래에서 한 번만 어두워지는지 검사합니다.</summary>
    [Fact]
    public void SpotlightsCombineHolesBelowAnnotations()
    {
        using var source = Solid(SKColors.White);
        var first = new SpotlightAnnotation { StartPoint = new(10, 10), EndPoint = new(40, 40), DarkenOpacity = 128 };
        var second = new SpotlightAnnotation { StartPoint = new(30, 30), EndPoint = new(60, 60), DarkenOpacity = 128 };
        var red = new RectangleAnnotation { StartPoint = new(70, 70), EndPoint = new(90, 90), FillColor = "#FF0000", StrokeWidth = 0 };
        using var result = ShareXSceneRenderer.Render(source, [first, red, second]);
        Assert.Equal(SKColors.White, result.GetPixel(20, 20));
        Assert.Equal(SKColors.White, result.GetPixel(50, 50));
        Assert.Equal(SKColors.White, result.GetPixel(35, 35));
        Assert.Equal(new SKColor(127, 127, 127), result.GetPixel(5, 5));
        Assert.Equal(SKColors.Red, result.GetPixel(80, 80));
    }

    /// <summary>효과는 원본에서 계산되고 상위 도형 또는 모델의 효과 캐시를 변경하지 않는지 검사합니다.</summary>
    [Fact]
    public void EffectsReadSourceAndDoNotMutateModelCache()
    {
        using var source = Solid(SKColors.White);
        var rectangle = new RectangleAnnotation { StartPoint = new(10, 10), EndPoint = new(90, 90), FillColor = "#FF0000", StrokeWidth = 0 };
        using var blur = new BlurAnnotation { StartPoint = new(20, 20), EndPoint = new(80, 80), Amount = 8, ZIndex = 2 };
        using var result = ShareXSceneRenderer.Render(source, [rectangle, blur]);
        Assert.Equal(SKColors.White, result.GetPixel(50, 50));
        Assert.Null(blur.EffectBitmap);
    }

    /// <summary>화살표 스타일과 곡선 조합을 빠짐없이 실제 픽셀로 렌더링하는지 검사합니다.</summary>
    [Theory]
    [InlineData(ArrowStyle.Classic)]
    [InlineData(ArrowStyle.Modern)]
    [InlineData(ArrowStyle.Double)]
    [InlineData(ArrowStyle.Basic)]
    [InlineData(ArrowStyle.Line)]
    public void ArrowStylesHaveVisibleHeadsAndCurves(ArrowStyle style)
    {
        using var source = Solid(SKColors.White);
        var arrow = new ArrowAnnotation { StartPoint = new(10, 50), EndPoint = new(85, 50), Style = style, StrokeWidth = 5 };
        using var straight = ShareXSceneRenderer.Render(source, [arrow]);
        Assert.NotEqual(SKColors.White, straight.GetPixel(85, 50));
        arrow.CurvePoint = new SKPoint(50, 20);
        arrow.CurvePointActivated = true;
        using var curved = ShareXSceneRenderer.Render(source, [arrow]);
        // 원본은 모던 화살표에만 곡선을 허용하지 않습니다.
        if (style == ArrowStyle.Modern) Assert.Equal(straight.Bytes, curved.Bytes);
        else Assert.NotEqual(straight.Bytes, curved.Bytes);
    }

    /// <summary>원본 가장자리 채우기 모드가 각 열의 색을 영역 끝까지 확장하는지 검사합니다.</summary>
    [Fact]
    public void SmartEraserStretchesEdgeColors()
    {
        using var source = Solid(SKColors.White);
        var eraser = new SmartEraserAnnotation { StartPoint = new(10, 10), EndPoint = new(90, 90),
            FillMode = SmartEraserFillMode.StretchVertically, EdgePixels = [0xFFFF0000, 0xFF0000FF] };
        using var result = ShareXSceneRenderer.Render(source, [eraser]);
        Assert.Equal(SKColors.Red, result.GetPixel(20, 80));
        Assert.Equal(SKColors.Blue, result.GetPixel(80, 20));
    }

    /// <summary>한글 이모지 선택이 투명 여백과 색상 픽셀이 있는 비트맵을 만드는지 검사합니다.</summary>
    [Theory]
    [InlineData("미소")]
    [InlineData("확인")]
    [InlineData("주의")]
    [InlineData("별")]
    public void EmojiContainsColorAndTransparency(string name)
    {
        using var bitmap = ShareXStickerRenderer.CreateEmojiBitmap(name, 100);
        Assert.Contains(bitmap.Pixels, pixel => pixel.Alpha == 0);
        Assert.Contains(bitmap.Pixels, pixel => pixel.Alpha > 100 && (pixel.Red != pixel.Green || pixel.Green != pixel.Blue));
    }

    /// <summary>Windows 표준 커서 세 종류가 화면 접근 없이 투명 비트맵으로 생성되는지 검사합니다.</summary>
    [Theory]
    [InlineData("화살표")]
    [InlineData("손 모양")]
    [InlineData("텍스트 커서")]
    public void SystemCursorContainsVisibleAndTransparentPixels(string name)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var bitmap = ShareXStickerRenderer.CreateCursorBitmap(name, 64);
        Assert.Contains(bitmap.Pixels, pixel => pixel.Alpha == 0);
        Assert.Contains(bitmap.Pixels, pixel => pixel.Alpha > 0);
    }

    /// <summary>종류별 최소 유효 주석을 생성합니다.</summary>
    private static Annotation CreateAnnotation(string kind)
    {
        Annotation annotation = kind switch
        {
            "Rectangle" => new RectangleAnnotation(), "Ellipse" => new EllipseAnnotation(), "Line" => new LineAnnotation(),
            "Freehand" => new FreehandAnnotation { Points = [new(10, 10), new(40, 70), new(80, 20)] },
            "Arrow" => new ArrowAnnotation(), "Text" => new TextAnnotation { Text = "한글 테스트", FontSize = 20 },
            "SpeechBalloon" => new SpeechBalloonAnnotation { Text = "말풍선", FontSize = 16 }, "Step" => new NumberAnnotation(),
            "Image" => new ImageAnnotation(), "Emoji" => new EmojiAnnotation(), "Cursor" => new CursorAnnotation(),
            "Highlight" => new HighlightAnnotation { StrokeColor = "#FFFF00" }, "SmartEraser" => new SmartEraserAnnotation { FillColor = "#FF00FF" },
            "Blur" => new BlurAnnotation(), "Pixelate" => new PixelateAnnotation(), "Magnify" => new MagnifyAnnotation { Amount = 200 },
            "Spotlight" => new SpotlightAnnotation(), _ => throw new ArgumentException(nameof(kind))
        };
        annotation.StartPoint = new(10, 10);
        annotation.EndPoint = new(90, 90);
        if (annotation is ImageAnnotation image) image.SetImage(Solid(SKColors.Lime));
        return annotation;
    }

    /// <summary>효과 차이를 확인할 수 있는 밝고 어두운 체크무늬를 만듭니다.</summary>
    private static SKBitmap Checkerboard()
    {
        var bitmap = new SKBitmap(100, 100);
        for (int y = 0; y < 100; y++)
            for (int x = 0; x < 100; x++) bitmap.SetPixel(x, y, ((x / 3 + y / 3) % 2) == 0 ? SKColors.White : SKColors.Black);
        return bitmap;
    }

    /// <summary>픽셀 검사에 사용할 단색 원본을 생성합니다.</summary>
    private static SKBitmap Solid(SKColor color)
    {
        var bitmap = new SKBitmap(100, 100);
        bitmap.Erase(color);
        return bitmap;
    }
}
