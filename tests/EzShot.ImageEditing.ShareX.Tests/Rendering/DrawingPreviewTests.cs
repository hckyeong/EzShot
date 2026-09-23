using EzShot.ImageEditing.ShareX.Rendering;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests.Rendering;

public sealed class DrawingPreviewTests
{
    /// <summary>반투명 펜의 타일 경계와 그림자를 동일 배율의 전체 장면과 비교합니다.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TilesPreserveAlphaShadowAndBoundaries(bool shadow)
    {
        using var source = new SKBitmap(700, 400, SKColorType.Bgra8888, SKAlphaType.Premul);
        source.Erase(SKColors.Transparent);
        var pen = new FreehandAnnotation { Points = [new(20, 180), new(230, 240), new(270, 100), new(520, 280), new(650, 120)],
            StrokeWidth = 19, StrokeColor = "#804090F0", ShadowEnabled = shadow, ShadowBlurRadius = 12, ShadowOffsetX = 8, ShadowOffsetY = -4 };
        using var state = ShareXSceneRenderer.CreateDrawingPreview(source, [pen], pen.Id, new(0, 0, 700, 400), 24 * 1024 * 1024);
        state.Update(pen);
        using var actual = Compose(state);
        using var expected = ShareXSceneRenderer.Render(source, [pen]);
        Assert.Equal(1, state.PixelScale);
        AssertPixels(expected, actual);
    }

    /// <summary>동일 Z 순서의 위·아래 분리와 도형 이동 뒤 이전 잔상 제거를 확인합니다.</summary>
    [Fact]
    public void StableOrderAndOldBoundsArePreserved()
    {
        using var source = new SKBitmap(700, 400, SKColorType.Bgra8888, SKAlphaType.Premul);
        source.Erase(SKColors.White);
        var below = new RectangleAnnotation { StartPoint = new(0, 0), EndPoint = new(300, 350), FillColor = "#FFFF0000" };
        var drawing = new EllipseAnnotation { StartPoint = new(20, 20), EndPoint = new(290, 290), FillColor = "#8000FF00", StrokeWidth = 9 };
        var above = new RectangleAnnotation { StartPoint = new(200, 100), EndPoint = new(600, 180), FillColor = "#800000FF" };
        var spotlight = new SpotlightAnnotation { StartPoint = new(15, 15), EndPoint = new(600, 350), DarkenOpacity = 60 };
        Annotation[] annotations = [below, drawing, above, spotlight];
        using var state = ShareXSceneRenderer.CreateDrawingPreview(source, annotations, drawing.Id, new(0, 0, 700, 400), 24 * 1024 * 1024, reuseBelow: true);
        Assert.NotNull(state.Below);
        Assert.NotNull(state.Above);
        state.Update(drawing);
        drawing.StartPoint = new(400, 200); drawing.EndPoint = new(680, 380);
        state.Update(drawing);
        using var actual = Compose(state);
        using var expected = ShareXSceneRenderer.Render(source, annotations);
        AssertPixels(expected, actual);
    }

    /// <summary>두 점에서 세 점으로 전환한 곡선과 긴 펜의 끝 타일만 갱신되는지 확인합니다.</summary>
    [Fact]
    public void AppendingPointsUpdatesOnlyTailAndKeepsCurve()
    {
        using var source = new SKBitmap(1800, 400, SKColorType.Bgra8888, SKAlphaType.Premul);
        source.Erase(SKColors.Transparent);
        var pen = new FreehandAnnotation { Points = [new(10, 40), new(240, 100)], StrokeWidth = 13, StrokeColor = "#8060A0F0" };
        using var state = ShareXSceneRenderer.CreateDrawingPreview(source, [pen], pen.Id, new(0, 0, 1800, 400), 24 * 1024 * 1024, reuseBelow: true);
        Assert.Null(state.Below);
        state.Update(pen);
        pen.Points.Add(new(400, 30));
        state.Update(pen);
        using (var expected = ShareXSceneRenderer.Render(source, [pen]))
        using (var actual = Compose(state)) AssertPixels(expected, actual);
        for (int x = 500; x <= 1600; x += 100) pen.Points.Add(new(x, 100));
        state.Update(pen);
        pen.Points.Add(new(1610, 105));
        var changed = state.Update(pen);
        Assert.True(changed.Count < state.Tiles.Count);
        using var finalExpected = ShareXSceneRenderer.Render(source, [pen]);
        using var finalActual = Compose(state);
        AssertPixels(finalExpected, finalActual);
        using var fresh = ShareXSceneRenderer.CreateDrawingPreview(source, [pen], pen.Id, state.Region, state.ByteBudget, reuseBelow: true);
        fresh.Update(pen);
        using var freshActual = Compose(fresh);
        Assert.Equal(freshActual.Bytes, finalActual.Bytes);
    }

    /// <summary>전체 타일과 보간·필터 작업량이 제한된 원시 픽셀 예산 안에 예약되는지 확인합니다.</summary>
    [Fact]
    public void BudgetReservesWorstCaseTilesAndScratch()
    {
        using var source = new SKBitmap(2000, 1200, SKColorType.Bgra8888, SKAlphaType.Premul);
        var drawing = new RectangleAnnotation { StartPoint = new(0, 0), EndPoint = new(2000, 1200), FillColor = "#FFFFFFFF", ShadowEnabled = true };
        const long budget = 2 * 1024 * 1024;
        using var state = ShareXSceneRenderer.CreateDrawingPreview(source, [drawing], drawing.Id, new(0, 0, 2000, 1200), budget);
        state.Update(drawing);
        Assert.InRange(state.PixelScale, 0.001f, 0.99f);
        Assert.InRange(state.ByteCount, 1, state.ReservedByteCount);
        Assert.InRange(state.ReservedByteCount, 1, budget);
    }

    /// <summary>사각형을 상속한 스마트 지우개를 새 그리기 표시 대상으로 잘못 허용하지 않습니다.</summary>
    [Fact]
    public void SmartEraserIsRejected()
    {
        using var source = new SKBitmap(50, 50);
        var eraser = new SmartEraserAnnotation { StartPoint = new(0, 0), EndPoint = new(20, 20) };
        Assert.Throws<ArgumentException>(() => ShareXSceneRenderer.CreateDrawingPreview(source, [eraser], eraser.Id,
            new(0, 0, 50, 50), 24 * 1024 * 1024));
    }

    /// <summary>타일 경계를 가로지르는 반투명 직선의 핵심 픽셀과 보간 여백에 중복 알파나 투명 틈이 없습니다.</summary>
    [Theory]
    [InlineData(128)]
    [InlineData(256)]
    public void TileSeamsHaveNoAlphaDuplicationOrGaps(int size)
    {
        using var source = new SKBitmap(700, 400, SKColorType.Bgra8888, SKAlphaType.Premul);
        source.Erase(SKColors.Transparent);
        var line = new LineAnnotation { StartPoint = new(10, 200), EndPoint = new(690, 200), StrokeColor = "#804090F0", StrokeWidth = 20 };
        using var state = ShareXSceneRenderer.CreateDrawingPreview(source, [line], line.Id, new(0, 0, 700, 400), 24 * 1024 * 1024, size);
        state.Update(line);
        using var actual = Compose(state);
        using var expected = ShareXSceneRenderer.Render(source, [line]);
        Assert.Equal(expected.Bytes, actual.Bytes);
        for (int x = size; x < 690; x += size)
            for (int y = 192; y <= 207; y++) Assert.Equal((byte)128, actual.GetPixel(x, y).Alpha);
        foreach (var tile in state.Tiles)
        {
            var right = state.Tiles.FirstOrDefault(t => t.X == tile.X + 1 && t.Y == tile.Y);
            if (right == null) continue;
            for (int y = 0; y < tile.Bitmap.Height; y++)
            for (int offset = 0; offset < tile.Padding * 2; offset++)
                Assert.Equal(tile.Bitmap.GetPixel(tile.Bitmap.Width - tile.Padding * 2 + offset, y), right.Bitmap.GetPixel(offset, y));
        }
    }

    /// <summary>점선 자가 교차와 속성 변경 및 점 삭제 뒤 모든 타일이 새 상태와 바이트 단위로 일치합니다.</summary>
    [Fact]
    public void PenStyleAndPointRemovalMatchFreshTiles()
    {
        using var source = new SKBitmap(700, 400, SKColorType.Bgra8888, SKAlphaType.Premul);
        source.Erase(SKColors.Transparent);
        var pen = new FreehandAnnotation { Points = [new(20, 20), new(600, 350), new(600, 20), new(20, 350)],
            StrokeWidth = 15, StrokeColor = "#806080F0", BorderStyle = BorderStyle.Dash, ShadowEnabled = true };
        using var state = ShareXSceneRenderer.CreateDrawingPreview(source, [pen], pen.Id, new(0, 0, 700, 400), 24 * 1024 * 1024);
        state.Update(pen);
        pen.Points.Add(new(450, 300));
        state.Update(pen);
        pen.StrokeWidth = 7; pen.StrokeColor = "#80F04090"; pen.Points.RemoveAt(1);
        state.Update(pen);
        using var fresh = ShareXSceneRenderer.CreateDrawingPreview(source, [pen], pen.Id, state.Region, state.ByteBudget);
        fresh.Update(pen);
        using var actual = Compose(state);
        using var expected = Compose(fresh);
        Assert.Equal(expected.Bytes, actual.Bytes);
    }

    /// <summary>회전 도형 축소와 양방향 화살촉·점선의 속성 변경이 새 전체 타일과 일치합니다.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ShapeShrinkAndPropertiesMatchFreshTiles(int kind)
    {
        using var source = new SKBitmap(700, 400, SKColorType.Bgra8888, SKAlphaType.Premul);
        source.Erase(SKColors.Transparent);
        Annotation drawing = kind switch
        {
            0 => new RectangleAnnotation { RotationAngle = 25, BorderStyle = BorderStyle.Dash },
            1 => new EllipseAnnotation { RotationAngle = -30, BorderStyle = BorderStyle.Dot },
            2 => new ArrowAnnotation { Style = ArrowStyle.Double },
            _ => new LineAnnotation { BorderStyle = BorderStyle.DashDot }
        };
        drawing.StartPoint = new(50, 60); drawing.EndPoint = new(640, 340);
        drawing.StrokeColor = "#804080F0"; drawing.FillColor = "#404080F0"; drawing.StrokeWidth = 12;
        drawing.ShadowEnabled = true; drawing.ShadowBlurRadius = 8;
        using var state = ShareXSceneRenderer.CreateDrawingPreview(source, [drawing], drawing.Id, new(0, 0, 700, 400), 24 * 1024 * 1024);
        state.Update(drawing);
        drawing.StartPoint = new(290, 150); drawing.EndPoint = new(420, 270);
        drawing.StrokeWidth = 7; drawing.StrokeColor = "#8040F080";
        state.Update(drawing);
        using var fresh = ShareXSceneRenderer.CreateDrawingPreview(source, [drawing], drawing.Id, state.Region, state.ByteBudget);
        fresh.Update(drawing);
        using var expected = Compose(fresh);
        using var actual = Compose(state);
        Assert.Equal(expected.Bytes, actual.Bytes);
        using var full = ShareXSceneRenderer.Render(source, [drawing]);
        AssertPixels(full, actual);
    }

    /// <summary>부분 영역의 축소 표시가 원본 렌더와 입력점을 바꾸지 않고 새 타일과 일치합니다.</summary>
    [Fact]
    public void ScaledRegionPreservesFinalRenderAndPoints()
    {
        using var source = new SKBitmap(2400, 1400, SKColorType.Bgra8888, SKAlphaType.Premul);
        source.Erase(SKColors.White);
        var pen = new FreehandAnnotation { Points = [new(200, 150), new(1200, 900), new(1600, 500)], StrokeWidth = 15 };
        using var before = ShareXSceneRenderer.Render(source, [pen]);
        var points = pen.Points.ToArray();
        using var state = ShareXSceneRenderer.CreateDrawingPreview(source, [pen], pen.Id, new(100, 80, 2200, 1300), 2 * 1024 * 1024);
        state.Update(pen);
        Assert.True(state.PixelScale < 1);
        Assert.Equal(points, pen.Points);
        using var after = ShareXSceneRenderer.Render(source, [pen]);
        Assert.Equal(before.Bytes, after.Bytes);
        pen.Points.Add(new(1700, 600));
        state.Update(pen);
        using var fresh = ShareXSceneRenderer.CreateDrawingPreview(source, [pen], pen.Id, state.Region, state.ByteBudget);
        fresh.Update(pen);
        using var actual = Compose(state);
        using var expected = Compose(fresh);
        Assert.Equal(expected.Bytes, actual.Bytes);
    }

    /// <summary>타일의 보간 여백을 제외한 핵심 픽셀만 정지 장면 사이에 합성합니다.</summary>
    private static SKBitmap Compose(DrawingPreviewState state)
    {
        var bitmap = new SKBitmap((int)Math.Ceiling(state.Region.Width * (double)state.PixelScale),
            (int)Math.Ceiling(state.Region.Height * (double)state.PixelScale), SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        if (state.Below != null) canvas.DrawBitmap(state.Below, 0, 0);
        foreach (var tile in state.Tiles)
        {
            canvas.Save();
            canvas.ClipRect(tile.PixelBounds);
            canvas.DrawBitmap(tile.Bitmap, tile.PixelBounds.Left - tile.Padding, tile.PixelBounds.Top - tile.Padding);
            canvas.Restore();
        }
        if (state.Above != null) canvas.DrawBitmap(state.Above, 0, 0);
        return bitmap;
    }

    /// <summary>동일 주석의 장치 클립에 따른 드문 외곽 안티앨리어싱 차이만 제한적으로 허용합니다.</summary>
    private static void AssertPixels(SKBitmap expected, SKBitmap actual)
    {
        var left = expected.Bytes; var right = actual.Bytes;
        Assert.Equal(left.Length, right.Length);
        int maximumColor = 0, maximumAlpha = 0;
        for (int pixel = 0; pixel < left.Length / 4; pixel++)
        {
            int offset = pixel * 4, delta = 0;
            for (int channel = 0; channel < 4; channel++)
            {
                int difference = Math.Abs(left[offset + channel] - right[offset + channel]);
                if (channel == 3) maximumAlpha = Math.Max(maximumAlpha, difference);
                else maximumColor = Math.Max(maximumColor, difference);
                delta = Math.Max(delta, difference);
            }
            if (delta <= 1) continue;
            int x = pixel % expected.Width, y = pixel / expected.Width;
            bool edge = false;
            for (int dy = -2; dy <= 2 && !edge; dy++)
            for (int dx = -2; dx <= 2 && !edge; dx++)
            {
                int nx = x + dx, ny = y + dy;
                if (nx < 0 || ny < 0 || nx >= expected.Width || ny >= expected.Height) continue;
                int nearby = (ny * expected.Width + nx) * 4;
                for (int channel = 0; channel < 4; channel++)
                    if (Math.Abs(left[offset + channel] - left[nearby + channel]) > 1) edge = true;
            }
            Assert.True(edge, $"획 외곽 밖 또는 타일 내부의 픽셀이 달라졌습니다: {x}, {y}");
        }
        Assert.InRange(maximumColor, 0, 64);
        Assert.InRange(maximumAlpha, 0, 64);
    }
}
