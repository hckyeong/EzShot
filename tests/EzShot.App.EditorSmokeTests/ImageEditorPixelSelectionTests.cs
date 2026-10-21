using EzShot.App.Views;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SkiaSharp;
using Windows.System;

internal sealed partial class SmokeApplication
{
    // 실제 선택 도구·단축키·분리 표시·줌·확정·실행 취소 경로를 숨김 창에서 검증합니다.
    private static async Task PixelSelectionRectangle(ImageEditorWindow window, ShareXEditorSession session)
    {
        byte[] before = session.RenderPng();
        await Step(window,session,"사각형 선택과 Ctrl+T",()=>
        {
            Invoke(window,"HandlePixelSelectionKey",VirtualKey.M,false,false);
            Invoke(window,"ApplyImageSurfaceZoom",1d);
            Check((bool)Invoke(window,"TryBeginPixelPointer",new SKPoint(20,20))!,"영역 선택이 시작되지 않았습니다.");
            Invoke(window,"CompletePixelPointer",new SKPoint(80,60));
            Check(session.Core.Annotations.Count==0,"선택만으로 객체가 생성됐습니다.");
            Invoke(window,"HandlePixelSelectionKey",VirtualKey.T,true,false);
            Check(Field(window,"_pixelTransform") is PixelSelectionTransform,"자유 변형이 시작되지 않았습니다.");
        });
        await Step(window,session,"연속 이동 중 배경·전경 재사용",()=>
        {
            var transform = (PixelSelectionTransform)Field(window,"_pixelTransform")!;
            var foreground = ((Image)Field(window,"PixelTransformImage")!).Source;
            var background = ((Image)Field(window,"SourceImage")!).Source;
            var version = session.ContentVersion;
            foreach (var zoom in new[] { .25d, 2d, 1d })
            {
                Invoke(window,"ApplyImageSurfaceZoom",zoom);
                var image=(Image)Field(window,"PixelTransformImage")!;
                Check(Math.Abs(image.Width-transform.Bounds.Width*zoom)<.001 && Math.Abs(Canvas.GetLeft(image)-transform.Bounds.Left*zoom)<.001,"배율 변경 후 선택 픽셀 위치가 어긋났습니다.");
            }
            for(int i=0;i<100;i++)
            {
                transform.Nudge(new SKPoint(1,0));
                Invoke(window,"UpdatePixelTransformDisplay");
            }
            Check(ReferenceEquals(foreground,((Image)Field(window,"PixelTransformImage")!).Source) && ReferenceEquals(background,((Image)Field(window,"SourceImage")!).Source),"드래그 중 전체 표시 비트맵을 다시 만들었습니다.");
            Check(session.ContentVersion==version,"확정 전에 실제 문서가 변경됐습니다.");
            Invoke(window,"HandlePixelSelectionKey",VirtualKey.Enter,false,false);
            Check(Field(window,"_pixelTransform") is null,"Enter 확정 뒤 작업이 남았습니다.");
            using var result=session.Render();
            Check(result.GetPixel(30,30).Alpha==0,"원래 자리가 투명하게 비워지지 않았습니다.");
        });
        await Step(window,session,"단일 실행 취소",()=>
        {
            session.Undo(); CheckPixels(before,session.RenderPng());
            session.Redo(); Check(Field(window,"_pixelSelection") is null,"확정된 선택이 남았습니다.");
        });
    }

    // 올가미·이동 도구·실제 Escape·출력 확정·기록 종료가 임시 픽셀을 올바르게 정리합니다.
    private static async Task PixelSelectionLasso(ImageEditorWindow window, ShareXEditorSession session)
    {
        var original=session.RenderPng();
        await Step(window,session,"올가미 선택과 이동 도구",()=>
        {
            Invoke(window,"SelectEditorUiTool","LassoSelection");
            Invoke(window,"TryBeginPixelPointer",new SKPoint(10,10));
            Invoke(window,"UpdatePixelPointer",new SKPoint(80,10));
            Invoke(window,"CompletePixelPointer",new SKPoint(10,70));
            Invoke(window,"HandlePixelSelectionKey",VirtualKey.V,false,false);
            Check(Field(window,"_pixelSelection") is not null,"이동 도구 전환이 영역 선택을 지웠습니다.");
            Invoke(window,"TryBeginPixelPointer",new SKPoint(20,20));
            Check(Field(window,"_pixelTransform") is not null,"선택 픽셀을 이동할 수 없습니다.");
            Invoke(window,"CompletePixelPointer",new SKPoint(60,20));
            Invoke(window,"HandlePixelSelectionKey",VirtualKey.Escape,false,false);
            Check(!(bool)Field(window,"_isClosed")!,"변형 취소가 편집창을 닫았습니다.");
            CheckPixels(original,session.RenderPng());
        });
        await Step(window,session,"선택 해제와 출력 전 확정",()=>
        {
            Invoke(window,"SelectEditorUiTool","MarqueeSelection");
            Invoke(window,"TryBeginPixelPointer",new SKPoint(10,10));
            Invoke(window,"CompletePixelPointer",new SKPoint(70,50));
            Invoke(window,"HandlePixelSelectionKey",VirtualKey.D,true,false);
            Check(Field(window,"_pixelSelection") is null,"Ctrl+D로 선택을 해제하지 못했습니다.");
            Invoke(window,"TryBeginPixelPointer",new SKPoint(10,10));
            Invoke(window,"CompletePixelPointer",new SKPoint(70,50));
            Invoke(window,"BeginPixelTransform");
            Invoke(window,"HandlePixelSelectionKey",VirtualKey.Right,false,true);
            Invoke(window,"CommitInlineTextEdit");
            Check(Field(window,"_pixelTransform") is null && session.HasChanges,"출력 전 변형이 확정되지 않았습니다.");
        });
        var committed=session.RenderPng();
        await Step(window,session,"미확정 변형 실행 취소",()=>
        {
            Invoke(window,"TryBeginPixelPointer",new SKPoint(100,100));
            Invoke(window,"CompletePixelPointer",new SKPoint(160,140));
            Invoke(window,"BeginPixelTransform");
            Invoke(window,"HandlePixelSelectionKey",VirtualKey.Right,false,false);
            Check(((Button)Field(window,"UndoButton")!).IsEnabled,"미확정 변형의 실행 취소가 비활성화됐습니다.");
            Invoke(window,"UndoButton_Click",window,new RoutedEventArgs());
            CheckPixels(committed,session.RenderPng());
            Check(Field(window,"_pixelTransform") is null,"실행 취소가 미확정 변형을 정리하지 못했습니다.");
        });
        await Step(window,session,"실제 Esc 취소 준비",()=>
        {
            Invoke(window,"TryBeginPixelPointer",new SKPoint(100,100));
            Invoke(window,"CompletePixelPointer",new SKPoint(160,140));
            Invoke(window,"BeginPixelTransform");
        });
        var root=(UIElement)Field(window,"IntegratedResultRoot")!;
        int escapes=0;
        root.AddHandler(UIElement.KeyDownEvent,new KeyEventHandler((_,args)=> { if(args.Key==VirtualKey.Escape) escapes++; }),true);
        root.Focus(FocusState.Programmatic);
        await SendEscapeKey(FindEscapeInputSite(window),()=>escapes,false,true);
        Check(Field(window,"_pixelTransform") is null && !(bool)Field(window,"_isClosed")!,"실제 Esc가 변형 취소 대신 창을 닫았습니다.");
        CheckPixels(committed,session.RenderPng());
        await Step(window,session,"창 종료 준비",()=>
        {
            Invoke(window,"TryBeginPixelPointer",new SKPoint(100,100));
            Invoke(window,"CompletePixelPointer",new SKPoint(160,140));
            Invoke(window,"BeginPixelTransform");
        });
        var pending=(PixelSelectionTransform)Field(window,"_pixelTransform")!;
        window.Close();
        Check(Field(window,"_pixelTransform") is null,"창 종료 후 변형 참조가 남았습니다.");
        bool disposed=false;
        try { pending.Nudge(new(1,0)); } catch(ObjectDisposedException) { disposed=true; }
        Check(disposed,"창 종료 후 픽셀 메모리가 해제되지 않았습니다.");
    }
}
