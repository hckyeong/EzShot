using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class DrawingInteractionTests
{
    // 지원하는 새 주석은 점 입력 중 같은 배경 식별자를 유지하고 확정 후 해제됩니다.
    [Theory]
    [InlineData("Pen")]
    [InlineData("Rectangle")]
    [InlineData("Ellipse")]
    [InlineData("Line")]
    [InlineData("Arrow")]
    public void NewDrawingPreservesBackgroundUntilCompletion(string tool)
    {
        using var session = CreateSession();
        session.SelectTool(tool);
        long backgroundVersion = session.ContentVersion;
        session.PointerPressed(new(10, 10));
        var drawing = Assert.IsType<DrawingInteractionSnapshot>(session.GetDrawingInteraction());
        Assert.Equal(backgroundVersion, drawing.BackgroundVersion);
        for (int i = 1; i <= 50; i++)
        {
            session.PointerMoved(new(10 + i, 20 + i));
            Assert.Same(drawing, session.GetDrawingInteraction());
        }
        Assert.True(session.ContentVersion > backgroundVersion);
        Assert.True(session.IsDrawingInteractionCurrent(drawing));
        session.PointerReleased(new(70, 80));
        Assert.Null(session.GetDrawingInteraction());
        Assert.False(session.IsDrawingInteractionCurrent(drawing));
        Assert.Single(session.Core.Annotations);
        using var completed = session.Render();
        session.Undo();
        Assert.Empty(session.Core.Annotations);
        session.Redo();
        using var restored = session.Render();
        Assert.Equal(completed.GetPixelSpan().ToArray(), restored.GetPixelSpan().ToArray());
    }

    // 표시 조회 횟수와 관계없이 펜의 중간 점과 마지막 입력이 모두 원본 순서로 남습니다.
    [Fact]
    public void PreviewQueriesDoNotDropOrDuplicateInputPoints()
    {
        using var session = CreateSession();
        session.SelectTool("Pen");
        session.PointerPressed(new(10, 10));
        var pen = Assert.IsType<FreehandAnnotation>(session.GetDrawingInteraction()!.PendingAnnotation);
        var expected = new List<SKPoint> { new(10, 10) };
        for (int i = 0; i < 100; i++)
        {
            var point = new SKPoint(20 + i, 40 + i % 10);
            expected.Add(point);
            session.PointerMoved(point);
            session.GetDrawingInteraction();
        }
        var last = new SKPoint(150, 90);
        expected.Add(last);
        session.PointerReleased(last);
        Assert.Equal(expected, pen.Points);
    }

    // 펜 도구를 선택해도 기존 선택 객체를 조작하면 새 그리기 표시를 열지 않습니다.
    [Fact]
    public void ExistingSelectionInteractionIsExcluded()
    {
        using var session = CreateSession();
        var existing = new RectangleAnnotation { StartPoint = new(40, 40), EndPoint = new(160, 120) };
        session.Core.AddAnnotation(existing);
        session.SelectTool("Pen");
        session.Core.Select(existing);
        session.PointerPressed(new(100, 80));
        Assert.Null(session.GetDrawingInteraction());
        session.PointerMoved(new(110, 90));
        session.CancelInteraction();
        Assert.Single(session.Core.Annotations);
    }

    // 영역 효과나 텍스트 입력은 기존 경로를 계속 사용합니다.
    [Theory]
    [InlineData("Highlight")]
    [InlineData("Blur")]
    [InlineData("Text")]
    [InlineData("Crop")]
    [InlineData("SmartEraser")]
    public void UnsupportedPendingAnnotationsAreExcluded(string tool)
    {
        using var session = CreateSession();
        session.SelectTool(tool);
        session.PointerPressed(new(10, 10));
        session.PointerMoved(new(80, 60));
        Assert.Null(session.GetDrawingInteraction());
        session.CancelInteraction();
        Assert.Empty(session.Core.Annotations);
    }

    // 외부 주석 교체 후 남은 입력과 취소가 최신 문서를 이전 스냅샷으로 덮어쓰지 않습니다.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExternalReplacementInvalidatesPreviewWithoutRollback(bool resetHistory)
    {
        using var session = CreateSession();
        session.SelectTool("Pen");
        session.PointerPressed(new(10, 10));
        session.PointerMoved(new(20, 20));
        var before = session.GetDrawingInteraction()!;
        var replacement = new RectangleAnnotation { StartPoint = new(30, 30), EndPoint = new(90, 90), FillColor = "#FF00FF00" };
        session.Core.RestoreAnnotations([replacement], resetHistory);
        Assert.Null(session.GetDrawingInteraction());
        Assert.False(session.IsDrawingInteractionCurrent(before));
        session.PointerMoved(new(100, 100));
        session.PointerReleased(new(110, 110));
        session.CancelInteraction();
        Assert.Equal(replacement.Id, Assert.Single(session.Core.Annotations).Id);
        Assert.Equal(new SKPoint(90, 90), session.Core.Annotations[0].EndPoint);
    }

    // 알림 없이 버전이 바뀐 외부 수정도 조회 시 확인하며 취소로 되돌리지 않습니다.
    [Fact]
    public void ExternalVersionChangeIsDetectedBeforeNextInput()
    {
        using var session = CreateSession();
        session.SelectTool("Pen");
        session.PointerPressed(new(10, 10));
        session.PointerMoved(new(50, 50));
        var pen = session.GetDrawingInteraction()!.PendingAnnotation;
        pen.StrokeColor = "#FF0000FF";
        session.Core.MarkContentChanged();
        session.PointerReleased(new(70, 70));
        session.CancelInteraction();
        Assert.Null(session.GetDrawingInteraction());
        Assert.Same(pen, Assert.Single(session.Core.Annotations));
        Assert.Equal("#FF0000FF", pen.StrokeColor);
    }

    // 누르기 알림 안에서 바뀐 원본에 이전 배경 버전의 표시를 연결하지 않습니다.
    [Fact]
    public void ReentrantSourceReplacementDuringPressDoesNotReuseOldBackground()
    {
        using var session = CreateSession();
        session.SelectTool("Pen");
        bool replaced = false;
        session.Changed += () =>
        {
            if (replaced) return;
            replaced = true;
            var bitmap = new SKBitmap(320, 200, SKColorType.Bgra8888, SKAlphaType.Premul);
            bitmap.Erase(SKColors.Blue);
            session.Core.UpdateSourceImage(bitmap);
        };
        session.PointerPressed(new(10, 10));
        Assert.True(replaced);
        Assert.Null(session.GetDrawingInteraction());
        session.CancelInteraction();
        Assert.Equal(SKColors.Blue, session.Core.SourceImage!.GetPixel(0, 0));
    }

    // 다음 획과 다른 세션에는 이전 획의 미리보기 식별자를 재사용하지 않습니다.
    [Fact]
    public void CancellationAndNewSessionRejectOldSnapshot()
    {
        using var session = CreateSession();
        using var other = CreateSession();
        session.SelectTool("Pen");
        session.PointerPressed(new(10, 10));
        var first = session.GetDrawingInteraction()!;
        session.CancelInteraction();
        Assert.Empty(session.Core.Annotations);
        session.PointerPressed(new(20, 20));
        var second = session.GetDrawingInteraction()!;
        Assert.NotEqual(first.InteractionId, second.InteractionId);
        Assert.False(session.IsDrawingInteractionCurrent(first));
        Assert.False(other.IsDrawingInteractionCurrent(second));
    }

    // 진행 중 새 펜을 취소하고 붙여넣은 주석은 이후 포인터 해제로 사라지지 않습니다.
    [Fact]
    public void PasteCancelsPendingStrokeBeforeAddingAnnotation()
    {
        using var session = CreateSession();
        var original = new RectangleAnnotation { StartPoint = new(50, 50), EndPoint = new(90, 90) };
        session.Core.AddAnnotation(original);
        session.Core.Select(original);
        Assert.True(session.CopySelected());
        session.SelectTool("Pen");
        session.PointerPressed(new(5, 5));
        session.PointerMoved(new(20, 20));
        Assert.NotNull(session.GetDrawingInteraction());
        Assert.True(session.Paste());
        session.PointerReleased(new(30, 30));
        Assert.Null(session.GetDrawingInteraction());
        Assert.Equal(2, session.Core.Annotations.Count);
        Assert.All(session.Core.Annotations, annotation => Assert.IsType<RectangleAnnotation>(annotation));
        session.Undo();
        Assert.Single(session.Core.Annotations);
    }

    // 표시 경계와 선택 허용 영역이 겹치지 않도록 작은 투명 원본을 만듭니다.
    private static ShareXEditorSession CreateSession()
    {
        using var bitmap = new SKBitmap(320, 200, SKColorType.Bgra8888, SKAlphaType.Premul);
        bitmap.Erase(SKColors.Transparent);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new(data.ToArray());
    }
}
