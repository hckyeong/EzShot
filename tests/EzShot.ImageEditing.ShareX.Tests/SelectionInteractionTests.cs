using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class SelectionInteractionTests
{
    // 사각형과 텍스트의 각 화면 배율 조합을 제공합니다.
    public static IEnumerable<object[]> ScaleCases()
    {
        foreach (var scale in new[] { .1, .25, 1d, 2d })
        foreach (var text in new[] { false, true })
            yield return new object[] { scale, text };
    }

    // 화면 기준 손잡이 적중과 본문 이동이 배율에 관계없이 단일 실행 취소로 복원됩니다.
    [Theory]
    [MemberData(nameof(ScaleCases))]
    public void ScreenSpaceSelectionResizesMovesAndUndoes(double scale, bool text)
    {
        using var session = CreateSession();
        Annotation annotation = text ? new TextAnnotation { Text = "검사" } : new RectangleAnnotation();
        annotation.StartPoint = new SKPoint(200, 200);
        annotation.EndPoint = new SKPoint(600, 600);
        session.Core.AddAnnotation(annotation);
        session.Core.Select(annotation);
        session.SetInteractionScale(scale);
        var bounds = annotation.GetBounds();
        var revision = session.Revision;
        var near = new SKPoint(bounds.Left - (float)(6.5 / scale), bounds.Top - (float)(6.5 / scale));
        var far = new SKPoint(bounds.Left - (float)(7.5 / scale), bounds.Top - (float)(7.5 / scale));
        Assert.True(session.CanInteractWithSelection(near));
        Assert.False(session.CanInteractWithSelection(far));
        Assert.Equal(revision, session.Revision);
        session.PointerPressed(near);
        Assert.Null(session.Core.PendingAnnotation);
        session.PointerReleased(new SKPoint(150, 150));
        Assert.Equal(new SKRect(150, 150, 600, 600), Assert.Single(session.Core.Annotations).GetBounds());
        session.Undo();
        Assert.Equal(bounds, Assert.Single(session.Core.Annotations).GetBounds());
        var body = new SKPoint(400, 400);
        session.PointerPressed(body);
        session.PointerReleased(body + new SKPoint(10, 15));
        Assert.Equal(new SKRect(210, 215, 610, 615), Assert.Single(session.Core.Annotations).GetBounds());
        session.Undo();
        Assert.Equal(bounds, Assert.Single(session.Core.Annotations).GetBounds());
        session.Undo();
        Assert.Empty(session.Core.Annotations);
    }

    // 손잡이 사이 본문 허용 거리는 화면 여섯 단위이며 실제 이동과 불일치 판정이 일치합니다.
    [Theory]
    [MemberData(nameof(ScaleCases))]
    public void BodyToleranceUsesScreenSpace(double scale, bool text)
    {
        using var session = CreateSession();
        Annotation annotation = text ? new TextAnnotation { Text = "검사" } : new RectangleAnnotation();
        annotation.StartPoint = new SKPoint(200, 200);
        annotation.EndPoint = new SKPoint(600, 600);
        session.Core.AddAnnotation(annotation);
        session.Core.Select(annotation);
        session.SetInteractionScale(scale);
        var near = new SKPoint(300, 200 - (float)(5.5 / scale));
        var far = new SKPoint(300, 200 - (float)(6.5 / scale));
        Assert.True(session.CanInteractWithSelection(near));
        Assert.False(session.CanInteractWithSelection(far));
        session.PointerPressed(near);
        session.PointerReleased(near + new SKPoint(10, 15));
        Assert.Equal(new SKRect(210, 215, 610, 615), Assert.Single(session.Core.Annotations).GetBounds());
        session.Undo();
        Assert.Equal(new SKRect(200, 200, 600, 600), Assert.Single(session.Core.Annotations).GetBounds());
        session.PointerPressed(far);
        session.PointerReleased(far);
        Assert.Null(session.Core.SelectedAnnotation);
    }

    // 겹친 손잡이는 목록의 첫 항목 대신 포인터와 가장 가까운 모서리를 변경합니다.
    [Fact]
    public void OverlappingHandlesChooseNearestCenter()
    {
        using var session = CreateSession();
        var rectangle = new RectangleAnnotation { StartPoint = new SKPoint(200, 200), EndPoint = new SKPoint(210, 210) };
        session.Core.AddAnnotation(rectangle);
        session.Core.Select(rectangle);
        session.SetInteractionScale(.1);
        session.PointerPressed(new SKPoint(209, 209));
        session.PointerReleased(new SKPoint(230, 235));
        Assert.Equal(new SKRect(200, 200, 230, 235), Assert.Single(session.Core.Annotations).GetBounds());
        session.Undo();
        Assert.Equal(new SKRect(200, 200, 210, 210), Assert.Single(session.Core.Annotations).GetBounds());
    }

    // 이미지 밖 먼 입력이 가장자리 손잡이로 보정되어 선택되지 않는지 확인합니다.
    [Fact]
    public void DistantOutsidePressDoesNotSelectEdgeAnnotation()
    {
        using var session = CreateSession();
        var rectangle = new RectangleAnnotation { StartPoint = new SKPoint(0, 0), EndPoint = new SKPoint(100, 100) };
        session.Core.AddAnnotation(rectangle);
        session.Core.Select(rectangle);
        Assert.False(session.CanInteractWithSelection(new SKPoint(-200, -200)));
        session.PointerPressed(new SKPoint(-200, -200));
        session.PointerReleased(new SKPoint(-200, -200));
        Assert.Null(session.Core.SelectedAnnotation);
        Assert.Equal(new SKRect(0, 0, 100, 100), Assert.Single(session.Core.Annotations).GetBounds());
    }

    // 잘못된 배율은 기존 선택 상태와 이력을 변경하지 않고 거부합니다.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(.049)]
    [InlineData(8.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidScaleIsRejected(double scale)
    {
        using var session = CreateSession();
        Assert.Throws<ArgumentOutOfRangeException>(() => session.SetInteractionScale(scale));
        Assert.False(session.CanUndo);
    }

    // 축소 배율에서도 손잡이를 분리해 확인할 수 있는 원본 크기로 세션을 만듭니다.
    private static ShareXEditorSession CreateSession()
    {
        using var bitmap = new SKBitmap(800, 800);
        bitmap.Erase(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new ShareXEditorSession(data.ToArray());
    }
}
