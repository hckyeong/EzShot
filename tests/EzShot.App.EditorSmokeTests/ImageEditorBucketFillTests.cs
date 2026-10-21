using EzShot.App.Views;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml;
using SkiaSharp;
using Windows.Foundation;
using Windows.System;

internal sealed partial class SmokeApplication
{
    // 채우기 메뉴·영역 제한·배율별 Alt 스포이드·설정 보존을 숨김 제품 창에서 검사합니다.
    private static async Task BucketFillAndEyedropper(ImageEditorWindow window, ShareXEditorSession session)
    {
        var original=session.RenderPng();
        await Step(window,session,"선택 유지와 페인트통 진입",()=>
        {
            Invoke(window,"SelectEditorUiTool","MarqueeSelection");
            Invoke(window,"TryBeginPixelPointer",new SKPoint(14,14));
            Invoke(window,"CompletePixelPointer",new SKPoint(18,18));
            Invoke(window,"HandlePixelSelectionKey",VirtualKey.G,false,false);
            Check((string)Field(window,"_selectedUiToolId")! == "BucketFill","G가 채우기 도구를 선택하지 못했습니다.");
            Check(Field(window,"_pixelSelection") is not null,"페인트통 진입이 선택 영역을 지웠습니다.");
            Check(((FrameworkElement)Field(window,"EditorEffectPanel")!).Visibility == Visibility.Collapsed,"페인트통이 캔버스 클릭을 막는 효과 패널을 열었습니다.");
        });
        await Step(window,session,"Alt 스포이드 색상과 이력 보존",()=>
        {
            using var before=session.Render(); var expected=before.GetPixel(24,24);
            foreach(var zoom in new[]{.25d,1d,2d})
            {
                Invoke(window,"ApplyImageSurfaceZoom",zoom);
                Check((bool)Invoke(window,"SampleBucketFillColor",new Point(24.5*zoom,24.5*zoom))!,"색상 추출에 실패했습니다.");
                var actual=Convert.ToString(session.GetOption("BucketFill.color"))!;
                Check(SKColor.Parse(actual)==expected,$"배율별 색상 추출 불일치: {zoom}배, 예상 {expected}, 실제 {actual}");
            }
            CheckPixels(original,session.RenderPng()); Check(!session.CanUndo,"색상 추출만으로 이미지 이력이 생겼습니다.");
        });
        Check(await (Task<bool>)Invoke(window,"ApplyBucketFillAsync",new SKPoint(15,15))!,"선택 영역 채우기가 적용되지 않았습니다.");
        await Step(window,session,"선택 안쪽 채우기와 외부 보존",()=>
        {
            using var after=session.Render(); using var before=SKBitmap.Decode(original);
            Check(after.GetPixel(15,15)==before.GetPixel(24,24),"스포이드 색으로 채워지지 않았습니다.");
            Check(after.GetPixel(13,13)==before.GetPixel(13,13),"같은 색이어도 선택 밖 픽셀을 채웠습니다.");
            Check((string)Field(window,"_selectedUiToolId")! == "BucketFill","한 번 채운 뒤 도구가 해제됐습니다.");
            session.Undo(); CheckPixels(original,session.RenderPng());
        });
        await Step(window,session,"선택 해제 후 투명 영역 준비",()=>
        {
            Invoke(window,"HandlePixelSelectionKey",VirtualKey.D,true,false);
            Invoke(window,"SetEditorOption","BucketFill.color","#FFFF0000");
        });
        Check(await (Task<bool>)Invoke(window,"ApplyBucketFillAsync",new SKPoint(1,1))!,"투명 영역 채우기가 적용되지 않았습니다.");
        await Step(window,session,"투명 영역 채우기 결과",()=>
        {
            using var result=session.Render(); using var before=SKBitmap.Decode(original);
            Check(result.GetPixel(1,1)==SKColors.Red,"투명 영역이 지정 색으로 채워지지 않았습니다.");
            Check(result.GetPixel(15,15)==before.GetPixel(15,15),"투명 영역 밖 이미지까지 바뀌었습니다.");
        });
    }

    // 변형 모드의 Delete가 전경만 삭제하고 실행 취소로 모든 픽셀을 복원하는지 검사합니다.
    private static async Task DeletePixelSelection(ImageEditorWindow window, ShareXEditorSession session)
    {
        var original=session.RenderPng();
        await Step(window,session,"자유 변형 진입과 이동",()=>
        {
            Invoke(window,"SelectEditorUiTool","MarqueeSelection");
            Invoke(window,"TryBeginPixelPointer",new SKPoint(20,20));
            Invoke(window,"CompletePixelPointer",new SKPoint(80,60));
            Invoke(window,"BeginPixelTransform");
            Invoke(window,"HandlePixelSelectionKey",VirtualKey.Right,false,true);
        });
        await Step(window,session,"Delete 삭제와 단일 실행 취소",()=>
        {
            Check((bool)Invoke(window,"HandlePixelSelectionKey",VirtualKey.Delete,false,false)!,"Delete가 픽셀 변형으로 전달되지 않았습니다.");
            Check(Field(window,"_pixelTransform") is null,"삭제 후 변형 버퍼가 남았습니다.");
            using var result=session.Render(); using var before=SKBitmap.Decode(original);
            Check(result.GetPixel(30,30).Alpha==0,"원래 선택 영역이 투명하게 지워지지 않았습니다.");
            Check(result.GetPixel(85,30)==before.GetPixel(85,30),"이동한 위치의 기존 픽셀을 삭제했습니다.");
            session.Undo(); CheckPixels(original,session.RenderPng());
        });
    }
}
