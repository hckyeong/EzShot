using EzShot.ImageEditing.ShareX;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class BucketFillTests
{
    // 검은 경계를 건너뛰지 않으며 전체 모드는 떨어진 같은 색 영역도 채웁니다.
    [Fact]
    public async Task ContiguousFillStopsAtBoundaryAndGlobalFillCrossesIt()
    {
        using var session = Create(12,8,(x,_)=>x==5 ? SKColors.Black : SKColors.White);
        var original=session.RenderPng();
        Assert.True(await session.FillPixelsAsync(new(1,1),SKColors.Red,0));
        using(var image=session.Render())
        {
            Assert.Equal(SKColors.Red,image.GetPixel(1,1));
            Assert.Equal(SKColors.Black,image.GetPixel(5,1));
            Assert.Equal(SKColors.White,image.GetPixel(8,1));
        }
        var filled=session.RenderPng();
        session.Undo(); Assert.Equal(original,session.RenderPng());
        session.Redo(); Assert.Equal(filled,session.RenderPng());
        session.Undo();
        Assert.True(await session.FillPixelsAsync(new(1,1),SKColors.Blue,0,contiguous:false));
        using var result=session.Render();
        Assert.Equal(SKColors.Blue,result.GetPixel(8,1));
        Assert.Equal(SKColors.Black,result.GetPixel(5,1));
    }

    // 허용 범위는 이웃 픽셀이 아니라 처음 클릭한 색에 고정하여 점진적인 색 번짐을 막습니다.
    [Fact]
    public async Task ToleranceUsesSeedColorAndFourWayConnectivity()
    {
        using var session=Create(4,4,(x,y)=>new SKColor((byte)(100+x*10),(byte)(100+x*10),(byte)(100+x*10)));
        Assert.True(await session.FillPixelsAsync(new(0,0),SKColors.Red,15));
        using var result=session.Render();
        Assert.Equal(SKColors.Red,result.GetPixel(1,3));
        Assert.Equal(new SKColor(120,120,120),result.GetPixel(2,3));
        using var diagonal=Create(3,3,(x,y)=>x==y ? SKColors.White : SKColors.Black);
        await diagonal.FillPixelsAsync(new(0,0),SKColors.Red,0);
        using var diagonallyFilled=diagonal.Render();
        Assert.Equal(SKColors.White,diagonallyFilled.GetPixel(1,1));
    }

    // 선택 경계 바깥 클릭은 무시하고 올가미 안의 연결 픽셀만 채운 상태로 보존합니다.
    [Fact]
    public async Task SelectionClipsFillAndOutsideClickDoesNotCreateHistory()
    {
        using var session=Create(40,30,(_,_)=>SKColors.White);
        SKPoint[] selection=[new(5,5),new(30,5),new(5,25)];
        Assert.False(await session.FillPixelsAsync(new(35,20),SKColors.Red,selection:selection));
        Assert.False(session.CanUndo);
        Assert.True(await session.FillPixelsAsync(new(7,7),SKColors.Red,selection:selection));
        using var result=session.Render();
        Assert.Equal(SKColors.Red,result.GetPixel(7,7));
        Assert.Equal(SKColors.White,result.GetPixel(28,22));
        Assert.Equal(SKColors.White,result.GetPixel(1,1));
    }

    // 투명 영역도 채우며 색상 알파와 불투명도를 곱해 기존 픽셀 위에 합성합니다.
    [Fact]
    public async Task FillPreservesOpacityAndDoesNotLeakAcrossTransparency()
    {
        using var session=Create(8,4,(x,_)=>x<4 ? SKColors.Transparent : SKColors.Blue);
        Assert.True(await session.FillPixelsAsync(new(0,0),SKColors.Red.WithAlpha(128),255,50));
        using(var result=session.Render())
        {
            Assert.Equal(new SKColor(255,0,0,64),result.GetPixel(0,0));
            Assert.Equal(SKColors.Blue,result.GetPixel(7,0));
        }
        Assert.True(await session.FillPixelsAsync(new(7,0),SKColors.Red,0,50));
        using var blended=session.Render();
        Assert.Equal(new SKColor(128,0,127),blended.GetPixel(7,0));
    }

    // 합성된 도형을 경계로 판정하며 실행 취소는 채우기 전의 편집 객체도 복원합니다.
    [Fact]
    public async Task MergedAnnotationsParticipateAndUndoRestoresObjects()
    {
        using var session=Create(80,60,(_,_)=>SKColors.White);
        session.SelectTool("Rectangle"); session.SetOption("color","#FF000000"); session.SetOption("thickness",4d);
        session.PointerPressed(new(10,10)); session.PointerMoved(new(50,40)); session.PointerReleased(new(50,40));
        var id=Assert.Single(session.Core.Annotations).Id;
        var original=session.RenderPng();
        Assert.True(await session.FillPixelsAsync(new(20,20),SKColors.Red,0));
        using var result=session.Render();
        Assert.Equal(SKColors.Red,result.GetPixel(20,20));
        Assert.Equal(SKColors.White,result.GetPixel(1,1));
        session.Undo();
        Assert.Equal(id,Assert.Single(session.Core.Annotations).Id);
        Assert.Equal(original,session.RenderPng());
    }

    // 취소·동일 색·범위 밖·잘못된 입력은 원본과 이력을 변경하지 않습니다.
    [Fact]
    public async Task NoOpCancellationAndInvalidInputDoNotCommit()
    {
        using var session=Create(12,8,(_,_)=>SKColors.White);
        var original=session.RenderPng();
        Assert.False(await session.FillPixelsAsync(new(1,1),SKColors.White));
        Assert.False(await session.FillPixelsAsync(new(-1,0),SKColors.Red));
        Assert.False(await session.FillPixelsAsync(new(1,1),SKColors.Red,opacity:0));
        using var cancellation=new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>session.FillPixelsAsync(new(1,1),SKColors.Red,cancellationToken:cancellation.Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(()=>session.FillPixelsAsync(new(float.NaN,0),SKColors.Red));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(()=>session.FillPixelsAsync(new(1,1),SKColors.Red,tolerance:256));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(()=>session.FillPixelsAsync(new(1,1),SKColors.Red,opacity:double.NaN));
        await Assert.ThrowsAsync<ArgumentException>(()=>session.FillPixelsAsync(new(1,1),SKColors.Red,selection:[]));
        Assert.False(session.CanUndo); Assert.Equal(original,session.RenderPng());
    }

    // 넓은 단색 영역은 재귀 호출 없이 가장 먼 모서리까지 채웁니다.
    [Fact]
    public async Task LargeSolidAreaFillsWithoutRecursiveStack()
    {
        using var bitmap=new SKBitmap(2048,2048); bitmap.Erase(SKColors.White);
        using var image=SKImage.FromBitmap(bitmap); using var data=image.Encode(SKEncodedImageFormat.Png,100);
        using var session=new ShareXEditorSession(data.ToArray());
        Assert.True(await session.FillPixelsAsync(new(1024,1024),SKColors.Green,0));
        using var result=session.Render();
        Assert.Equal(SKColors.Green,result.GetPixel(0,0)); Assert.Equal(SKColors.Green,result.GetPixel(2047,2047));
    }

    // 구역 경계와 알파를 직접 지정한 작은 비트맵으로 독립 세션을 만듭니다.
    private static ShareXEditorSession Create(int width,int height,Func<int,int,SKColor> color)
    {
        using var bitmap=new SKBitmap(width,height);
        for(int y=0;y<height;y++) for(int x=0;x<width;x++) bitmap.SetPixel(x,y,color(x,y));
        using var image=SKImage.FromBitmap(bitmap); using var data=image.Encode(SKEncodedImageFormat.Png,100);
        return new ShareXEditorSession(data.ToArray());
    }
}
