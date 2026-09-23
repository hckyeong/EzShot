using ShareX.ImageEditor.Core.Annotations;
using ShareX.ImageEditor.Core.Editor;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class ImageMoveHistoryTests
{
    // 외부 주석 교체가 이력을 유지해도 양쪽 위치 이력은 이전 문서와 선택을 복원합니다.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExternalReplacementPreservesPositionHistoryInBothDirections(bool redoFirst)
    {
        using var session = CreateSession();
        Guid id = session.Core.Annotations[0].Id;
        Guid initialSelection = session.Core.SelectedAnnotation!.Id;
        byte[] initial = session.RenderPng();
        session.MoveImage(id, new(24, 28));
        session.MoveImage(id, new(32, 36));
        byte[] final = session.RenderPng();
        session.Undo();
        session.Core.RestoreAnnotations(Array.Empty<Annotation>(), resetHistory: false);
        byte[] empty = session.RenderPng();
        if (redoFirst)
        {
            session.Redo();
            Assert.Equal(final, session.RenderPng());
            Assert.Equal(id, session.Core.SelectedAnnotation?.Id);
            session.Undo();
        }
        else
        {
            session.Undo();
            Assert.Equal(initial, session.RenderPng());
            Assert.Equal(initialSelection, session.Core.SelectedAnnotation?.Id);
            session.Redo();
        }
        Assert.Equal(empty, session.RenderPng());
        Assert.Null(session.Core.SelectedAnnotation);
        if (redoFirst) session.Undo();
        else session.Redo();
        Assert.Equal(redoFirst ? initial : final, session.RenderPng());
    }

    // 이동과 양방향 이력은 모든 이미지 인스턴스와 픽셀 소유권을 유지합니다.
    [Fact]
    public void PositionHistoryPreservesEveryBitmapAndSelection()
    {
        using var session = CreateSession();
        var images = session.Core.Annotations.OfType<ImageAnnotation>().ToArray();
        var bitmaps = images.Select(image => image.ImageBitmap).ToArray();
        var pixels = images.Select(image => image.ImageBitmap!.GetPixelSpan().ToArray()).ToArray();
        session.Core.Select(images[1]);
        long revision = session.Revision;
        session.MoveImage(images[0].Id, new(24, 28));
        Assert.Equal(revision + 1, session.Revision);
        Assert.Same(images[0], session.Core.SelectedAnnotation);
        session.Undo();
        Assert.Equal(new SKPoint(10, 10), images[0].StartPoint);
        Assert.Same(images[1], session.Core.SelectedAnnotation);
        session.Redo();
        Assert.Equal(new SKPoint(24, 28), images[0].StartPoint);
        Assert.Same(images[0], session.Core.SelectedAnnotation);
        for (int i = 0; i < images.Length; i++)
        {
            Assert.Same(images[i], session.Core.Annotations[i]);
            Assert.Same(bitmaps[i], images[i].ImageBitmap);
            Assert.Equal(pixels[i], images[i].ImageBitmap!.GetPixelSpan().ToArray());
        }
    }

    // 삭제·속성·확장·복제 이력으로 인스턴스가 교체되어도 식별자로 이동을 복원합니다.
    [Theory]
    [InlineData("delete")]
    [InlineData("property")]
    [InlineData("expand")]
    [InlineData("duplicate")]
    [InlineData("effect")]
    public void PositionHistoryMixesWithSnapshotOperations(string operation)
    {
        using var session = CreateSession();
        var image = session.Core.Annotations.OfType<ImageAnnotation>().First();
        Guid id = image.Id;
        byte[] before = session.RenderPng();
        session.MoveImage(id, new(24, 28));
        byte[] moved = session.RenderPng();
        switch (operation)
        {
            case "delete": session.DeleteSelected(); break;
            case "property": session.Core.ChangeSelectedAnnotation(annotation => annotation.RotationAngle = 35); break;
            case "expand": session.MoveImage(id, new(-8, -9)); break;
            case "duplicate": session.DuplicateSelected(); break;
            case "effect": Assert.True(session.Execute("Flip")); break;
        }
        byte[] after = session.RenderPng();
        session.Undo();
        Assert.Equal(moved, session.RenderPng());
        Assert.Equal(id, session.Core.SelectedAnnotation?.Id);
        session.Undo();
        Assert.Equal(before, session.RenderPng());
        Assert.Equal(new SKPoint(10, 10), session.Core.Annotations.First(annotation => annotation.Id == id).StartPoint);
        session.Redo();
        Assert.Equal(moved, session.RenderPng());
        session.Redo();
        Assert.Equal(after, session.RenderPng());
    }

    // 이동 후 다른 이동은 다시 실행을 폐기하며 기존 주석 이력 개수 제한을 따릅니다.
    [Fact]
    public void PositionHistoryClearsRedoAndHonorsFiftyEntryLimit()
    {
        using var session = CreateSession();
        Guid id = session.Core.Annotations[0].Id;
        session.MoveImage(id, new(20, 20));
        session.Undo();
        Assert.True(session.CanRedo);
        session.MoveImage(id, new(21, 20));
        Assert.False(session.CanRedo);
        for (int i = 0; i < 55; i++) session.MoveImage(id, new(22 + i % 2, 20));
        int count = 0;
        while (session.CanUndo) { session.Undo(); count++; }
        Assert.Equal(50, count);
        Assert.Equal(2, session.Core.Annotations.Count);
    }

    // 본문 조회는 상태와 이력을 바꾸지 않고 선택 핸들 및 선택 본문 우선순위를 유지합니다.
    [Fact]
    public void ImageTargetUsesPointerSelectionPriorityWithoutMutation()
    {
        using var session = CreateSession();
        var images = session.Core.Annotations.OfType<ImageAnnotation>().ToArray();
        session.MoveImage(images[1].Id, new(10, 10));
        session.Core.Select(images[0]);
        long revision = session.Revision;
        Assert.Same(images[0], session.Core.GetImageMoveTarget(new(25, 25)));
        Assert.Null(session.Core.GetImageMoveTarget(new(10, 10)));
        Assert.Same(images[0], session.Core.SelectedAnnotation);
        Assert.Equal(revision, session.Revision);
        session.Core.Deselect();
        Assert.Same(images[1], session.Core.GetImageMoveTarget(new(25, 25)));
        session.Core.ActiveTool = EditorTool.Rectangle;
        Assert.Null(session.Core.GetImageMoveTarget(new(25, 25)));
        session.Core.Select(images[0]);
        Assert.Same(images[0], session.Core.GetImageMoveTarget(new(25, 25)));
    }

    // 일반 복제 계약은 위치 전용 이력과 무관하게 독립 픽셀 복제를 유지합니다.
    [Fact]
    public void OrdinaryImageCloneStillOwnsIndependentPixels()
    {
        using var session = CreateSession();
        var image = Assert.IsType<ImageAnnotation>(session.Core.Annotations[0]);
        using var clone = Assert.IsType<ImageAnnotation>(image.Clone());
        Assert.NotSame(image.ImageBitmap, clone.ImageBitmap);
        clone.ImageBitmap!.Erase(SKColors.Green);
        Assert.NotEqual(clone.ImageBitmap.GetPixel(1, 1), image.ImageBitmap!.GetPixel(1, 1));
    }

    // 겹침과 반투명 픽셀을 검증할 독립 이미지 두 개를 배치합니다.
    private static ShareXEditorSession CreateSession()
    {
        var session = new ShareXEditorSession(CreatePng(120, 100, SKColors.White));
        var png = CreatePng(30, 30, new SKColor(20, 80, 160, 128));
        session.InsertImage(png, new(10, 10));
        session.InsertImage(png, new(70, 50));
        return session;
    }

    // 지정 크기와 색상의 무손실 검증 이미지를 생성합니다.
    private static byte[] CreatePng(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
