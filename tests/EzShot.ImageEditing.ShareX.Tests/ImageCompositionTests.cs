using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class ImageCompositionTests
{
    // 네 방향과 모서리의 삽입은 원본 픽셀과 편집 가능한 주석을 함께 보존합니다.
    [Theory]
    [InlineData(-6, 4, 26, 16, 6, 0)]
    [InlineData(4, -6, 20, 22, 0, 6)]
    [InlineData(18, 4, 26, 16, 0, 0)]
    [InlineData(4, 14, 20, 20, 0, 0)]
    [InlineData(-6, -6, 26, 22, 6, 6)]
    [InlineData(18, -6, 26, 22, 0, 6)]
    [InlineData(-6, 14, 26, 20, 6, 0)]
    [InlineData(18, 14, 26, 20, 0, 0)]
    public void InsertExpandsUnionWithoutFlattening(int x, int y, int width, int height, int dx, int dy)
    {
        using var session = new ShareXEditorSession(CreatePng(20, 16, SKColors.Red));
        var rectangle = new RectangleAnnotation { StartPoint = new(3, 3), EndPoint = new(10, 10), FillColor = "#FF00FF00" };
        session.Core.AddAnnotation(rectangle);
        session.Core.Select(rectangle);
        long revision = session.Revision;
        var offset = session.InsertImage(CreatePng(8, 6, SKColors.Blue), new SKPoint(x, y));
        Assert.Equal(new SKPoint(dx, dy), offset);
        Assert.Equal(revision + 1, session.Revision);
        Assert.Equal(width, session.Width);
        Assert.Equal(height, session.Height);
        var shifted = Assert.IsType<RectangleAnnotation>(session.Core.Annotations[0]);
        Assert.Equal(rectangle.Id, shifted.Id);
        Assert.Equal(new SKPoint(3 + dx, 3 + dy), shifted.StartPoint);
        for (int row = 0; row < 16; row++)
            for (int column = 0; column < 20; column++)
                Assert.Equal(SKColors.Red, session.Core.SourceImage!.GetPixel(column + dx, row + dy));
        var inserted = Assert.IsType<ImageAnnotation>(session.Core.SelectedAnnotation);
        Guid insertedId = inserted.Id;
        Assert.Equal(8, inserted.ImageBitmap!.Width);
        Assert.Equal(6, inserted.ImageBitmap.Height);
        Assert.Equal(new SKPoint(x + dx, y + dy), inserted.StartPoint);
        Assert.Equal(SKColors.Blue, inserted.ImageBitmap.GetPixel(0, 0));
        using (var rendered = session.Render())
            Assert.Equal(SKColors.Blue, rendered.GetPixel(x + dx + 1, y + dy + 1));
        session.Undo();
        Assert.Equal((20, 16), (session.Width, session.Height));
        Assert.Single(session.Core.Annotations);
        Assert.Equal(rectangle.Id, session.Core.SelectedAnnotation?.Id);
        session.Redo();
        Assert.Equal((width, height), (session.Width, session.Height));
        Assert.Equal(insertedId, session.Core.SelectedAnnotation?.Id);
        Assert.Equal(SKColors.Blue, Assert.IsType<ImageAnnotation>(session.Core.SelectedAnnotation).ImageBitmap!.GetPixel(0, 0));
    }

    // 음수 소수 좌표의 확장은 바깥쪽 정수 픽셀까지 포함하고 빈 영역을 투명하게 둡니다.
    [Fact]
    public void FractionalInsertionKeepsTransparentPadding()
    {
        using var session = new ShareXEditorSession(CreatePng(20, 16, SKColors.Red));
        Assert.Equal(new SKPoint(3, 4), session.InsertImage(CreatePng(8, 6, SKColors.Blue), new(-2.25f, -3.5f)));
        Assert.Equal((23, 20), (session.Width, session.Height));
        Assert.Equal(0, session.Core.SourceImage!.GetPixel(0, 19).Alpha);
        Assert.Equal(new SKPoint(.75f, .5f), session.Core.SelectedAnnotation!.StartPoint);
    }

    // 이동은 기존 배율을 유지하고 확장과 선택 상태를 한 번에 실행 취소합니다.
    [Fact]
    public void MovePreservesScaledSizeAndRestoresSelectionInSingleHistoryStep()
    {
        using var session = new ShareXEditorSession(CreatePng(20, 16, SKColors.Red));
        session.InsertImage(CreatePng(8, 6, SKColors.Blue));
        session.Core.ChangeSelectedAnnotation(annotation => annotation.EndPoint = new SKPoint(4, 3));
        Guid id = session.Core.SelectedAnnotation!.Id;
        long revision = session.Revision;
        Assert.Equal(new SKPoint(5, 7), session.MoveImage(id, new(-5, -7)));
        Assert.Equal(revision + 1, session.Revision);
        Assert.Equal((25, 23), (session.Width, session.Height));
        Assert.Equal(new SKRect(0, 0, 4, 3), session.Core.SelectedAnnotation!.GetBounds());
        session.Undo();
        Assert.Equal((20, 16), (session.Width, session.Height));
        Assert.Equal(id, session.Core.SelectedAnnotation!.Id);
        Assert.Equal(new SKRect(0, 0, 4, 3), session.Core.SelectedAnnotation.GetBounds());
        session.Redo();
        Assert.Equal((25, 23), (session.Width, session.Height));
        Assert.Equal(id, session.Core.SelectedAnnotation!.Id);
    }

    // 회전된 이미지의 모서리까지 확장하여 이동 후 픽셀 잘림을 막습니다.
    [Fact]
    public void RotatedImageUsesVisibleCornerBounds()
    {
        using var session = new ShareXEditorSession(CreatePng(20, 16, SKColors.Red));
        session.InsertImage(CreatePng(8, 6, SKColors.Blue));
        session.Core.ChangeSelectedAnnotation(annotation => annotation.RotationAngle = 90);
        Guid id = session.Core.SelectedAnnotation!.Id;
        Assert.Equal(new SKPoint(0, 2), session.MoveImage(id, new(1, -1)));
        Assert.Equal((20, 18), (session.Width, session.Height));
        Assert.Equal(90, session.Core.SelectedAnnotation!.RotationAngle);
    }

    // 무효 위치와 크기 초과는 캔버스·선택·실행 취소 및 다시 실행 이력을 건드리지 않습니다.
    [Theory]
    [InlineData(float.NaN, 0)]
    [InlineData(float.PositiveInfinity, 0)]
    [InlineData(-32769, 0)]
    [InlineData(32768, 0)]
    [InlineData(8000, 8000)]
    public void InvalidInsertionIsAtomic(float x, float y)
    {
        using var session = new ShareXEditorSession(CreatePng(20, 16, SKColors.Red));
        session.InsertImage(CreatePng(8, 6, SKColors.Blue));
        session.Undo();
        var canvas = session.Core.SourceImage;
        long revision = session.Revision;
        Assert.Throws<ArgumentOutOfRangeException>(() => session.InsertImage(CreatePng(8, 6, SKColors.Blue), new(x, y)));
        Assert.Same(canvas, session.Core.SourceImage);
        Assert.Equal(revision, session.Revision);
        Assert.Empty(session.Core.Annotations);
        Assert.Null(session.Core.SelectedAnnotation);
        Assert.False(session.CanUndo);
        Assert.True(session.CanRedo);
    }

    // 제자리 이동과 실패 이동은 비트맵 소유권과 현재 이력을 유지합니다.
    [Fact]
    public void NoopAndInvalidMoveKeepExistingState()
    {
        using var session = new ShareXEditorSession(CreatePng(20, 16, SKColors.Red));
        session.InsertImage(CreatePng(8, 6, SKColors.Blue));
        var selected = session.Core.SelectedAnnotation!;
        long revision = session.Revision;
        Assert.Equal(SKPoint.Empty, session.MoveImage(selected.Id, SKPoint.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.MoveImage(selected.Id, new(-40000, 0)));
        Assert.Equal(revision, session.Revision);
        Assert.Same(selected, session.Core.SelectedAnnotation);
        Assert.Equal(SKColors.Blue, ((ImageAnnotation)selected).ImageBitmap!.GetPixel(0, 0));
        session.Undo();
        Assert.Empty(session.Core.Annotations);
    }

    // 합성 작업의 추가 메모리 한도를 실제 대형 비트맵을 만들지 않고 확인합니다.
    [Fact]
    public void CompositionMemoryBudgetRejectsExcessBeforeAllocation()
    {
        ShareXEditorSession.ValidateCompositionAllocation(512L * 1024 * 1024);
        Assert.Throws<ArgumentOutOfRangeException>(() => ShareXEditorSession.ValidateCompositionAllocation(512L * 1024 * 1024 + 1));
    }

    // 자유곡선과 화살표·말풍선·번호의 제어점을 캔버스 오프셋과 함께 옮깁니다.
    [Fact]
    public void ExpansionOffsetsEditableControlPoints()
    {
        using var session = new ShareXEditorSession(CreatePng(20, 16, SKColors.Red));
        var arrow = new ArrowAnnotation { StartPoint = new(2, 2), EndPoint = new(8, 8), CurvePoint = new(4, 1) };
        var balloon = new SpeechBalloonAnnotation { StartPoint = new(2, 2), EndPoint = new(8, 8), TailPoint = new(1, 10), Text = "내용" };
        var number = new NumberAnnotation { StartPoint = new(2, 2), EndPoint = new(8, 8), TailPoint = new(3, 11) };
        session.Core.RestoreAnnotations([arrow, balloon, number]);
        session.InsertImage(CreatePng(8, 6, SKColors.Blue), new(-5, -7));
        Assert.Equal(new SKPoint(9, 8), Assert.IsType<ArrowAnnotation>(session.Core.Annotations[0]).CurvePoint);
        var shiftedBalloon = Assert.IsType<SpeechBalloonAnnotation>(session.Core.Annotations[1]);
        Assert.Equal(new SKPoint(6, 17), shiftedBalloon.TailPoint);
        Assert.Equal("내용", shiftedBalloon.Text);
        Assert.Equal(new SKPoint(8, 18), Assert.IsType<NumberAnnotation>(session.Core.Annotations[2]).TailPoint);
        session.Undo();
        Assert.Equal(new SKPoint(4, 1), Assert.IsType<ArrowAnnotation>(session.Core.Annotations[0]).CurvePoint);
    }

    // 작은 단색 원본을 만들어 디코딩과 합성 경로를 검증합니다.
    private static byte[] CreatePng(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
