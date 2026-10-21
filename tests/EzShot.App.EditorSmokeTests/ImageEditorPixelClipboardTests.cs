using System.Reflection;
using EzShot.App.Services;
using EzShot.App.Views;
using EzShot.ImageEditing.ShareX;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;
using Windows.System;

internal sealed partial class SmokeApplication
{
    // Ctrl+T 없이 사각형·올가미를 지우고 선택 바깥 및 실행 취소 결과를 확인합니다.
    private static async Task DeleteUntransformedSelection(ImageEditorWindow window, ShareXEditorSession session)
    {
        var original = session.RenderPng();
        foreach (bool lasso in new[] { false, true })
        {
            await Step(window, session, lasso ? "올가미 바로 삭제" : "사각형 바로 삭제", () =>
            {
                Invoke(window, "SelectEditorUiTool", lasso ? "LassoSelection" : "MarqueeSelection");
                Invoke(window, "TryBeginPixelPointer", new SKPoint(20,20));
                if (lasso) Invoke(window, "UpdatePixelPointer", new SKPoint(80,20));
                Invoke(window, "CompletePixelPointer", lasso ? new SKPoint(20,80) : new SKPoint(80,80));
                Check(Field(window,"_pixelTransform") is null, "선택만 했는데 변형 모드가 시작됐습니다.");
                Check((bool)Invoke(window,"HandlePixelSelectionKey",VirtualKey.Delete,false,false)!, "영역 Delete를 처리하지 못했습니다.");
                using var after = session.Render(); using var before = SKBitmap.Decode(original);
                Check(after.GetPixel(30,30).Alpha == 0, "선택 픽셀이 삭제되지 않았습니다.");
                Check(after.GetPixel(90,90) == before.GetPixel(90,90), "선택 밖 픽셀이 바뀌었습니다.");
                if (lasso) Check(after.GetPixel(70,70) == before.GetPixel(70,70), "올가미 바운드 안의 비선택 픽셀이 삭제됐습니다.");
                Check(Field(window,"_pixelSelection") is null && Field(window,"_pixelTransform") is null, "삭제 뒤 임시 선택이 남았습니다.");
                session.Undo(); CheckPixels(original,session.RenderPng());
            });
        }
    }

    // 실제 클립보드를 덮어쓰지 않고 동일한 이미지 전송 형식으로 선택 복사·붙여넣기를 검증합니다.
    private static async Task PixelSelectionClipboard(ImageEditorWindow window, ShareXEditorSession session)
    {
        var original = session.RenderPng(); byte[]? copied = null;
        await Step(window,session,"올가미 복사 준비",()=>
        {
            Invoke(window,"SelectEditorUiTool","LassoSelection");
            Invoke(window,"TryBeginPixelPointer",new SKPoint(20,20));
            Invoke(window,"UpdatePixelPointer",new SKPoint(80,20));
            Invoke(window,"CompletePixelPointer",new SKPoint(20,80));
        });
        await (Task)Invoke(window,"CopyImageFromShortcutToAsync",false,new Func<byte[],Task<bool>>(bytes => { copied=bytes; return Task.FromResult(true); }))!;
        await Step(window,session,"선택 크기와 투명 경계·원본 보존",()=>
        {
            Check(copied is not null,"선택 복사 결과가 없습니다.");
            using var bitmap=SKBitmap.Decode(copied); using var before=SKBitmap.Decode(original);
            Check(bitmap.Width==60 && bitmap.Height==60,"전체 이미지를 복사했습니다.");
            Check(bitmap.GetPixel(10,10)==before.GetPixel(30,30) && bitmap.GetPixel(50,50).Alpha==0,"선택 픽셀 또는 투명 경계가 잘못됐습니다.");
            CheckPixels(original,session.RenderPng()); Check(!session.CanUndo,"복사만으로 이력이 생겼습니다.");
            Check(Field(window,"_pixelSelection") is not null,"복사만으로 선택이 사라졌습니다.");
        });
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(copied!); await writer.StoreAsync(); await writer.FlushAsync(); writer.DetachStream();
        }
        stream.Seek(0);
        var package = new DataPackage();
        package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
        var readMethod=typeof(ClipboardService).GetMethod("ReadImageFromAsync",BindingFlags.NonPublic|BindingFlags.Static)!;
        var transferred=await (Task<byte[]?>)readMethod.Invoke(null,[package.GetView()])!;
        CheckPixels(copied!,transferred!);
        Check(await (Task<bool>)Invoke(window,"PasteImageFromAsync",new Func<Task<byte[]?>>(()=>Task.FromResult(transferred)))!,"선택 이미지 붙여넣기 실패");
        Guid firstId=Guid.Empty;
        await Step(window,session,"독립 이미지 선택과 원본 유지",()=>
        {
            var image=session.Core.SelectedAnnotation as ImageAnnotation;
            Check(image is not null,"붙여넣은 이미지가 선택되지 않았습니다."); firstId=image!.Id;
            Check(image.GetBounds()==new SKRect(130,90,190,150),"캔버스 중앙에 원본 픽셀 크기로 붙여넣지 않았습니다.");
            Check((string)Field(window,"_selectedUiToolId")! == "Select","붙여넣은 객체를 이동할 수 있는 선택 모드가 아닙니다.");
            using var after=session.Render(); using var before=SKBitmap.Decode(original);
            Check(after.GetPixel(30,30)==before.GetPixel(30,30),"복사 원본이 지워졌습니다.");
            Check(after.GetPixel(140,100)==before.GetPixel(30,30),"붙여넣은 위치의 픽셀이 잘못됐습니다.");
            Check(after.GetPixel(180,140)==before.GetPixel(180,140),"올가미 바깥 투명 픽셀이 배경을 덮었습니다.");
            Check(Field(window,"_pixelSelection") is null,"붙여넣기 후 이전 선택 경계가 남았습니다.");
        });
        Check(await (Task<bool>)Invoke(window,"PasteImageFromAsync",new Func<Task<byte[]?>>(()=>Task.FromResult(transferred)))!,"반복 붙여넣기 실패");
        await Step(window,session,"반복 붙여넣기와 한 단계씩 실행 취소",()=>
        {
            Check(session.Core.Annotations.Count==2 && session.Core.SelectedAnnotation!.Id!=firstId,"붙여넣기가 기존 객체를 재사용했습니다.");
            session.Undo(); Check(session.Core.Annotations.Count==1,"첫 실행 취소가 여러 객체를 삭제했습니다.");
            session.Undo(); CheckPixels(original,session.RenderPng());
        });
        byte[]? full=null;
        await (Task)Invoke(window,"CopyImageFromShortcutToAsync",false,new Func<byte[],Task<bool>>(bytes => { full=bytes; return Task.FromResult(true); }))!;
        CheckPixels(original,full!);
        var textPackage=new DataPackage(); textPackage.SetText("이미지가 아님");
        Check(await (Task<byte[]?>)readMethod.Invoke(null,[textPackage.GetView()])! is null,"문자 클립보드를 이미지로 처리했습니다.");
    }

    // 비동기 전송 실패·이미지 변경·닫힘이 기존 작업이나 늦은 붙여넣기를 손상시키지 않게 검사합니다.
    private static async Task PixelClipboardLifetime(ImageEditorWindow window, ShareXEditorSession session)
    {
        var original=session.RenderPng();
        await Step(window,session,"선택과 실패 복사 준비",()=>
        {
            Invoke(window,"SelectEditorUiTool","MarqueeSelection");
            Invoke(window,"TryBeginPixelPointer",new SKPoint(20,20));
            Invoke(window,"CompletePixelPointer",new SKPoint(80,80));
        });
        await (Task)Invoke(window,"CopyImageFromShortcutToAsync",false,new Func<byte[],Task<bool>>(_ => Task.FromResult(false)))!;
        Check(Field(window,"_pixelSelection") is not null && !session.CanUndo,"실패 복사가 선택 또는 이력을 바꿨습니다.");
        Check(!await (Task<bool>)Invoke(window,"PasteImageFromAsync",new Func<Task<byte[]?>>(()=>Task.FromResult<byte[]?>([1,2,3])))!,"잘못된 이미지를 붙였습니다.");
        CheckPixels(original,session.RenderPng());
        var pending=new TaskCompletionSource<byte[]?>();
        var paste=(Task<bool>)Invoke(window,"PasteImageFromAsync",new Func<Task<byte[]?>>(()=>pending.Task))!;
        session.CommitText(new SKPoint(100,100),"변경"); var changed=session.RenderPng();
        pending.SetResult(original);
        Check(!await paste,"바뀐 문서에 오래된 붙여넣기를 적용했습니다.");
        await Step(window,session,"늦은 결과 무시와 출력 잠금 해제",()=>
        {
            CheckPixels(changed,session.RenderPng());
            Check(!(bool)Field(window,"_isOutputActionInProgress")!,"비동기 작업 뒤 출력 잠금이 남았습니다.");
        });
        pending=new TaskCompletionSource<byte[]?>();
        paste=(Task<bool>)Invoke(window,"PasteImageFromAsync",new Func<Task<byte[]?>>(()=>pending.Task))!;
        window.Close(); pending.SetResult(original);
        Check(!await paste,"닫힌 창에 이미지를 붙였습니다.");
    }
}
