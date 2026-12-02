using EzShot.ImageEditing.ShareX.Rendering;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class LineRasterizationTests
{
    // 확정한 직선은 손잡이와 선택 판정을 없애고 다음 입력에서도 픽셀을 그대로 유지합니다.
    [Fact]
    public void ReleasedLineCannotBeSelectedOrEdited()
    {
        using var session = CreateSession();
        DrawLine(session, new(20, 40), new(100, 40));
        Assert.Null(session.Core.SelectedAnnotation);
        Assert.Empty(session.Core.GetSelectionHandles());
        Assert.False(Assert.Single(session.Core.Annotations).HitTest(new(60, 40)));
        Assert.DoesNotContain(session.Core.Annotations, annotation => annotation is LineAnnotation);
        var pixels = session.RenderPng();
        session.SetOption("thickness", 20);
        session.SelectTool("Select");
        session.PointerPressed(new(60, 40));
        session.PointerReleased(new(60, 70));
        Assert.Null(session.Core.SelectedAnnotation);
        Assert.Equal(pixels, session.RenderPng());
    }

    // 이전 선 끝에서 곧바로 새 선을 시작해도 기존 선이 변형되지 않고 선마다 한 단계로 취소됩니다.
    [Fact]
    public void ConsecutiveLinesAndHistoryKeepIndependentPixels()
    {
        using var session = CreateSession();
        var baseline = session.RenderPng();
        DrawLine(session, new(20, 40), new(100, 40));
        var first = session.RenderPng();
        var firstId = Assert.Single(session.Core.Annotations).Id;
        session.PointerPressed(new(100, 40));
        session.PointerReleased(new(100, 100));
        Assert.Equal("Line", session.ToolId);
        Assert.Equal(2, session.Core.Annotations.Count);
        Assert.Equal(firstId, session.Core.Annotations[0].Id);
        Assert.Null(session.Core.SelectedAnnotation);
        var both = session.RenderPng();
        session.Undo();
        Assert.Equal(first, session.RenderPng());
        session.Undo();
        Assert.Equal(baseline, session.RenderPng());
        session.Redo();
        Assert.Equal(first, session.RenderPng());
        session.Redo();
        Assert.Equal(both, session.RenderPng());
        Assert.Null(session.Core.SelectedAnnotation);
        Assert.All(session.Core.Annotations, annotation => Assert.False(annotation.HitTest(new(100, 40))));
    }

    // 색·투명도·점선·그림자와 다른 도형의 겹침 순서를 픽셀 확정 전후에 비교합니다.
    [Theory]
    [InlineData(false, BorderStyle.Solid)]
    [InlineData(true, BorderStyle.Dash)]
    public void RasterizationPreservesAppearanceAndOtherEditableObjects(bool shadow, BorderStyle style)
    {
        using var session = CreateSession();
        var rectangle = new RectangleAnnotation { StartPoint = new(30, 20), EndPoint = new(100, 100),
            FillColor = "#FF008000", StrokeWidth = 0 };
        session.Core.AddAnnotation(rectangle);
        session.SelectTool("Line");
        session.PointerPressed(new(10, 30));
        session.PointerMoved(new(130, 90));
        var line = Assert.IsType<LineAnnotation>(session.Core.PendingAnnotation);
        line.StrokeColor = "#C0F02080";
        line.StrokeWidth = 7;
        line.ShadowEnabled = shadow;
        line.BorderStyle = style;
        using var before = ShareXSceneRenderer.Render(session.Core.SourceImage!, session.Core.Annotations);
        session.PointerReleased(new(130, 90));
        using var after = session.Render();
        var expected = before.GetPixelSpan();
        var actual = after.GetPixelSpan();
        for (int index = 0; index < expected.Length; index++)
            Assert.InRange(Math.Abs(expected[index] - actual[index]), 0, 2);
        Assert.Same(rectangle, session.Core.Annotations[0]);
        session.SelectTool("Select");
        session.PointerPressed(new(50, 80));
        session.PointerReleased(new(50, 80));
        Assert.IsType<RectangleAnnotation>(session.Core.SelectedAnnotation);
    }

    // 클릭만 하거나 입력을 취소하면 빈 래스터와 추가 이력이 남지 않습니다.
    [Fact]
    public void CancelledAndZeroLengthLinesLeaveNoPixels()
    {
        using var session = CreateSession();
        var before = session.RenderPng();
        session.SelectTool("Line");
        session.PointerPressed(new(20, 20));
        session.PointerReleased(new(20, 20));
        session.PointerPressed(new(20, 20));
        session.PointerMoved(new(90, 90));
        session.CancelInteraction();
        Assert.Empty(session.Core.Annotations);
        Assert.Equal(before, session.RenderPng());
        Assert.False(session.Core.CanUndo);
    }

    // 직선 외의 화살표 도구는 기존처럼 확정 후에도 선택하여 수정할 수 있습니다.
    [Fact]
    public void ArrowRemainsEditable()
    {
        using var session = CreateSession();
        session.SelectTool("Arrow");
        session.PointerPressed(new(20, 20));
        session.PointerReleased(new(100, 90));
        Assert.IsType<ArrowAnnotation>(session.Core.SelectedAnnotation);
        Assert.NotEmpty(session.Core.GetSelectionHandles());
    }

    // 투명한 테스트 캔버스에서 입력과 최종 픽셀을 함께 검증합니다.
    private static ShareXEditorSession CreateSession()
    {
        using var bitmap = new SKBitmap(160, 120, SKColorType.Bgra8888, SKAlphaType.Premul);
        bitmap.Erase(SKColors.Transparent);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new ShareXEditorSession(data.ToArray());
    }

    // 실제 직선 도구의 입력 경로로 하나의 선을 확정합니다.
    private static void DrawLine(ShareXEditorSession session, SKPoint start, SKPoint end)
    {
        session.SelectTool("Line");
        session.PointerPressed(start);
        session.PointerReleased(end);
    }
}