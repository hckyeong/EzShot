using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class ModifierTests
{
    // 두 도형의 네 방향에서 정비율과 중심 조합 및 확정 결과가 동일한지 확인합니다.
    [Theory]
    [InlineData("Rectangle")]
    [InlineData("Ellipse")]
    public void DrawingModifiersPreserveCenterAndRatio(string tool)
    {
        foreach (var sx in new[] { -1, 1 }) foreach (var sy in new[] { -1, 1 })
        foreach (var shift in new[] { false, true }) foreach (var alt in new[] { false, true })
        {
            using var session = CreateSession();
            session.SelectTool(tool);
            session.SetInputModifiers(shift, alt);
            session.PointerPressed(new SKPoint(100,100));
            session.PointerMoved(new SKPoint(100+20*sx,100+30*sy));
            var preview = session.Core.PendingAnnotation!.GetBounds();
            session.PointerReleased(new SKPoint(100+20*sx,100+30*sy));
            var bounds = session.Core.Annotations.Single().GetBounds();
            Assert.Equal(preview,bounds);
            Assert.Equal((shift ? 30 : 20)*(alt ? 2 : 1),bounds.Width);
            Assert.Equal(30*(alt ? 2 : 1),bounds.Height);
            if (alt) { Assert.Equal(100,bounds.MidX); Assert.Equal(100,bounds.MidY); }
            session.Undo(); Assert.Empty(session.Core.Annotations);
            session.Redo(); Assert.Equal(bounds,session.Core.Annotations.Single().GetBounds());
        }
    }

    // 드래그 중 키를 바꾸면 시작점 기준으로 복원하고 경계에서도 중심을 유지합니다.
    [Fact]
    public void ChangingModifiersDoesNotAccumulateGeometry()
    {
        using var s=CreateSession(); s.SelectTool("Rectangle"); s.PointerPressed(new(10,10));
        s.SetInputModifiers(true,true); s.PointerMoved(new(40,50));
        Assert.Equal(new SKRect(0,0,20,20),s.Core.PendingAnnotation!.GetBounds());
        s.SetInputModifiers(false,false); s.PointerMoved(new(40,50));
        Assert.Equal(new SKRect(10,10,40,50),s.Core.PendingAnnotation!.GetBounds());
    }

    // 선과 화살표의 제한 각도·중심을 확인하고 직선의 픽셀 확정 후에도 표시 결과를 보존합니다.
    [Theory]
    [InlineData("Line",50,2)] [InlineData("Line",2,50)] [InlineData("Arrow",40,35)]
    public void LinesSnapAndDrawFromCenter(string tool,int x,int y)
    {
        using var s=CreateSession(); s.SelectTool(tool); s.SetInputModifiers(true,true);
        s.PointerPressed(new(100,100)); s.PointerMoved(new(100+x,100+y));
        var a=s.Core.PendingAnnotation!; var d=a.EndPoint-a.StartPoint;
        double angle=Math.Atan2(d.Y,d.X)*180/Math.PI;
        Assert.True(Math.Abs(angle/45-Math.Round(angle/45))<0.0001);
        Assert.Equal(100,(a.StartPoint.X+a.EndPoint.X)/2); Assert.Equal(100,(a.StartPoint.Y+a.EndPoint.Y)/2);
        using var preview = s.Render();
        s.PointerReleased(new(100+x,100+y));
        using var completed = s.Render();
        var expected = preview.GetPixelSpan(); var actual = completed.GetPixelSpan();
        for (int i = 0; i < expected.Length; i++) Assert.InRange(Math.Abs(expected[i] - actual[i]), 0, 2);
    }

    // 기존 객체의 종횡비·중심 크기 조절과 한 번의 취소를 확인합니다.
    [Fact]
    public void ResizePreservesOriginalRatioAndCenter()
    {
        using var s=CreateSession();
        var a=new RectangleAnnotation { StartPoint=new(80,90),EndPoint=new(120,110) };
        s.Core.AddAnnotation(a); s.Core.Select(a); s.SetInputModifiers(true,true);
        s.PointerPressed(new(120,110)); s.PointerReleased(new(140,130));
        var b=s.Core.SelectedAnnotation!.GetBounds(); Assert.Equal(2,b.Width/b.Height);
        Assert.Equal(100,b.MidX); Assert.Equal(100,b.MidY);
        s.Undo(); Assert.Equal(new SKRect(80,90,120,110),s.Core.SelectedAnnotation!.GetBounds());
    }

    // 방향 제한 이동과 픽셀 이동이 객체 크기를 바꾸지 않는지 확인합니다.
    [Fact]
    public void MovementLocksAxisAndNudgesPixels()
    {
        using var s=CreateSession(); var a=new RectangleAnnotation { StartPoint=new(40,40),EndPoint=new(100,100) };
        s.Core.AddAnnotation(a); s.Core.Select(a); s.SetInputModifiers(true,false);
        s.PointerPressed(new(70,70)); s.PointerReleased(new(100,80));
        Assert.Equal(new SKRect(70,40,130,100),s.Core.SelectedAnnotation!.GetBounds());
        s.NudgeSelected(new(10,0)); Assert.Equal(80,s.Core.SelectedAnnotation!.GetBounds().Left);
        s.Undo(); Assert.Equal(70,s.Core.SelectedAnnotation!.GetBounds().Left);
    }

    // 회전 손잡이의 Shift 제한을 해제하면 자유 각도로 즉시 돌아갑니다.
    [Fact]
    public void RotationSnapsToFifteenDegrees()
    {
        using var s=CreateSession(); var a=new RectangleAnnotation { StartPoint=new(70,70),EndPoint=new(130,130) };
        s.Core.AddAnnotation(a); s.Core.Select(a);
        s.PointerPressed(s.Core.GetSelectionHandles().Last()); s.SetInputModifiers(true,false);
        s.PointerMoved(new(130,50)); Assert.Equal(30,s.Core.SelectedAnnotation!.RotationAngle);
        s.SetInputModifiers(false,false); s.PointerReleased(new(130,50));
        Assert.InRange(s.Core.SelectedAnnotation!.RotationAngle,30.9f,31.1f);
    }

    // 중심 크기 조절이 캔버스 경계에서도 종횡비와 중심을 보존합니다.
    [Fact]
    public void CenterResizeFitsWithoutLosingRatio()
    {
        using var s=CreateSession(); var a=new RectangleAnnotation { StartPoint=new(5,5),EndPoint=new(35,35) };
        s.Core.AddAnnotation(a); s.Core.Select(a); s.SetInputModifiers(true,true);
        s.PointerPressed(new(35,35)); s.PointerReleased(new(100,100));
        Assert.Equal(new SKRect(0,0,40,40),s.Core.SelectedAnnotation!.GetBounds());
    }

    // 실제 PNG 세션으로 입력과 이력을 검증합니다.
    private static ShareXEditorSession CreateSession()
    {
        using var b=new SKBitmap(200,200); b.Erase(SKColors.White);
        using var image=SKImage.FromBitmap(b); using var data=image.Encode(SKEncodedImageFormat.Png,100);
        return new ShareXEditorSession(data.ToArray());
    }
}
