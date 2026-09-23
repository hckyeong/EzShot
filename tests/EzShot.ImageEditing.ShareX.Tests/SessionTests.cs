using EzShot.ImageEditing.ShareX;
using ShareX.ImageEditor.Core.Annotations;
using ShareX.ImageEditor.Core.ImageEffects;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class SessionTests
{
    // 다른 크기의 확정 결과를 복원해도 초기화는 처음 캡처 원본으로 돌아갑니다.
    [Fact]
    public void RestoreCommittedImage_PreservesPixelsAndOriginalReset()
    {
        var original = CreatePng();
        using var edited = new ShareXEditorSession(original);
        DrawRectangle(edited);
        edited.ExpandCanvas(7, 11, 0, 0);
        var committed = edited.RenderPng();
        using var restored = new ShareXEditorSession(original, committed);
        using var expected = edited.Render();
        using var actual = restored.Render();
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        Assert.True(expected.GetPixelSpan().SequenceEqual(actual.GetPixelSpan()));
        Assert.True(restored.HasChanges);
        Assert.False(restored.CanUndo);
        Assert.Empty(restored.Core.Annotations);
        DrawRectangle(restored);
        Assert.True(restored.CanUndo);
        restored.Undo();
        using var undone = restored.Render();
        Assert.True(expected.GetPixelSpan().SequenceEqual(undone.GetPixelSpan()));
        restored.Reset();
        using var reset = restored.Render();
        using var source = SKBitmap.Decode(original);
        Assert.Equal(source.Width, reset.Width);
        Assert.Equal(source.Height, reset.Height);
        Assert.True(source.GetPixelSpan().SequenceEqual(reset.GetPixelSpan()));
        Assert.False(restored.HasChanges);
    }

    // 글자 경계는 표시 배율과 무관하며 여러 줄 재편집도 한 번에 확정하고 선택을 해제합니다.
    [Theory]
    [InlineData(0.1)]
    [InlineData(0.25)]
    [InlineData(1)]
    [InlineData(2)]
    public void TextCommitFitsContentAndClearsSelection(double zoom)
    {
        using var session = CreateSession();
        session.SetInteractionScale(zoom);
        Assert.True(session.CommitText(new SKPoint(5, 5), "한"));
        var original = Assert.IsType<TextAnnotation>(Assert.Single(session.Core.Annotations));
        var bounds = original.GetBounds();
        Assert.InRange(bounds.Width, 17, 100);
        Assert.Null(session.Core.SelectedAnnotation);
        Assert.Empty(session.Core.GetSelectionHandles());
        session.Core.Select(original);
        Assert.True(session.CommitText(new SKPoint(5, 5), "한\n한", original.Id));
        var updated = Assert.IsType<TextAnnotation>(Assert.Single(session.Core.Annotations));
        Assert.Equal(bounds.Width, updated.GetBounds().Width);
        Assert.True(updated.GetBounds().Height > bounds.Height);
        Assert.Null(session.Core.SelectedAnnotation);
        session.Undo();
        var restored = Assert.IsType<TextAnnotation>(Assert.Single(session.Core.Annotations));
        Assert.Equal("한", restored.Text);
        Assert.Equal(bounds, restored.GetBounds());
        session.Undo();
        Assert.Empty(session.Core.Annotations);
    }

    // 긴 내용과 큰 글꼴은 더 큰 경계를 만들고 빈 신규 입력은 이력을 만들지 않습니다.
    [Fact]
    public void TextCommitMeasuresFontAndContentWithoutInputBoxMinimum()
    {
        using var session = CreateSession();
        Assert.False(session.CommitText(new SKPoint(0, 0), "  "));
        Assert.False(session.CanUndo);
        session.CommitText(new SKPoint(0, 0), "한");
        var small = session.Core.Annotations.Last().GetBounds();
        session.SetOption("fontSize", 48d);
        session.CommitText(new SKPoint(0, 0), "한");
        var large = session.Core.Annotations.Last().GetBounds();
        Assert.True(large.Width > small.Width && large.Height > small.Height);
        session.CommitText(new SKPoint(0, 0), "한글 문장");
        Assert.True(session.Core.Annotations.Last().GetBounds().Width > large.Width);
        Assert.Equal(large.Height, session.Core.Annotations.Last().GetBounds().Height);
    }

    // 네 변과 모서리 확장은 합성 픽셀을 이동 보존하고 실행 취소로 편집 가능한 주석을 복원합니다.
    [Theory]
    [InlineData(5, 0, 0, 0)]
    [InlineData(0, 7, 0, 0)]
    [InlineData(0, 0, 5, 0)]
    [InlineData(0, 0, 0, 7)]
    [InlineData(5, 7, 0, 0)]
    [InlineData(0, 7, 5, 0)]
    [InlineData(5, 0, 0, 7)]
    [InlineData(0, 0, 5, 7)]
    public void CanvasExpansionPreservesCompositeAndUndo(int left, int top, int right, int bottom)
    {
        using var session = CreateSession();
        DrawRectangle(session);
        using var before = session.Render();
        Assert.True(session.ExpandCanvas(left, top, right, bottom));
        using var after = session.Render();
        Assert.Equal(before.Width + left + right, after.Width);
        Assert.Equal(before.Height + top + bottom, after.Height);
        for (var y = 0; y < before.Height; y++)
            for (var x = 0; x < before.Width; x++) Assert.Equal(before.GetPixel(x, y), after.GetPixel(x + left, y + top));
        Assert.Equal(0, after.GetPixel(left > 0 ? 0 : after.Width - 1, top > 0 ? 0 : after.Height - 1).Alpha);
        session.Undo();
        Assert.Single(session.Core.Annotations);
        using var restored = session.Render();
        Assert.True(before.GetPixelSpan().SequenceEqual(restored.GetPixelSpan()));
    }

    // 무변화 확장은 이력을 남기지 않고 잘못된 여백과 과도한 할당은 적용 전에 거부합니다.
    [Fact]
    public void CanvasExpansionValidatesBeforeMutation()
    {
        using var session = CreateSession();
        Assert.False(session.ExpandCanvas(0, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.ExpandCanvas(-1, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.ExpandCanvas(int.MaxValue, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.ExpandCanvas(10000, 10000, 0, 0));
        Assert.Equal(64, session.Width);
        Assert.False(session.CanUndo);
    }

    // 새 텍스트는 일반 굵기와 한글 글꼴을 사용하고 색상 변경 시 기존 스타일을 보존합니다.
    [Fact]
    public void NewTextUsesRegularNotoWithoutOutline()
    {
        using var session = CreateSession();
        session.SelectTool("Text");
        session.SetOption("Text.text", "일반 글자");
        session.PointerPressed(new SKPoint(5, 5));
        session.PointerMoved(new SKPoint(50, 50));
        session.PointerReleased(new SKPoint(50, 50));
        var text = Assert.IsType<TextAnnotation>(Assert.Single(session.Core.Annotations));
        Assert.Equal("Noto Sans KR", text.FontFamily);
        Assert.False(text.IsBold);
        Assert.Equal(0, text.StrokeWidth);
        text.IsBold = true;
        text.StrokeWidth = 2;
        session.SetOption("color", "#FF0000FF");
        Assert.True(text.IsBold);
        Assert.Equal(2, text.StrokeWidth);
    }

    // 원본 픽셀은 변형 후에도 보존되고 초기화하면 기존 이력이 사라집니다.
    [Fact]
    public void TransformResetAndUndoPreserveOriginal()
    {
        using var session = CreateSession();
        Assert.False(session.HasChanges);
        session.SetOption("Padding.padding", 7);
        Assert.True(session.Execute("Padding"));
        Assert.Equal(78, session.Width);
        session.Reset();
        Assert.Equal(64, session.Width);
        Assert.False(session.HasChanges);
        session.Undo();
        Assert.Equal(64, session.Width);
        Assert.False(session.CanUndo);
        Assert.False(session.CanRedo);
    }

    // 도형 생성과 이동은 각각 한 번의 실행 취소로 복원됩니다.
    [Fact]
    public void DrawingAndDraggingEachUseSingleUndo()
    {
        using var session = CreateSession();
        DrawRectangle(session);
        Assert.Single(session.Core.Annotations);
        var before = session.Core.Annotations[0].GetBounds();
        session.SelectTool("Select");
        session.PointerPressed(new SKPoint(25, 25));
        session.PointerMoved(new SKPoint(29, 29));
        session.PointerReleased(new SKPoint(29, 29));
        Assert.NotEqual(before, session.Core.Annotations[0].GetBounds());
        session.Undo();
        Assert.Equal(before, session.Core.Annotations[0].GetBounds());
        session.Undo();
        Assert.Empty(session.Core.Annotations);
        Assert.False(session.CanUndo);
        session.Redo();
        Assert.Single(session.Core.Annotations);
    }

    // 입력 취소와 빈 텍스트는 새 주석이나 실행 취소 이력을 남기지 않습니다.
    [Fact]
    public void CancelAndEmptyTextLeaveNoHistory()
    {
        using var session = CreateSession();
        session.SelectTool("Rectangle");
        session.PointerPressed(new SKPoint(5, 5));
        session.PointerMoved(new SKPoint(30, 30));
        session.CancelInteraction();
        Assert.Empty(session.Core.Annotations);
        Assert.False(session.CanUndo);
        session.SelectTool("Text");
        session.PointerPressed(new SKPoint(5, 5));
        session.PointerReleased(new SKPoint(30, 30));
        Assert.Empty(session.Core.Annotations);
        Assert.False(session.CanUndo);
    }

    // 선택 속성 하나를 바꾸어도 다른 속성과 이전 도형 상태가 보존됩니다.
    [Fact]
    public void SelectedPropertyEditPreservesOtherProperties()
    {
        using var session = CreateSession();
        session.SelectTool("Rectangle");
        session.SetOption("Rectangle.fill", "단색");
        DrawRectangle(session);
        session.SetOption("color", "#FF0000FF");
        Assert.Equal("#FF0000FF", session.Core.Annotations[0].FillColor);
        session.Undo();
        Assert.Equal("#FFEF4444", session.Core.Annotations[0].FillColor);
        session.Undo();
        Assert.Empty(session.Core.Annotations);
    }

    // 변형은 주석을 합성하고 실행 취소는 원래 편집 가능한 주석을 되살립니다.
    [Fact]
    public void TransformIncludesAnnotationsAndRestoresThem()
    {
        using var session = CreateSession();
        DrawRectangle(session);
        var annotationId = session.Core.Annotations[0].Id;
        Assert.True(session.Execute("Rotate"));
        Assert.Empty(session.Core.Annotations);
        Assert.Contains(session.Core.SourceImage!.Pixels, pixel => pixel.Red > pixel.Blue);
        session.Undo();
        Assert.Equal(annotationId, Assert.Single(session.Core.Annotations).Id);
        session.Undo();
        Assert.False(session.HasChanges);
    }

    // 복사한 이미지 주석은 원래 객체 및 실행 취소 후에도 독립 픽셀을 유지합니다.
    [Fact]
    public void ImageClipboardOwnsIndependentBitmaps()
    {
        using var session = CreateSession();
        session.InsertImage(CreatePng());
        Assert.True(session.CopySelected());
        session.DeleteSelected();
        Assert.True(session.Paste());
        var pasted = Assert.IsType<ImageAnnotation>(Assert.Single(session.Core.Annotations));
        Assert.Equal(SKColors.White, pasted.ImageBitmap!.GetPixel(0, 0));
        session.Undo();
        Assert.Empty(session.Core.Annotations);
        session.Redo();
        Assert.NotNull(Assert.IsType<ImageAnnotation>(Assert.Single(session.Core.Annotations)).ImageBitmap);
    }

    // 배경 명령의 미리보기는 원본과 이력을 바꾸지 않습니다.
    [Fact]
    public async Task CommandPreviewDoesNotMutateSession()
    {
        using var session = CreateSession();
        session.SetOption("Padding.padding", 8);
        using var preview = await session.PreviewCommandAsync("Padding", CancellationToken.None);
        Assert.Equal(80, preview!.Width);
        Assert.Equal(64, session.Width);
        Assert.False(session.CanUndo);
        Assert.False(session.HasChanges);
    }

    // 자르기는 영역 선택만으로 실행되지 않고 확정해야 합성 이미지와 이력이 바뀝니다.
    [Fact]
    public void CropRequiresExplicitConfirmationAndCanBeCancelled()
    {
        using var session = CreateSession();
        session.SelectTool("Crop");
        session.PointerPressed(new SKPoint(5, 5)); session.PointerReleased(new SKPoint(25, 30));
        Assert.Equal(64, session.Width);
        Assert.NotNull(session.PendingRegion);
        Assert.False(session.CanUndo);
        session.CancelInteraction();
        Assert.Null(session.PendingRegion);
        Assert.False(session.Execute("Crop"));
        session.PointerPressed(new SKPoint(5, 5)); session.PointerReleased(new SKPoint(25, 30));
        Assert.True(session.Execute("Crop"));
        Assert.Equal(20, session.Width);
        Assert.Equal(25, session.Height);
        session.Undo();
        Assert.Equal(64, session.Width);
        Assert.False(session.CanUndo);
    }

    // 중간 구간 제거는 한 축만 드래그해도 설정한 방향 전체 띠를 정확히 제거합니다.
    [Theory]
    [InlineData("가로 구간", 64, 38)]
    [InlineData("세로 구간", 54, 48)]
    public void CutOutUsesChosenAxis(string direction, int width, int height)
    {
        using var session = CreateSession();
        session.SelectTool("CutOut");
        session.SetOption("CutOut.direction", direction);
        session.PointerPressed(new SKPoint(10, 10));
        session.PointerReleased(direction == "가로 구간" ? new SKPoint(10, 20) : new SKPoint(20, 10));
        Assert.Equal(64, session.Width);
        Assert.True(session.Execute("CutOut"));
        Assert.Equal(width, session.Width);
        Assert.Equal(height, session.Height);
        session.Undo();
        Assert.Equal(64, session.Width);
        Assert.Equal(48, session.Height);
    }

    // 실행 중 사용자가 편집하면 예전 효과 결과가 새 상태를 덮어쓰지 않습니다.
    [Fact]
    public async Task StaleEffectIsDiscarded()
    {
        using var session = CreateSession();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var effect = new BlockingEffect(started, release);
        var applying = session.ApplyEffectAsync(effect, CancellationToken.None);
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
        DrawRectangle(session);
        release.Set();
        Assert.False(await applying);
        Assert.Single(session.Core.Annotations);
        session.Undo();
        Assert.False(session.CanUndo);
    }

    // 번호 도구는 생성마다 원본의 시작 번호를 증가시킵니다.
    [Fact]
    public void StepNumbersIncrement()
    {
        using var session = CreateSession();
        session.SelectTool("Step");
        session.SetOption("Step.number", 7);
        session.PointerPressed(new SKPoint(2, 2)); session.PointerReleased(new SKPoint(15, 15));
        session.Core.Deselect();
        session.PointerPressed(new SKPoint(40, 40)); session.PointerReleased(new SKPoint(55, 55));
        session.Core.Deselect();
        session.PointerPressed(new SKPoint(22, 2)); session.PointerReleased(new SKPoint(35, 15));
        Assert.Equal(new[] { 7, 8, 9 }, session.Core.Annotations.OfType<NumberAnnotation>().Select(a => a.Number));
    }

    // 포인터 클릭만으로 선택한 주석을 유지하고 불필요한 이력을 추가하지 않습니다.
    [Fact]
    public void SelectionClickDoesNotAddHistory()
    {
        using var session = CreateSession();
        DrawRectangle(session);
        session.SelectTool("Select");
        session.PointerPressed(new SKPoint(25, 25)); session.PointerReleased(new SKPoint(25, 25));
        Assert.NotNull(session.Core.SelectedAnnotation);
        Assert.Equal("Rectangle", session.GetSelectedToolId());
        session.Undo();
        Assert.Empty(session.Core.Annotations);
        Assert.False(session.CanUndo);
    }

    // 공개 옵션은 NaN·무한대·지원 범위를 벗어난 숫자를 거부합니다.
    [Theory]
    [InlineData("fontSize", double.NaN)]
    [InlineData("Resize.width", double.PositiveInfinity)]
    [InlineData("Step.number", -1)]
    [InlineData("Emoji.size", 4096)]
    public void InvalidNumericOptionsAreRejected(string key, double value)
    {
        using var session = CreateSession();
        Assert.Throws<ArgumentOutOfRangeException>(() => session.SetOption(key, value));
        Assert.False(session.HasChanges);
    }

    // 취소된 대기 효과는 실행 중인 효과와 병렬 실행되거나 추가 결과를 만들지 않습니다.
    [Fact]
    public async Task CancelledQueuedEffectNeverStarts()
    {
        using var session = CreateSession();
        using var firstStarted = new ManualResetEventSlim();
        using var firstRelease = new ManualResetEventSlim();
        using var secondStarted = new ManualResetEventSlim();
        using var secondRelease = new ManualResetEventSlim(true);
        using var cancellation = new CancellationTokenSource();
        var first = session.PreviewEffectAsync(new BlockingEffect(firstStarted, firstRelease), CancellationToken.None);
        Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(5)));
        var second = session.PreviewEffectAsync(new BlockingEffect(secondStarted, secondRelease), cancellation.Token);
        Assert.False(secondStarted.IsSet);
        cancellation.Cancel();
        firstRelease.Set();
        using var firstResult = await first;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await second);
        Assert.False(secondStarted.IsSet);
    }

    // 테스트마다 독립된 흰색 원본 세션을 만듭니다.
    private static ShareXEditorSession CreateSession() => new(CreatePng());

    // 작은 흰색 PNG를 만들어 파일이나 사용자 화면에 의존하지 않게 합니다.
    private static byte[] CreatePng()
    {
        using var bitmap = new SKBitmap(64, 48);
        bitmap.Erase(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    // 드래그로 사각형을 추가하는 실제 입력 경로를 반복 사용합니다.
    private static void DrawRectangle(ShareXEditorSession session)
    {
        session.SelectTool("Rectangle");
        session.PointerPressed(new SKPoint(10, 10));
        session.PointerMoved(new SKPoint(40, 35));
        session.PointerReleased(new SKPoint(40, 35));
    }

    private sealed class BlockingEffect(ManualResetEventSlim started, ManualResetEventSlim release) : ImageEffect
    {
        public override string Name => "대기 효과";
        public override ImageEffectCategory Category => ImageEffectCategory.Filters;
        public override string IconKey => "";

        // 동시 편집 시점을 고정하여 오래된 비동기 결과 폐기를 재현합니다.
        public override SKBitmap Apply(SKBitmap source)
        {
            started.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("테스트 효과 해제 대기 시간이 초과되었습니다.");
            var result = source.Copy(); result.Erase(SKColors.Blue); return result;
        }
    }
}
