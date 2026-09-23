using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class AnnotationInteractionTests
{
    // 호스트 옵션 범위 밖의 직접 코어 변경으로 교체된 효과도 동기 캐시를 복원합니다.
    [Fact]
    public void ExternalSelectedReplacementRestoresEffectCache()
    {
        using var session = CreateSession();
        var blur = CreateAnnotation("Blur");
        session.Core.AddAnnotation(blur);
        session.Core.Select(blur);
        session.EnableAnnotationPreview();
        session.BeginAnnotationOptionInteraction();
        session.SetOption("Blur.strength", 15d);
        session.Core.ChangeSelectedAnnotation(annotation => ((BlurAnnotation)annotation).Amount = 17);
        Assert.Null(session.GetAnnotationInteraction());
        var changed = Assert.IsType<BlurAnnotation>(session.Core.SelectedAnnotation);
        Assert.Equal(17, changed.Amount);
        Assert.NotNull(changed.EffectBitmap);
    }

    // 표시 사용을 끄면 현재 효과 캐시를 즉시 복원하고 남은 입력을 기존 동기 경로로 처리합니다.
    [Fact]
    public void DisablingPreviewRestoresSynchronousPendingEffect()
    {
        using var session = CreateSession();
        session.EnableAnnotationPreview();
        session.SelectTool("Blur");
        session.PointerPressed(new(10, 10));
        session.PointerMoved(new(60, 60));
        var effect = Assert.IsType<BlurAnnotation>(session.Core.PendingAnnotation);
        Assert.Null(effect.EffectBitmap);
        session.EnableAnnotationPreview(false);
        Assert.Null(session.GetAnnotationInteraction());
        Assert.NotNull(effect.EffectBitmap);
        session.PointerMoved(new(70, 70));
        Assert.NotNull(effect.EffectBitmap);
        session.PointerReleased(new(70, 70));
        Assert.Single(session.Core.Annotations);
    }

    // 옵션 표시 취소를 알리되 이미 적용한 값과 이력을 되돌리지 않습니다.
    [Fact]
    public void CancellingOptionDisplayNotifiesAndPreservesCommittedValue()
    {
        using var session = CreateSession();
        var blur = CreateAnnotation("Blur");
        session.Core.AddAnnotation(blur);
        session.Core.Select(blur);
        session.EnableAnnotationPreview();
        session.BeginAnnotationOptionInteraction();
        session.SetOption("Blur.strength", 15d);
        int changes = 0;
        session.Changed += () => changes++;
        session.CancelInteraction();
        Assert.True(changes > 0);
        Assert.Null(session.GetAnnotationInteraction());
        Assert.Equal(15, ((BlurAnnotation)session.Core.SelectedAnnotation!).Amount);
        Assert.NotNull(((BlurAnnotation)session.Core.SelectedAnnotation!).EffectBitmap);
    }

    // 표시를 명시적으로 켠 세션만 새 주석 작업을 분리하고 종료 시 원본 이력을 유지합니다.
    [Theory]
    [InlineData("Text")]
    [InlineData("SpeechBalloon")]
    [InlineData("Step")]
    [InlineData("Emoji")]
    [InlineData("Cursor")]
    [InlineData("Highlight")]
    [InlineData("SmartEraser")]
    [InlineData("Blur")]
    [InlineData("Pixelate")]
    [InlineData("Magnify")]
    [InlineData("Spotlight")]
    public void NewAnnotationMaintainsOnePreviewUntilRelease(string tool)
    {
        using var session = CreateSession();
        session.EnableAnnotationPreview();
        session.SelectTool(tool);
        if (tool is "Text" or "SpeechBalloon") session.SetOption(tool + ".text", "첫 줄\n다음 줄");
        session.PointerPressed(new(15, 15));
        var preview = Assert.IsType<AnnotationInteractionSnapshot>(session.GetAnnotationInteraction());
        Assert.True(preview.IsPointerInteraction);
        for (int i = 0; i < 12; i++)
        {
            session.PointerMoved(new(90 + i, 70 + i));
            Assert.Same(preview, session.GetAnnotationInteraction());
        }
        session.PointerReleased(new(120, 100));
        Assert.Null(session.GetAnnotationInteraction());
        Assert.False(session.IsAnnotationInteractionCurrent(preview));
        Assert.Single(session.Core.Annotations);
        using var expected = session.Render();
        session.Undo();
        Assert.Empty(session.Core.Annotations);
        session.Redo();
        using var restored = session.Render();
        Assert.True(expected.GetPixelSpan().SequenceEqual(restored.GetPixelSpan()));
    }

    // UI 표시를 켜지 않은 기존 호출자는 이동 즉시 효과 비트맵을 받습니다.
    [Theory]
    [InlineData("Highlight")]
    [InlineData("Blur")]
    [InlineData("Pixelate")]
    [InlineData("Magnify")]
    public void DefaultSessionKeepsSynchronousEffectContract(string tool)
    {
        using var session = CreateSession();
        session.SelectTool(tool);
        session.PointerPressed(new(10, 10));
        session.PointerMoved(new(80, 70));
        Assert.Null(session.GetAnnotationInteraction());
        Assert.NotNull(Assert.IsAssignableFrom<BaseEffectAnnotation>(session.Core.PendingAnnotation).EffectBitmap);
    }

    // 호스트가 표시를 소유하면 포인터의 효과 계산을 미루고 확정 때 정상 캐시를 복원합니다.
    [Theory]
    [InlineData("Highlight")]
    [InlineData("Blur")]
    [InlineData("Pixelate")]
    [InlineData("Magnify")]
    public void OptInDefersInteractiveEffectAndRestoresCommittedCache(string tool)
    {
        using var optimized = CreateSession();
        using var baseline = CreateSession();
        optimized.EnableAnnotationPreview();
        foreach (var session in new[] { baseline, optimized })
        {
            session.SelectTool(tool);
            session.PointerPressed(new(10, 10));
            session.PointerMoved(new(80, 70));
        }
        var effect = Assert.IsAssignableFrom<BaseEffectAnnotation>(optimized.Core.PendingAnnotation);
        Assert.Null(effect.EffectBitmap);
        using (var before = baseline.Render())
        using (var after = optimized.Render()) Assert.True(before.GetPixelSpan().SequenceEqual(after.GetPixelSpan()));
        optimized.PointerReleased(new(80, 70));
        baseline.PointerReleased(new(80, 70));
        Assert.NotNull(effect.EffectBitmap);
        using var expected = baseline.Render();
        using var actual = optimized.Render();
        Assert.True(expected.GetPixelSpan().SequenceEqual(actual.GetPixelSpan()));
    }

    // 선택한 기존 주석의 이동에도 새 생성과 다른 표시 작업을 등록하고 취소 시 복원합니다.
    [Theory]
    [InlineData("Text")]
    [InlineData("SpeechBalloon")]
    [InlineData("Step")]
    [InlineData("Image")]
    [InlineData("Highlight")]
    [InlineData("SmartEraser")]
    [InlineData("Blur")]
    [InlineData("Pixelate")]
    [InlineData("Magnify")]
    [InlineData("Spotlight")]
    public void ExistingAnnotationMoveCanCancelWithoutLeavingPreview(string tool)
    {
        using var session = CreateSession();
        var annotation = CreateAnnotation(tool);
        session.Core.AddAnnotation(annotation);
        session.EnableAnnotationPreview();
        session.SelectTool("Select");
        session.Core.Select(annotation);
        using var original = session.Render();
        var press = annotation is NumberAnnotation ? annotation.StartPoint : new SKPoint(105, 75);
        session.PointerPressed(press);
        var state = Assert.IsType<AnnotationInteractionSnapshot>(session.GetAnnotationInteraction());
        Assert.Same(annotation, state.ActiveAnnotation);
        session.PointerMoved(press + new SKPoint(7, 7));
        Assert.Same(state, session.GetAnnotationInteraction());
        session.CancelInteraction();
        Assert.Null(session.GetAnnotationInteraction());
        using var cancelled = session.Render();
        Assert.True(original.GetPixelSpan().SequenceEqual(cancelled.GetPixelSpan()));
    }

    // 옵션마다 생성되는 새 인스턴스를 같은 표시 작업에 연결하되 각 실행 취소 단위를 보존합니다.
    [Fact]
    public void OptionChangesKeepBackgroundAndIndividualHistory()
    {
        using var session = CreateSession();
        var blur = new BlurAnnotation { StartPoint = new(40, 40), EndPoint = new(180, 120), Amount = 10 };
        session.Core.AddAnnotation(blur);
        session.Core.Select(blur);
        session.EnableAnnotationPreview();
        session.BeginAnnotationOptionInteraction();
        var state = Assert.IsType<AnnotationInteractionSnapshot>(session.GetAnnotationInteraction());
        Assert.False(state.IsPointerInteraction);
        foreach (double amount in new[] { 12d, 14d, 16d })
        {
            session.SetOption("Blur.strength", amount);
            Assert.Same(state, session.GetAnnotationInteraction());
            Assert.Same(session.Core.SelectedAnnotation, state.ActiveAnnotation);
            Assert.Null(((BlurAnnotation)state.ActiveAnnotation).EffectBitmap);
        }
        session.EndAnnotationOptionInteraction();
        Assert.Null(session.GetAnnotationInteraction());
        Assert.NotNull(((BlurAnnotation)session.Core.SelectedAnnotation!).EffectBitmap);
        session.Undo();
        Assert.Equal(14, Assert.IsType<BlurAnnotation>(Assert.Single(session.Core.Annotations)).Amount);
        session.Undo();
        Assert.Equal(12, Assert.IsType<BlurAnnotation>(Assert.Single(session.Core.Annotations)).Amount);
        session.Redo();
        Assert.Equal(14, Assert.IsType<BlurAnnotation>(Assert.Single(session.Core.Annotations)).Amount);
    }

    // 외부 문서 교체 뒤의 해제·취소는 최신 주석을 오래된 시작 목록으로 되돌리지 않습니다.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExternalReplacementRejectsOldPointerAndOptionStates(bool pointer)
    {
        using var session = CreateSession();
        session.EnableAnnotationPreview();
        var original = CreateAnnotation("Blur");
        session.Core.AddAnnotation(original);
        session.Core.Select(original);
        if (pointer) { session.PointerPressed(new(105, 75)); session.PointerMoved(new(110, 80)); }
        else session.BeginAnnotationOptionInteraction();
        var state = Assert.IsType<AnnotationInteractionSnapshot>(session.GetAnnotationInteraction());
        var replacement = new RectangleAnnotation { StartPoint = new(5, 5), EndPoint = new(25, 25), FillColor = "#FF00FF00" };
        session.Core.RestoreAnnotations([replacement], true);
        Assert.False(session.IsAnnotationInteractionCurrent(state));
        session.PointerReleased(new(150, 150));
        session.CancelInteraction();
        Assert.Equal(replacement.Id, Assert.Single(session.Core.Annotations).Id);
    }

    // 원본 교체는 현재 배경 식별자를 무효화하며 후속 입력이 새 원본을 보존합니다.
    [Fact]
    public void SourceReplacementInvalidatesPendingDisplay()
    {
        using var session = CreateSession();
        session.EnableAnnotationPreview();
        session.SelectTool("Blur");
        session.PointerPressed(new(10, 10));
        session.PointerMoved(new(60, 60));
        var state = session.GetAnnotationInteraction()!;
        var source = new SKBitmap(240, 160);
        source.Erase(SKColors.Blue);
        session.Core.UpdateSourceImage(source);
        Assert.False(session.IsAnnotationInteractionCurrent(state));
        session.CancelInteraction();
        Assert.Equal(SKColors.Blue, session.Core.SourceImage!.GetPixel(0, 0));
    }

    // 기존 펜의 표시와 새 주석 표시가 동시에 등록되지 않습니다.
    [Theory]
    [InlineData("Pen")]
    [InlineData("Rectangle")]
    [InlineData("Ellipse")]
    [InlineData("Line")]
    [InlineData("Arrow")]
    public void ExistingDrawingFastPathRemainsExclusive(string tool)
    {
        using var session = CreateSession();
        session.EnableAnnotationPreview();
        session.SelectTool(tool);
        session.PointerPressed(new(10, 10));
        session.PointerMoved(new(70, 80));
        Assert.NotNull(session.GetDrawingInteraction());
        Assert.Null(session.GetAnnotationInteraction());
    }

    // 선택 시 실제 도구별 객체를 준비하되 이미지 자원은 해당 주석에만 소유시킵니다.
    private static Annotation CreateAnnotation(string tool)
    {
        Annotation annotation = tool switch
        {
            "Text" => new TextAnnotation { Text = "주석 내용", FontSize = 22 },
            "SpeechBalloon" => new SpeechBalloonAnnotation { Text = "말풍선", FontSize = 22, TailPoint = new(175, 145) },
            "Step" => new NumberAnnotation { Number = 1, FontSize = 22 },
            "Image" => new ImageAnnotation(),
            "Highlight" => new HighlightAnnotation(),
            "SmartEraser" => new SmartEraserAnnotation(),
            "Blur" => new BlurAnnotation(),
            "Pixelate" => new PixelateAnnotation(),
            "Magnify" => new MagnifyAnnotation(),
            "Spotlight" => new SpotlightAnnotation(),
            _ => throw new ArgumentOutOfRangeException(nameof(tool))
        };
        if (annotation is ImageAnnotation image)
        {
            var bitmap = new SKBitmap(20, 20);
            bitmap.Erase(SKColors.Green);
            image.SetImage(bitmap);
        }
        annotation.StartPoint = new(40, 40);
        annotation.EndPoint = new(180, 120);
        return annotation;
    }

    // 테스트 세션마다 좌표에 따라 색이 다른 작은 원본을 독립적으로 만듭니다.
    private static ShareXEditorSession CreateSession()
    {
        using var bitmap = new SKBitmap(240, 160, SKColorType.Bgra8888, SKAlphaType.Premul);
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++) bitmap.SetPixel(x, y, new SKColor((byte)x, (byte)y, (byte)(x ^ y)));
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new ShareXEditorSession(data.ToArray());
    }
}
