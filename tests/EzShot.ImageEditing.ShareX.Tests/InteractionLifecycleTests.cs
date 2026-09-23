using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class InteractionLifecycleTests
{
    // 네 효과의 클릭·소수 크기·한 축 드래그를 같은 입력 경계로 검사합니다.
    public static IEnumerable<object[]> SmallEffectCases()
    {
        foreach (var tool in new[] { "Highlight", "Blur", "Pixelate", "Magnify" })
        foreach (var delta in new[] { new SKPoint(0, 0), new SKPoint(.2f, .2f), new SKPoint(.9f, 5), new SKPoint(5, .9f), new SKPoint(-.2f, -.2f), new SKPoint(0, 5), new SKPoint(5, 0) })
            yield return new object[] { tool, delta.X, delta.Y };
    }

    // 미세 효과를 놓아도 원본·기존 주석·실행 취소와 다시 실행 기록이 보존됩니다.
    [Theory]
    [MemberData(nameof(SmallEffectCases))]
    public void SmallNewEffectsPreserveImageAnnotationsAndHistory(string tool, float dx, float dy)
    {
        using var session = CreateSession();
        DrawRectangle(session);
        var id = Assert.Single(session.Core.Annotations).Id;
        session.SetOption("color", "#FF0000FF");
        session.Undo();
        var source = session.Core.SourceImage!.Pixels;
        var before = session.RenderPng();
        session.SelectTool(tool);
        session.PointerPressed(new SKPoint(45, 35));
        AssertRendered(session);
        session.PointerMoved(new SKPoint(45 + dx, 35 + dy));
        AssertRendered(session);
        session.PointerReleased(new SKPoint(45 + dx, 35 + dy));
        AssertRendered(session);
        Assert.Equal(before, session.RenderPng());
        Assert.Equal(source, session.Core.SourceImage.Pixels);
        Assert.Equal(id, Assert.Single(session.Core.Annotations).Id);
        Assert.True(session.CanRedo);
        session.Undo();
        Assert.Empty(session.Core.Annotations);
        Assert.False(session.CanUndo);
    }

    // 소수 크기로 시작한 효과도 정상 크기로 확장하면 한 단계 이력으로 완료됩니다.
    [Theory]
    [InlineData("Highlight")]
    [InlineData("Blur")]
    [InlineData("Pixelate")]
    [InlineData("Magnify")]
    public void SmallEffectCanExpandAndExistingEffectCanMove(string tool)
    {
        using var session = CreateSession();
        session.SelectTool(tool);
        session.PointerPressed(new SKPoint(10, 10));
        AssertRendered(session);
        session.PointerMoved(new SKPoint(10.2f, 10.2f));
        AssertRendered(session);
        session.PointerMoved(new SKPoint(40, 30));
        AssertRendered(session);
        session.PointerReleased(new SKPoint(40, 30));
        AssertRendered(session);
        var before = Assert.Single(session.Core.Annotations).GetBounds();
        session.PointerPressed(new SKPoint(25, 20));
        Assert.Null(session.Core.PendingAnnotation);
        AssertRendered(session);
        session.PointerMoved(new SKPoint(25.2f, 20.2f));
        AssertRendered(session);
        session.PointerReleased(new SKPoint(25.2f, 20.2f));
        AssertRendered(session);
        Assert.NotEqual(before, Assert.Single(session.Core.Annotations).GetBounds());
        session.Undo();
        Assert.Equal(before, Assert.Single(session.Core.Annotations).GetBounds());
        session.Undo();
        Assert.Empty(session.Core.Annotations);
        Assert.False(session.CanUndo);
    }

    // 정확히 한 픽셀인 효과는 생성되고 기존 효과의 미세 크기 변경도 정상 이력으로 보존됩니다.
    [Theory]
    [InlineData("Highlight")]
    [InlineData("Blur")]
    [InlineData("Pixelate")]
    [InlineData("Magnify")]
    public void OnePixelEffectCompletesAndExistingResizeRemainsEditable(string tool)
    {
        using var session = CreateSession();
        session.SelectTool(tool);
        session.PointerPressed(new SKPoint(10, 10));
        AssertRendered(session);
        session.PointerMoved(new SKPoint(11, 11));
        AssertRendered(session);
        session.PointerReleased(new SKPoint(11, 11));
        AssertRendered(session);
        var before = Assert.Single(session.Core.Annotations).GetBounds();
        Assert.Equal(1, before.Width);
        Assert.Equal(1, before.Height);
        session.Undo();
        Assert.Empty(session.Core.Annotations);
        session.Redo();
        session.Core.Select(Assert.Single(session.Core.Annotations));
        session.PointerPressed(session.Core.GetSelectionHandles()[0]);
        Assert.Null(session.Core.PendingAnnotation);
        AssertRendered(session);
        var handle = session.Core.GetSelectionHandles()[0];
        session.PointerMoved(handle + new SKPoint(-.2f, -.2f));
        AssertRendered(session);
        session.PointerReleased(handle + new SKPoint(-.2f, -.2f));
        AssertRendered(session);
        Assert.Single(session.Core.Annotations);
        session.Undo();
        Assert.Equal(before, Assert.Single(session.Core.Annotations).GetBounds());
        session.Undo();
        Assert.Empty(session.Core.Annotations);
    }

    // 선택 띠와 비율 자르기를 정방향·역방향·경계 좌표에서 같은 영역으로 표시합니다.
    [Theory]
    [InlineData("Crop", "자유", 5, 6, 30, 24, 5, 6, 30, 24)]
    [InlineData("Crop", "1:1", 30, 30, -10, 10, 10, 10, 30, 30)]
    [InlineData("Crop", "16:9", 0, 0, 64, 48, 0, 0, 64, 36)]
    [InlineData("CutOut", "가로 구간", 20, 20, 20, 5, 0, 5, 64, 20)]
    [InlineData("CutOut", "세로 구간", 20, 20, 5, 20, 5, 0, 20, 48)]
    [InlineData("CutOut", "가로 구간", 20, 20, 80, -5, 0, 0, 64, 20)]
    [InlineData("CutOut", "세로 구간", 20, 20, 80, 60, 20, 0, 64, 48)]
    public void SelectionPreviewMatchesReleasedRegion(string tool, string option, float x1, float y1, float x2, float y2,
        float left, float top, float right, float bottom)
    {
        using var session = CreateSession();
        var before = session.RenderPng();
        session.SelectTool(tool);
        session.SetOption(tool == "Crop" ? "Crop.ratio" : "CutOut.direction", option);
        session.PointerPressed(new SKPoint(x1, y1));
        AssertRendered(session);
        session.PointerMoved(new SKPoint(x2, y2));
        AssertRendered(session);
        Assert.Equal(new SKRect(left, top, right, bottom), session.PreviewSelectionRegion);
        Assert.Null(session.SelectionRegion);
        Assert.Null(session.PendingRegion);
        Assert.Equal(before, session.RenderPng());
        session.PointerReleased(new SKPoint(x2, y2));
        AssertRendered(session);
        Assert.Equal(new SKRect(left, top, right, bottom), session.PreviewSelectionRegion);
        Assert.Equal(session.PendingRegion, session.PreviewSelectionRegion);
        Assert.Empty(session.Core.Annotations);
        Assert.False(session.CanUndo);
        session.CancelInteraction();
        Assert.Null(session.PreviewSelectionRegion);
        Assert.False(session.Execute(tool));
        Assert.Equal(before, session.RenderPng());
    }

    // 선택 적용의 모든 픽셀과 실행 취소 후 편집 가능한 주석 복원을 확인합니다.
    [Theory]
    [InlineData("Crop", "자유")]
    [InlineData("CutOut", "가로 구간")]
    [InlineData("CutOut", "세로 구간")]
    public void SelectionApplyUndoRedoPreserveExpectedPixelsAndEditableAnnotations(string tool, string option)
    {
        using var session = CreateSession();
        DrawRectangle(session);
        var id = Assert.Single(session.Core.Annotations).Id;
        using var before = session.Render();
        session.SelectTool(tool);
        session.SetOption(tool == "Crop" ? "Crop.ratio" : "CutOut.direction", option);
        session.PointerPressed(new SKPoint(8, 6));
        AssertRendered(session);
        session.PointerMoved(new SKPoint(24, 18));
        AssertRendered(session);
        session.PointerReleased(new SKPoint(24, 18));
        AssertRendered(session);
        Assert.True(session.Execute(tool));
        Assert.Null(session.PreviewSelectionRegion);
        Assert.Empty(session.Core.Annotations);
        using var after = session.Render();
        Assert.Equal(tool == "Crop" ? 16 : option == "세로 구간" ? 48 : 64, after.Width);
        Assert.Equal(tool == "Crop" ? 12 : option == "가로 구간" ? 36 : 48, after.Height);
        for (var y = 0; y < after.Height; y++)
        for (var x = 0; x < after.Width; x++)
        {
            var sourceX = tool == "Crop" ? x + 8 : option == "세로 구간" && x >= 8 ? x + 16 : x;
            var sourceY = tool == "Crop" ? y + 6 : option == "가로 구간" && y >= 6 ? y + 12 : y;
            Assert.Equal(before.GetPixel(sourceX, sourceY), after.GetPixel(x, y));
        }
        session.Undo();
        Assert.Null(session.PreviewSelectionRegion);
        Assert.Equal(id, Assert.IsType<RectangleAnnotation>(Assert.Single(session.Core.Annotations)).Id);
        using var restored = session.Render();
        Assert.Equal(before.Pixels, restored.Pixels);
        session.Redo();
        Assert.Null(session.PreviewSelectionRegion);
        Assert.Empty(session.Core.Annotations);
        using var redone = session.Render();
        Assert.Equal(after.Pixels, redone.Pixels);
    }

    // 선택을 놓은 뒤 구간 제거 방향을 바꾸어도 새 방향의 픽셀과 단일 이력이 일치합니다.
    [Theory]
    [InlineData("가로 구간", "세로 구간")]
    [InlineData("세로 구간", "가로 구간")]
    public void ReleasedCutOutDirectionChangeUsesOriginalSelection(string initialDirection, string changedDirection)
    {
        using var session = CreateSession();
        DrawRectangle(session);
        var id = Assert.Single(session.Core.Annotations).Id;
        using var before = session.Render();
        session.SelectTool("CutOut");
        session.SetOption("CutOut.direction", initialDirection);
        session.PointerPressed(new SKPoint(24, 18));
        AssertRendered(session);
        session.PointerMoved(new SKPoint(8, 6));
        AssertRendered(session);
        session.PointerReleased(new SKPoint(8, 6));
        AssertRendered(session);
        session.SetOption("CutOut.direction", changedDirection);
        using var optionPreview = session.Render();
        Assert.Equal(before.Pixels, optionPreview.Pixels);
        Assert.Equal(id, Assert.Single(session.Core.Annotations).Id);
        var previewRegion = session.PreviewSelectionRegion;
        var pendingRegion = session.PendingRegion;
        Assert.True(session.Execute("CutOut"));
        var vertical = changedDirection == "세로 구간";
        Assert.Equal(vertical ? new SKRect(8, 0, 24, 48) : new SKRect(0, 6, 64, 18), previewRegion);
        Assert.Equal(previewRegion, pendingRegion);
        Assert.Null(session.PreviewSelectionRegion);
        using var after = session.Render();
        Assert.Equal(vertical ? 48 : 64, after.Width);
        Assert.Equal(vertical ? 48 : 36, after.Height);
        for (var y = 0; y < after.Height; y++)
        for (var x = 0; x < after.Width; x++)
            Assert.Equal(before.GetPixel(vertical && x >= 8 ? x + 16 : x, !vertical && y >= 6 ? y + 12 : y), after.GetPixel(x, y));
        session.Undo();
        Assert.Equal(id, Assert.IsType<RectangleAnnotation>(Assert.Single(session.Core.Annotations)).Id);
        using var restored = session.Render();
        Assert.Equal(before.Pixels, restored.Pixels);
        session.Redo();
        Assert.Empty(session.Core.Annotations);
        using var redone = session.Render();
        Assert.Equal(after.Pixels, redone.Pixels);
        session.Undo();
        session.Undo();
        Assert.Empty(session.Core.Annotations);
        Assert.False(session.CanUndo);
    }

    // 드래그 중 방향 변경은 임시 주석과 미리보기 띠에 즉시 반영되며 원본과 이력을 보존합니다.
    [Theory]
    [InlineData("가로 구간", "세로 구간")]
    [InlineData("세로 구간", "가로 구간")]
    public void ActiveCutOutDirectionChangeUpdatesPreview(string initialDirection, string changedDirection)
    {
        using var session = CreateSession();
        var before = session.RenderPng();
        session.SelectTool("CutOut");
        session.SetOption("CutOut.direction", initialDirection);
        session.PointerPressed(new SKPoint(24, 18));
        AssertRendered(session);
        session.PointerMoved(new SKPoint(8, 6));
        AssertRendered(session);
        session.SetOption("CutOut.direction", changedDirection);
        var vertical = changedDirection == "세로 구간";
        var expected = vertical ? new SKRect(8, 0, 24, 48) : new SKRect(0, 6, 64, 18);
        Assert.Equal(vertical, Assert.IsType<CutOutAnnotation>(session.Core.PendingAnnotation).IsVertical);
        Assert.Equal(expected, session.PreviewSelectionRegion);
        Assert.Null(session.PendingRegion);
        Assert.Equal(before, session.RenderPng());
        Assert.False(session.CanUndo);
        session.PointerReleased(new SKPoint(8, 6));
        AssertRendered(session);
        Assert.Equal(expected, session.PreviewSelectionRegion);
        Assert.Equal(expected, session.PendingRegion);
        session.CancelInteraction();
        session.SetOption("CutOut.direction", initialDirection);
        Assert.Null(session.PreviewSelectionRegion);
        Assert.Null(session.PendingRegion);
        Assert.Empty(session.Core.Annotations);
        Assert.False(session.CanUndo);
        Assert.Equal(before, session.RenderPng());
    }

    // 입력 중 취소·도구 변경·이력 전환이 선택 표시와 임시 주석을 함께 제거합니다.
    [Theory]
    [InlineData("Crop")]
    [InlineData("CutOut")]
    public void SelectionLifecycleClearsPreview(string tool)
    {
        using var session = CreateSession();
        foreach (var action in new Action[] { session.CancelInteraction, () => session.SelectTool("Select"), session.Undo, session.Redo })
        {
            session.SelectTool(tool);
            session.PointerPressed(new SKPoint(8, 6));
            session.PointerMoved(new SKPoint(24, 18));
            Assert.NotNull(session.PreviewSelectionRegion);
            action();
            Assert.Null(session.PreviewSelectionRegion);
            Assert.Null(session.Core.PendingAnnotation);
            Assert.Empty(session.Core.Annotations);
            AssertRendered(session);
        }
    }

    // 입력 단계마다 합성하여 완료 전의 임시 상태에서도 렌더링이 안전한지 검사합니다.
    private static void AssertRendered(ShareXEditorSession session)
    {
        using var bitmap = session.Render();
        Assert.Equal(session.Width, bitmap.Width);
        Assert.Equal(session.Height, bitmap.Height);
    }

    // 변형 결과를 전체 픽셀로 비교할 수 있도록 위치별 색상이 다른 원본을 만듭니다.
    private static ShareXEditorSession CreateSession()
    {
        using var bitmap = new SKBitmap(64, 48);
        for (var y = 0; y < bitmap.Height; y++)
        for (var x = 0; x < bitmap.Width; x++)
            bitmap.SetPixel(x, y, new SKColor((byte)(x * 3), (byte)(y * 4), (byte)(x + y)));
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new ShareXEditorSession(data.ToArray());
    }

    // 선택 변형과 효과 취소가 보존해야 하는 기존 편집 주석을 생성합니다.
    private static void DrawRectangle(ShareXEditorSession session)
    {
        session.SelectTool("Rectangle");
        session.PointerPressed(new SKPoint(10, 10));
        session.PointerReleased(new SKPoint(30, 25));
    }
}
