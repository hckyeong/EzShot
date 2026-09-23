using EzShot.ImageEditing.ShareX.Rendering;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests.Rendering;

public sealed class AnnotationPreviewTests
{
    /// <summary>지원 최대 원본의 효과 작업 예약은 입력 크기로 유도되며 임의 512MiB 제한을 적용하지 않습니다.</summary>
    [Theory]
    [InlineData(3840, 2160)] [InlineData(7680, 4320)] [InlineData(8000, 8000)]
    public void LargeSupportedSourceHasDerivedWorkingReservation(int width, int height)
    {
        using var active = new BlurAnnotation { StartPoint = new(0, 0), EndPoint = new(width, height), Amount = 100 };
        long expected = checked(4L * width * height + 16L * width * height + 16L * (width + 600) * (height + 600));
        Assert.Equal(expected, ShareXSceneRenderer.GetAnnotationPreviewWorkingByteReservation(new SKImageInfo(width, height), active));
    }

    /// <summary>그림자 작업 버퍼는 표시 예산과 분리되어 속성 증가로 표시 배율이 바뀌지 않습니다.</summary>
    [Fact]
    public void ShadowGrowthUsesWorkingMemoryWithoutDisplayBudgetFailure()
    {
        using var source = Source();
        var active = new TextAnnotation { Text = "그림자", StartPoint = new(20, 20), EndPoint = new(300, 100) };
        using var state = ShareXSceneRenderer.CreateAnnotationPreview(source, [active], active.Id, new(0, 0, 700, 400), 1024 * 1024);
        state.Update(active);
        float scale = state.PixelScale;
        active.ShadowEnabled = true; active.ShadowBlurRadius = 80; active.ShadowOffsetX = 100;
        Assert.NotEmpty(state.Update(active));
        Assert.Equal(scale, state.PixelScale);
        Assert.InRange(state.ReservedByteCount, state.ByteCount, state.ByteBudget);
    }

    /// <summary>작은·음수·소수 영역과 회전 및 축소 표시에서도 갱신 결과가 새 타일과 같습니다.</summary>
    [Theory]
    [InlineData(5, 0)] [InlineData(6, 0)] [InlineData(7, 0)] [InlineData(8, 0)]
    [InlineData(5, 35)] [InlineData(6, 35)] [InlineData(7, 35)] [InlineData(8, 35)]
    public void FractionalAndClippedEffectsMatchFresh(int kind, float rotation)
    {
        using var source = Source();
        var active = Create(kind);
        active.RotationAngle = rotation;
        using var state = ShareXSceneRenderer.CreateAnnotationPreview(source, [active], active.Id, new(0, 0, 700, 400), 1024 * 1024);
        foreach (var bounds in new[] { new SKRect(-10.5f, -4.25f, 70.75f, 90.5f), new SKRect(699.1f, 399.2f, 701.3f, 402.5f), new SKRect(60.2f, 30.1f, 60.4f, 30.3f) })
        {
            active.StartPoint = new(bounds.Left, bounds.Top); active.EndPoint = new(bounds.Right, bounds.Bottom);
            state.Update(active);
            using var fresh = ShareXSceneRenderer.CreateAnnotationPreview(source, [active], active.Id, state.Region, state.ByteBudget);
            fresh.Update(active);
            using var actual = Compose(state); using var expected = Compose(fresh);
            Assert.Equal(expected.Bytes, actual.Bytes);
        }
        (active as IDisposable)?.Dispose();
    }

    /// <summary>긴 글과 멀리 있는 순서 화살표 꼬리의 이동 잔상을 제거합니다.</summary>
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void TextOverflowAndNumberTailAreIncluded(bool number)
    {
        using var source = Source();
        Annotation active = number ? new NumberAnnotation { TailPointInitialized = true, TailPoint = new(600, 300), TailStyle = StepTailStyle.Arrow }
            : new SpeechBalloonAnnotation { Text = "첫째\n둘째\n셋째\n넷째\n다섯째", FontSize = 40, RotationAngle = 20 };
        active.StartPoint = new(100, 100); active.EndPoint = new(180, 150); active.ShadowEnabled = true;
        using var state = ShareXSceneRenderer.CreateAnnotationPreview(source, [active], active.Id, new(0, 0, 700, 400));
        state.Update(active);
        active.StartPoint = new(300, 100); active.EndPoint = new(380, 150);
        if (active is NumberAnnotation step) step.TailPoint = new(20, 350);
        state.Update(active);
        using var fresh = ShareXSceneRenderer.CreateAnnotationPreview(source, [active], active.Id, state.Region);
        fresh.Update(active);
        using var actual = Compose(state); using var expected = Compose(fresh);
        Assert.Equal(expected.Bytes, actual.Bytes);
    }

    /// <summary>모든 주석의 이동·크기·속성 변경이 새 미리보기와 같고 원본 출력 캐시를 바꾸지 않습니다.</summary>
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(8)] [InlineData(9)]
    public void IncrementalMatchesFreshAndPreservesOutput(int kind)
    {
        using var source = Source();
        var active = Create(kind);
        var lower = new RectangleAnnotation { StartPoint = new(0, 0), EndPoint = new(120, 120), FillColor = "#8090F020" };
        var upper = new RectangleAnnotation { StartPoint = new(200, 100), EndPoint = new(600, 130), FillColor = "#80F09020" };
        Annotation[] annotations = [lower, active, upper];
        using var state = ShareXSceneRenderer.CreateAnnotationPreview(source, annotations, active.Id, new(0, 0, 700, 400));
        Assert.NotEmpty(state.Update(active));
        Assert.Empty(state.Update(active));
        if (active is BaseEffectAnnotation) Assert.Equal(1, state.EffectCalculationCount);
        active.StartPoint = new(300.25f, 130.5f); active.EndPoint = new(510.75f, 270.25f);
        active.FillColor = "#80FF9030";
        if (active is SpeechBalloonAnnotation balloon) balloon.TailPoint = new(620, 360);
        using var before = ShareXSceneRenderer.Render(source, annotations);
        Assert.NotEmpty(state.Update(active));
        using var fresh = ShareXSceneRenderer.CreateAnnotationPreview(source, annotations, active.Id, state.Region);
        fresh.Update(active);
        using var actual = Compose(state);
        using var expected = Compose(fresh);
        Assert.Equal(expected.Bytes, actual.Bytes);
        using var after = ShareXSceneRenderer.Render(source, annotations);
        Assert.Equal(before.Bytes, after.Bytes);
        Assert.InRange(state.ByteCount, 1, state.ByteBudget);
        Assert.InRange(state.ReservedByteCount, state.ByteCount, state.ByteBudget);
        (active as IDisposable)?.Dispose();
    }

    /// <summary>정수 영역 효과는 원본 합성 픽셀과 같고 영역마다 효과를 다시 계산하지 않습니다.</summary>
    [Theory]
    [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(8)] [InlineData(9)]
    public void IntegerEffectPixelsMatchFinal(int kind)
    {
        using var source = Source();
        var active = Create(kind);
        using var state = ShareXSceneRenderer.CreateAnnotationPreview(source, [active], active.Id, new(0, 0, 700, 400));
        state.Update(active);
        using var expected = ShareXSceneRenderer.Render(source, [active]);
        using var actual = Compose(state);
        Assert.Equal(expected.Bytes, actual.Bytes);
        (active as IDisposable)?.Dispose();
    }

    /// <summary>독립 원본을 사용하는 효과 갱신은 원본 해제 후에도 안전합니다.</summary>
    [Fact]
    public void EffectOwnsIndependentSource()
    {
        var source = Source();
        using var active = new BlurAnnotation { StartPoint = new(20, 20), EndPoint = new(300, 200), Amount = 4 };
        using var state = ShareXSceneRenderer.CreateAnnotationPreview(source, [active], active.Id, new(0, 0, 700, 400));
        source.Dispose();
        Assert.NotEmpty(state.Update(active));
        Assert.True(state.WorkingByteCount > 0);
        Assert.True(state.PeakWorkingByteCount >= state.WorkingByteCount);
        state.Dispose();
        Assert.Throws<ObjectDisposedException>(() => state.Update(active));
    }

    /// <summary>같은 최대값의 구멍 이동은 일부 타일만 갱신하고 최대값 변경은 모든 타일을 갱신합니다.</summary>
    [Fact]
    public void SpotlightReusesBackgroundAndOtherHoles()
    {
        using var source = Source();
        var active = new SpotlightAnnotation { StartPoint = new(20, 20), EndPoint = new(90, 90), DarkenOpacity = 100, BlurAmount = 2 };
        var other = new SpotlightAnnotation { StartPoint = new(500, 200), EndPoint = new(650, 350), DarkenOpacity = 120, BlurAmount = 3 };
        Annotation[] annotations = [active, other];
        using var state = ShareXSceneRenderer.CreateAnnotationPreview(source, annotations, active.Id, new(0, 0, 700, 400));
        state.Update(active);
        active.StartPoint = new(30, 30); active.EndPoint = new(100, 100);
        Assert.True(state.Update(active).Count < state.Tiles.Count);
        Assert.Equal(1, state.BackgroundRebuildCount);
        active.DarkenOpacity = 180;
        Assert.Equal(state.Tiles.Count, state.Update(active).Count);
        Assert.Equal(2, state.BackgroundRebuildCount);
        using var actual = Compose(state);
        using var expected = ShareXSceneRenderer.Render(source, annotations);
        Assert.Equal(expected.Bytes, actual.Bytes);
    }

    /// <summary>유형별 표시 내용을 가진 주석을 생성합니다.</summary>
    private static Annotation Create(int kind)
    {
        Annotation active = kind switch
        {
            0 => new TextAnnotation { Text = "한글 표시", FontSize = 25 },
            1 => new SpeechBalloonAnnotation { Text = "말풍선", TailPoint = new(100, 330) },
            2 => new NumberAnnotation(),
            3 => new ImageAnnotation(),
            4 => new SmartEraserAnnotation { FillColor = "#FF807040" },
            5 => new HighlightAnnotation(),
            6 => new BlurAnnotation { Amount = 3 },
            7 => new PixelateAnnotation(),
            8 => new MagnifyAnnotation(),
            _ => new SpotlightAnnotation { DarkenOpacity = 100 }
        };
        active.StartPoint = new(40, 40); active.EndPoint = new(350, 250);
        if (active is ImageAnnotation image) { var bitmap = new SKBitmap(80, 50); bitmap.Erase(SKColors.Coral); image.SetImage(bitmap); }
        return active;
    }

    /// <summary>투명도와 색 경계를 가진 원본을 생성합니다.</summary>
    private static SKBitmap Source()
    {
        var source = new SKBitmap(700, 400, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(source);
        canvas.Clear(new SKColor(90, 130, 180, 200));
        using var paint = new SKPaint { Color = new SKColor(220, 100, 60, 180) };
        for (int x = 0; x < 700; x += 30) canvas.DrawRect(x, 0, 10, 400, paint);
        return source;
    }

    /// <summary>보간 여백을 제외하고 정지 장면 사이에 변경 타일을 합성합니다.</summary>
    private static SKBitmap Compose(AnnotationPreviewState state)
    {
        var bitmap = new SKBitmap((int)Math.Ceiling(state.Region.Width * (double)state.PixelScale), (int)Math.Ceiling(state.Region.Height * (double)state.PixelScale), SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        if (state.Below != null) canvas.DrawBitmap(state.Below, 0, 0);
        foreach (var tile in state.Tiles)
        {
            canvas.Save(); canvas.ClipRect(tile.PixelBounds);
            canvas.DrawBitmap(tile.Bitmap, tile.PixelBounds.Left - tile.Padding, tile.PixelBounds.Top - tile.Padding); canvas.Restore();
        }
        if (state.Above != null) canvas.DrawBitmap(state.Above, 0, 0);
        return bitmap;
    }
}
