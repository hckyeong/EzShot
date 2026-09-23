using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class ContentVersionTests
{
    // 도구와 주석 선택 및 제자리 본문 클릭은 합성 캐시 버전을 바꾸지 않습니다.
    [Fact]
    public void SelectionAndToolChangesKeepContentVersion()
    {
        using var session = CreateSession();
        session.InsertImage(CreatePng(), new(20, 20));
        var selected = session.Core.SelectedAnnotation;
        long version = session.ContentVersion;
        session.Core.Deselect();
        session.Core.Select(selected);
        session.SelectTool("Rectangle");
        session.SelectTool("Select");
        session.PointerPressed(new(50, 50));
        session.PointerReleased(new(50, 50));
        Assert.Equal(version, session.ContentVersion);
    }

    // 내용 변경 알림을 받는 시점에는 이미 새 내용 버전을 읽을 수 있습니다.
    [Fact]
    public void CommittedMutationsAdvanceVersionBeforeChangedNotification()
    {
        using var session = CreateSession();
        long observed = session.ContentVersion;
        session.Changed += () => observed = session.ContentVersion;
        AssertAdvances(session, () => session.InsertImage(CreatePng(), new(10, 10)));
        Assert.Equal(session.ContentVersion, observed);
        Guid id = session.Core.SelectedAnnotation!.Id;
        AssertAdvances(session, () => session.MoveImage(id, new(15, 15)));
        Assert.Equal(session.ContentVersion, observed);
        AssertAdvances(session, () => session.SetOption("thickness", 8d));
        AssertAdvances(session, session.Undo);
        AssertAdvances(session, session.Redo);
        AssertAdvances(session, () => session.MoveImage(id, new(-10, -10)));
        AssertAdvances(session, () => session.Execute("Flip"));
        AssertAdvances(session, session.Reset);
        Assert.Equal(session.ContentVersion, observed);
    }

    // 진행 중 도형의 생성과 이동 및 취소 복원도 합성 캐시를 무효화합니다.
    [Fact]
    public void DrawingAndCancellationAdvanceContentVersion()
    {
        using var session = CreateSession();
        session.SelectTool("Rectangle");
        AssertAdvances(session, () => session.PointerPressed(new(5, 5)));
        AssertAdvances(session, () => session.PointerMoved(new(25, 30)));
        AssertAdvances(session, session.CancelInteraction);
        Assert.Empty(session.Core.Annotations);
    }

    // 동작 전후 버전 증가를 검사하여 내용 알림 누락을 확인합니다.
    private static void AssertAdvances(ShareXEditorSession session, Action action)
    {
        long before = session.ContentVersion;
        action();
        Assert.True(session.ContentVersion > before);
    }

    // 내용 버전 검사에 필요한 작은 캔버스를 생성합니다.
    private static ShareXEditorSession CreateSession() => new(CreatePng());

    // 선택 손잡이와 본문이 떨어진 크기의 단색 이미지를 생성합니다.
    private static byte[] CreatePng()
    {
        using var bitmap = new SKBitmap(100, 100);
        bitmap.Erase(SKColors.Blue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
