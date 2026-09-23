using EzShot.App.Views;
using EzShot.App.Services;
using EzShot.Core.History;
using Windows.Foundation;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml.Controls;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;

internal sealed partial class SmokeApplication
{
    // 실제 비동기 부분 표시를 완료한 다음 도구별 확정·취소·이력과 배율 보존을 확인합니다.
    private static async Task AnnotationPreviewHistory(ImageEditorWindow window, ShareXEditorSession session)
    {
        foreach (double zoom in new[] { .25d, .5d, 1d, 2d })
        foreach (string tool in new[] { "Text", "SpeechBalloon", "Step", "Image", "Emoji", "Cursor", "Highlight", "SmartEraser", "Blur", "Pixelate", "Magnify", "Spotlight" })
        {
            SKPoint start = new(30, 30), end = new(130,80);
            await Step(window, session, $"{tool}/{zoom}배 준비", () =>
            {
                session.Reset(); Invoke(window, "SelectEditorUiTool", tool); Invoke(window, "ApplyImageSurfaceZoom", zoom);
                if (tool == "SpeechBalloon") session.SetOption(tool + ".text", "한글 주석\n두 번째 줄");
                if (tool is "Text" or "Image")
                {
                    if (tool == "Text") session.CommitText(new SKPoint(20,20), "한글 주석");
                    else session.InsertImage(CreateMovingImagePng(), new SKPoint(20,20));
                    Invoke(window, "SelectEditorUiTool", "Select");
                    var target = session.Core.Annotations.Last(); session.Core.Select(target); var bounds = target.GetBounds();
                    start = tool == "Image" ? new SKPoint(bounds.Right,bounds.Bottom) : new SKPoint(bounds.MidX,bounds.MidY);
                    end = start + new SKPoint(30,20);
                }
            });
            string original = DrawingPixels(session);
            await Queue(() => { DrawingSet(window, "_pointerActive", true); session.PointerPressed(start); });
            for (int batch=0; batch<4; batch++)
            {
                int from=batch*25;
                await Queue(() =>
                {
                    for (int i=from;i<from+25;i++) session.PointerMoved(new SKPoint(start.X+(end.X-start.X)*(i+1)/100f,start.Y+(end.Y-start.Y)*(i+1)/100f));
                    Invoke(window,"RenderSession");
                });
                await ((Task)Invoke(window,"FlushAnnotationDisplayAsync")!).WaitAsync(StageTimeout);
                await Queue(() =>
                {
                    Check(Field(window,"_annotationDisplay") is not null,"부분 표시 상태가 없습니다.");
                    var snapshot=session.GetAnnotationInteraction();
                    Check(snapshot is not null && session.IsAnnotationInteractionCurrent(snapshot),"현재 주석 스냅샷이 유효하지 않습니다.");
                    Check(ReferenceEquals(snapshot,Field(window,"_annotationSnapshot")),"UI 스냅샷이 현재 입력과 다릅니다.");
                    Check(((Canvas)Field(window,"AnnotationTilesCanvas")!).Children.Count>0,"갱신 타일이 없습니다.");
                    if(snapshot!.ActiveAnnotation is BaseEffectAnnotation effect) Check(effect.EffectBitmap is null,"지연 효과가 원본 주석에 중복 계산되었습니다.");
                });
            }
            byte[]? received=null;
            await Queue(()=>DrawingSet(window,"_lastPointerPoint",end));
            Func<byte[],Task<bool>> receiver=png=>{received=png;return Task.FromResult(true);};
            await ((Task)Invoke(window,"CopyCurrentEditToAsync",receiver)!).WaitAsync(StageTimeout);
            await Step(window, session, $"{tool}/{zoom}배 복사 수신 확정", () =>
            {
                Check(received is not null,"공통 복사 경로가 수신기에 PNG를 전달하지 않았습니다.");
                CheckPixels(received!,session.RenderPng());
                Check(!(bool)Field(window,"_isOutputActionInProgress")!,"복사 완료 후 출력 상태가 남았습니다.");
                Check(session.Core.PendingAnnotation is null && session.Core.Annotations.Count>0,"주석 확정 상태가 잘못되었습니다.");
                Check(Field(window,"_annotationDisplay") is null,"확정 후 부분 표시가 남았습니다.");
            });
            string completed=DrawingPixels(session);
            await Step(window,session,$"{tool}/{zoom}배 이력",()=>
            {
                session.Undo(); Check(DrawingPixels(session)==original,"실행 취소 원본 픽셀이 다릅니다.");
                session.Redo(); Check(DrawingPixels(session)==completed,"재실행 원본 픽셀이 다릅니다.");
                Check(Math.Abs((double)Field(window,"_imageZoom")!-zoom)<.00001,"이력 전환으로 배율이 변경되었습니다.");
            });
            if(tool is not ("Image" or "Text"))
            {
                await Queue(()=> {session.Core.Deselect(); DrawingSet(window,"_pointerActive",true);session.PointerPressed(new SKPoint(160,120));session.PointerMoved(new SKPoint(220,180));Invoke(window,"RenderSession");Invoke(window,"FlushPendingAnnotationDisplay");Invoke(window,"CancelPointerInteraction");});
                await ((Task)Invoke(window,"FlushAnnotationDisplayAsync")!).WaitAsync(StageTimeout);
                await Step(window,session,$"{tool}/{zoom}배 비동기 취소",()=> {Check(Field(window,"_annotationDisplay") is null,"취소된 비동기 표시가 다시 게시됐습니다.");Check(DrawingPixels(session)==completed,"취소된 주석이 출력에 남았습니다.");});
            }
        }
        await AnnotationOptionLifecycle(window,session);
        await AnnotationDeferredMoveAndReplace(window,session);
    }
    // 효과 작업이 남은 동안 놓은 이미지 이동과 기록 교체가 이전 표시를 다시 게시하지 않는지 확인합니다.
    private static async Task AnnotationDeferredMoveAndReplace(ImageEditorWindow window, ShareXEditorSession session)
    {
        await Step(window,session,"대기 이동 준비",()=>{session.Reset();session.InsertImage(CreateMovingImagePng(),new SKPoint(20,20));Invoke(window,"ApplyImageSurfaceZoom",1d);});
        var bounds=session.Core.Annotations.Last().GetBounds(); var center=new SKPoint(bounds.MidX,bounds.MidY);
        await CenterDropTestPoint(window,center);
        string original=DrawingPixels(session);
        await Queue(()=>
        {
            Invoke(window,"SelectEditorUiTool","Blur"); DrawingSet(window,"_pointerActive",true);
            session.PointerPressed(new SKPoint(160,120));session.PointerMoved(new SKPoint(290,220));Invoke(window,"RenderSession");Invoke(window,"FlushPendingAnnotationDisplay");
            Check(Field(window,"_annotationUpdateTask") is Task,"효과 비동기 작업이 시작되지 않았습니다.");
            Invoke(window,"CancelPointerInteraction");Invoke(window,"SelectEditorUiTool","Select");
            Check((bool)Invoke(window,"TryPrepareImageMoveAt",center)!,"후속 이미지 이동 후보 준비 실패");
            var pressed=(Point)Field(window,"_capturePressPoint")!; var released=new Point(pressed.X+12,pressed.Y+8);
            Invoke(window,"TryStartPendingImageMove",released);
            Check(Field(window,"_annotationDeferredImageMovePoint") is not null,"효과 종료 대기 이동이 등록되지 않았습니다.");
            Check((bool)Invoke(window,"CompleteDeferredImageMove",released)!,"대기 중 포인터 해제 확정 실패");
        });
        await ((Task)Invoke(window,"FlushAnnotationDisplayAsync")!).WaitAsync(StageTimeout);
        await Step(window,session,"대기 이동 완료와 실행 취소",()=>
        {
            Check(Field(window,"_annotationDisplay") is null && Field(window,"_annotationDeferredImageMovePoint") is null,"오래된 표시 또는 이동이 남았습니다.");
            Check(DrawingPixels(session)!=original,"해제 좌표의 이미지 이동이 적용되지 않았습니다.");session.Undo();Check(DrawingPixels(session)==original,"대기 이동 실행 취소 픽셀이 다릅니다.");
        });
        await Queue(()=>
        {
            Invoke(window,"SelectEditorUiTool","Blur");DrawingSet(window,"_pointerActive",true);session.PointerPressed(new SKPoint(160,120));session.PointerMoved(new SKPoint(290,220));Invoke(window,"RenderSession");Invoke(window,"FlushPendingAnnotationDisplay");
            var item=ScreenshotHistoryItem.Create("주석 비동기 기록 교체",CreatePng(),false,DateTimeOffset.Now);AppServices.History.Add(item);Invoke(window,"SetSourceItem",item,false);
        });
        await ((Task)Field(window,"_sourceImageLoadTask")!).WaitAsync(StageTimeout);
        await ((Task)Invoke(window,"FlushAnnotationDisplayAsync")!).WaitAsync(StageTimeout);
        session=(ShareXEditorSession)Field(window,"_session")!;
        await Step(window,session,"기록 교체 완료",()=>{Check(Field(window,"_annotationDisplay") is null && Field(window,"_annotationSnapshot") is null,"이전 기록의 표시가 남았습니다.");Check(session.Core.Annotations.Count==0 && !session.CanUndo,"이전 주석 또는 이력이 새 기록에 남았습니다.");});
    }    // 숫자 입력 재진입·늦은 소유자 종료·포인터 중 옵션 종료의 표시 수명을 검사합니다.
    private static async Task AnnotationOptionLifecycle(ImageEditorWindow window, ShareXEditorSession session)
    {
        NumberBox? input=null;
        await Step(window,session,"선택 옵션 준비",()=>
        {
            session.Reset();Invoke(window,"SelectEditorUiTool","Highlight");session.PointerPressed(new SKPoint(20,20));session.PointerMoved(new SKPoint(140,100));session.PointerReleased(new SKPoint(140,100));
            session.Core.Select(session.Core.Annotations.Last());session.SyncSelectionOptions();
            input=Descendants((Microsoft.UI.Xaml.DependencyObject)Field(window,"ToolPropertiesRow")!).OfType<NumberBox>().First(box=>Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(box)=="불투명도 (%)");
        });
        await Queue(()=>{input!.Value=40;Invoke(window,"RenderSession");});
        await ((Task)Invoke(window,"FlushAnnotationDisplayAsync")!).WaitAsync(StageTimeout);
        string first=DrawingPixels(session);
        await Queue(()=>{Check(session.GetAnnotationInteraction() is {IsPointerInteraction:false},"숫자 변경이 옵션 표시를 시작하지 않았습니다.");Invoke(window,"EndAnnotationOptionDisplay");input!.Value=50;Invoke(window,"RenderSession");});
        await ((Task)Invoke(window,"FlushAnnotationDisplayAsync")!).WaitAsync(StageTimeout);
        await Step(window,session,"옵션 재진입과 소유자 보호",()=>
        {
            Check(session.GetAnnotationInteraction() is {IsPointerInteraction:false},"동일 숫자 입력 재진입이 표시를 시작하지 않았습니다.");
            var next=new NumberBox();Invoke(window,"BeginAnnotationOptionInput",input!);Invoke(window,"BeginAnnotationOptionInput",next);var snapshot=session.GetAnnotationInteraction();Invoke(window,"EndAnnotationOptionInput",input!);Check(ReferenceEquals(snapshot,session.GetAnnotationInteraction()),"이전 입력기의 종료가 새 옵션 범위를 종료했습니다.");
            Invoke(window,"EndAnnotationOptionInput",next);session.Undo();Check(DrawingPixels(session)==first,"개별 숫자 변경 실행 취소가 이전 옵션 픽셀과 다릅니다.");
            session.Core.Deselect();DrawingSet(window,"_pointerActive",true);session.PointerPressed(new SKPoint(180,120));session.PointerMoved(new SKPoint(240,180));Invoke(window,"RenderSession");var pointer=session.GetAnnotationInteraction();Invoke(window,"EndAnnotationOptionDisplay");Check(pointer is {IsPointerInteraction:true}&&ReferenceEquals(pointer,session.GetAnnotationInteraction()),"옵션 종료가 포인터 표시를 취소했습니다.");Invoke(window,"CancelPointerInteraction");
        });
        await ((Task)Invoke(window,"FlushAnnotationDisplayAsync")!).WaitAsync(StageTimeout);
    }}





