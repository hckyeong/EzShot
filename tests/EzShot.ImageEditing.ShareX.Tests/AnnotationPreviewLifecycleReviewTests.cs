using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class AnnotationPreviewLifecycleReviewTests
{
    // 등록 전 입력 알림에서 새 문서로 교체되어도 뒤따르는 취소가 이전 문서를 복원하지 않습니다.
    [Fact]
    public void ReentrantReplacementDuringPressSurvivesCancel()
    {
        using var session = CreateSession();
        session.EnableAnnotationPreview();
        session.SelectTool("Blur");
        var replacement = new RectangleAnnotation { StartPoint = new(10, 10), EndPoint = new(40, 40) };
        bool replaced = false;
        session.Changed += () =>
        {
            if (replaced) return;
            replaced = true;
            session.Core.RestoreAnnotations([replacement], true);
        };
        session.PointerPressed(new(20, 20));
        Assert.True(replaced);
        session.CancelInteraction();
        Assert.Equal(replacement.Id, Assert.Single(session.Core.Annotations).Id);
    }

    // 확정 알림에서 문서를 교체한 뒤 이전 입력의 실행 취소 이력이 새 문서에 섞이지 않습니다.
    [Fact]
    public void ReentrantReplacementDuringReleasePreservesResetHistory()
    {
        using var session = CreateSession();
        session.EnableAnnotationPreview();
        session.SelectTool("Blur");
        session.PointerPressed(new(20, 20));
        session.PointerMoved(new(80, 70));
        var replacement = new RectangleAnnotation { StartPoint = new(10, 10), EndPoint = new(40, 40) };
        bool replaced = false;
        session.Changed += () =>
        {
            if (replaced || session.Core.PendingAnnotation == null || session.GetAnnotationInteraction() != null) return;
            replaced = true;
            session.Core.RestoreAnnotations([replacement], true);
        };
        session.PointerReleased(new(80, 70));
        Assert.True(replaced);
        Assert.Equal(replacement.Id, Assert.Single(session.Core.Annotations).Id);
        Assert.False(session.CanUndo);
    }

    // 옵션 표시가 외부 선택 변경으로 끝나도 남아 있는 확정 효과의 캐시를 복원합니다.
    [Fact]
    public void ExternalDeselectEndsDeferredEffectWithValidCache()
    {
        using var session = CreateSession();
        using var blur = new BlurAnnotation { StartPoint = new(20, 20), EndPoint = new(80, 70), Amount = 4 };
        session.Core.AddAnnotation(blur);
        session.Core.Select(blur);
        session.EnableAnnotationPreview();
        session.BeginAnnotationOptionInteraction();
        session.SetOption("Blur.strength", 8d);
        var updated = Assert.IsType<BlurAnnotation>(session.Core.SelectedAnnotation);
        Assert.Null(updated.EffectBitmap);
        session.Core.Deselect();
        Assert.Null(session.GetAnnotationInteraction());
        Assert.NotNull(updated.EffectBitmap);
    }

    // 재진입 없이 옵션 연속 변경을 종료하면 마지막 속성과 픽셀 캐시가 확정됩니다.
    [Fact]
    public void ContinuousOptionsCommitLastEffectCache()
    {
        using var session = CreateSession();
        var blur = new BlurAnnotation { StartPoint = new(20, 20), EndPoint = new(80, 70), Amount = 4 };
        session.Core.AddAnnotation(blur); session.Core.Select(blur);
        session.EnableAnnotationPreview(); session.BeginAnnotationOptionInteraction();
        for (int i = 5; i <= 15; i++) session.SetOption("Blur.strength", (double)i);
        session.EndAnnotationOptionInteraction();
        var updated = Assert.IsType<BlurAnnotation>(session.Core.SelectedAnnotation);
        Assert.Equal(15, updated.Amount); Assert.NotNull(updated.EffectBitmap);
    }

    // 작고 독립적인 색상 원본을 만든 뒤 세션에 인코딩 데이터를 전달합니다.
    private static ShareXEditorSession CreateSession()
    {
        using var bitmap = new SKBitmap(160, 120);
        bitmap.Erase(SKColors.Coral);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new ShareXEditorSession(data.ToArray());
    }
}
