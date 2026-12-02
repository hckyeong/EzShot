using EzShot.App.Services;
using EzShot.App.Views;
using EzShot.Core.History;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml.Controls;
using ShareX.ImageEditor.Core.Annotations;
using SkiaSharp;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

internal sealed partial class SmokeApplication
{
    // Ctrl·Shift 선택과 선택 유지·일괄 삭제를 실제 목록 및 기록 저장소에서 확인합니다.
    private static async Task HistoryMultiSelection(ImageEditorWindow window, ShareXEditorSession session)
    {
        var current = (ScreenshotHistoryItem)Field(window, "_sourceItem")!;
        var extras = Enumerable.Range(0, 3).Select(_ => ScreenshotHistoryItem.Create("검사", CreatePng(), false, DateTimeOffset.Now)).ToArray();
        foreach (var item in extras) AppServices.History.Add(item);
        var list = (ListView)Field(window, "RecentCaptureListView")!;
        // 기록 식별자로 갱신 이후의 목록 항목을 찾습니다.
        object Entry(Guid id) => list.Items.Cast<object>().Single(entry => ((ScreenshotHistoryItem)entry.GetType().GetProperty("Item")!.GetValue(entry)!).Id == id);
        await Step(window, session, "처음 표시된 사진부터 Shift 범위 선택", () =>
        {
            Check(list.SelectionMode == ListViewSelectionMode.Extended, "키보드 확장 선택이 비활성화됐습니다.");
            Invoke(window, "SetHistorySelection", Entry(current.Id));
            Invoke(window, "SelectCaptureClick", Entry(extras[2].Id), VirtualKeyModifiers.Shift);
            Check(list.SelectedItems.Count == 4, "처음 선택된 사진이 Shift 기준점으로 적용되지 않았습니다.");
            Invoke(window, "ApplyCaptureSelection", Entry(current.Id), false, false);
            Invoke(window, "SelectCaptureClick", Entry(extras[0].Id), VirtualKeyModifiers.Control);
            Invoke(window, "SelectCaptureClick", Entry(current.Id), VirtualKeyModifiers.Control);
            Check(list.SelectedItems.Count == 1 && ReferenceEquals(session, Field(window, "_session")),
                "Ctrl 선택 해제 후 남은 한 사진으로 편집 대상이 바뀌었습니다.");
            Invoke(window, "SelectCaptureClick", Entry(extras[2].Id), VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift);
            Check(list.SelectedItems.Count == 4, "Ctrl+Shift 범위 추가에서 기존 선택이 누락됐습니다.");
        });
        await Step(window, session, "Ctrl 선택과 선택 개수", () =>
        {
            Invoke(window, "ApplyCaptureSelection", Entry(current.Id), false, false);
            Invoke(window, "ApplyCaptureSelection", Entry(extras[0].Id), true, false);
            Check(list.SelectedItems.Count == 2, "Ctrl 선택이 한 항목으로 축소됐습니다.");
            Check(((TextBlock)Field(window, "HistorySelectionText")!).Text.StartsWith("2개 선택"), "선택 개수 표시가 다릅니다.");
            Check(ReferenceEquals(session, Field(window, "_session")), "복수 선택으로 편집 세션이 교체됐습니다.");
            Invoke(window, "SelectCaptureForDrag", Entry(current.Id));
            Check(list.SelectedItems.Count == 2, "선택 묶음 드래그가 단일 항목이 됐습니다.");
        });
        await Step(window, session, "Shift 범위와 단일 클릭", () =>
        {
            Invoke(window, "ApplyCaptureSelection", Entry(current.Id), false, false);
            Invoke(window, "ApplyCaptureSelection", Entry(extras[2].Id), false, true);
            Check(list.SelectedItems.Count == 4, "Shift 범위 선택이 누락됐습니다.");
            Invoke(window, "ApplyCaptureSelection", Entry(current.Id), false, false);
            Check(list.SelectedItems.Count == 1, "일반 클릭이 기존 복수 선택을 해제하지 않았습니다.");
            Invoke(window, "ApplyCaptureSelection", Entry(extras[0].Id), true, false);
            AppServices.History.Add(ScreenshotHistoryItem.Create("추가", CreatePng(), false, DateTimeOffset.Now));
            Check(list.SelectedItems.Count == 2, "기록 추가로 복수 선택이 해제됐습니다.");
        });
        await Step(window, session, "미선택 항목 드래그 선택", () =>
        {
            Invoke(window, "SelectCaptureForDrag", Entry(extras[1].Id));
            Check(list.SelectedItems.Count == 1 && ReferenceEquals(list.SelectedItem, Entry(extras[1].Id)), "미선택 항목 드래그에 다른 캡처가 포함됐습니다.");
            Check(ReferenceEquals(session, Field(window, "_session")), "드래그만으로 편집 대상이 바뀌었습니다.");
            Invoke(window, "ApplyCaptureSelection", Entry(extras[2].Id), true, false);
        });
        var count = AppServices.History.Items.Count;
        await (Task)Invoke(window, "DeleteSelectedHistoryItemsAsync")!;
        await Step(window, session, "선택한 두 장만 삭제", () =>
        {
            Check(AppServices.History.Items.Count == count - 2, "삭제 개수가 다릅니다.");
            Check(AppServices.History.Items.Any(item => item.Id == current.Id) && AppServices.History.Items.Any(item => item.Id == extras[0].Id), "미선택 기록이 삭제됐습니다.");
            Check(ReferenceEquals(session, Field(window, "_session")), "다른 기록 삭제로 현재 편집이 재시작됐습니다.");
        });
    }

    // 실제 클립보드를 덮어쓰지 않고 선택한 편집 PNG만 Windows 파일 묶음에 실리는지 검사합니다.
    private static async Task HistoryTransferPackage(ImageEditorWindow window, ShareXEditorSession session)
    {
        var root = Path.Combine(Path.GetTempPath(), "EzShot-transfer-smoke", Guid.NewGuid().ToString("N"));
        var store = new CaptureTransferFileStore(root);
        await store.InitializeAsync("검사용 부팅");
        try
        {
            var original = (ScreenshotHistoryItem)Field(window, "_sourceItem")!;
            var second = ScreenshotHistoryItem.Create("다른 캡처", CreatePng(), false, DateTimeOffset.Now);
            AppServices.History.Add(second);
            var list = (ListView)Field(window, "RecentCaptureListView")!;
            var secondEntry = list.Items.Cast<object>().Single(entry => ((ScreenshotHistoryItem)entry.GetType().GetProperty("Item")!.GetValue(entry)!).Id == second.Id);
            Invoke(window, "ApplyCaptureSelection", secondEntry, true, false);
            session.CommitText(new SKPoint(20, 20), "편집한 캡처");
            var expected = session.RenderPng();
            var package = new DataPackage();
            ScreenshotHistoryItem[]? received = null;
            await (Task)Invoke(window, "CopySelectedCapturesToAsync", new Func<ScreenshotHistoryItem[], Task<bool>>(async items =>
            {
                received = items;
                await CaptureTransferData.PopulateAsync(package, items, store);
                return true;
            }))!;
            var files = await package.GetView().GetStorageItemsAsync();
            await Step(window, session, "파일 묶음과 편집 결과·원본 보존", () =>
            {
                Check(files.Count == 2 && received!.Length == 2, "선택 파일 개수가 다릅니다.");
                Check(package.RequestedOperation == DataPackageOperation.Copy, "외부 전송이 이동 작업입니다.");
                Check(received![0].Id == second.Id && received[1].Id == original.Id, "목록 표시 순서를 유지하지 않았습니다.");
                CheckPixels(expected, received[1].DisplayPngBytes);
                CheckPixels(original.PngBytes, AppServices.History.Items.Single(item => item.Id == original.Id).PngBytes);
                Check(list.SelectedItems.Count == 2, "편집 확정으로 복수 선택이 사라졌습니다.");
                Check(!package.GetView().Contains(StandardDataFormats.Bitmap), "복수 이미지를 임의의 한 장으로 제공했습니다.");
            });
            for (int index = 0; index < files.Count; index++)
                CheckPixels(received![index].DisplayPngBytes, await File.ReadAllBytesAsync(files[index].Path));
            var single = new DataPackage();
            await CaptureTransferData.PopulateAsync(single, [received![1]], store);
            Check(single.GetView().Contains(StandardDataFormats.Bitmap), "단일 이미지 붙여넣기 형식이 없습니다.");
            var reference = await single.GetView().GetBitmapAsync();
            using var stream = await reference.OpenReadAsync();
            Check(stream.Size == (ulong)expected.Length, "단일 이미지 스트림 크기가 다릅니다.");
            await (Task)Invoke(window, "CopySelectedCapturesToAsync", new Func<ScreenshotHistoryItem[], Task<bool>>(_ => throw new IOException("전송 검사 실패")))!;
            await Step(window, session, "전송 실패 시 선택과 출력 잠금 복원", () =>
            {
                Check(!(bool)Field(window, "_isOutputActionInProgress")!, "출력 잠금이 남았습니다.");
                Check(list.SelectedItems.Count == 2, "실패로 선택이 바뀌었습니다.");
                Check(((TextBlock)Field(window, "EditorStatusText")!).Text.Contains("복사하지 못했습니다"), "실패를 사용자에게 알리지 않았습니다.");
            });
            window.Close();
            foreach (var file in files) Check(File.Exists(file.Path), "창 종료로 전달 중인 파일을 지웠습니다.");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    // 운영체제 드래그의 창 식별자 검사와 기존 캔버스 합성 경로 연결을 확인합니다.
    private static async Task HistoryNativeDropBridge(ImageEditorWindow window, ShareXEditorSession session)
    {
        var current = (ScreenshotHistoryItem)Field(window, "_sourceItem")!;
        var items = Enumerable.Range(0, 2).Select(_ => ScreenshotHistoryItem.Create("드래그", CreatePng(), false, DateTimeOffset.Now)).ToArray();
        foreach (var item in items) AppServices.History.Add(item);
        var token = Guid.NewGuid().ToString("N");
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        typeof(ImageEditorWindow).GetField("_historyNativeDragActive", flags)!.SetValue(window, true);
        typeof(ImageEditorWindow).GetField("_historyDragItems", flags)!.SetValue(window, items);
        typeof(ImageEditorWindow).GetField("_historyDragToken", flags)!.SetValue(window, token);
        var package = new DataPackage();
        package.Properties["EzShot.CaptureSelection"] = token;
        await Step(window, session, "현재 창 드래그 식별과 다른 전송 거부", () =>
        {
            Check((bool)Invoke(window, "IsOwnCaptureDrag", package.GetView())!, "자신의 드래그를 인식하지 못했습니다.");
            var foreign = new DataPackage();
            foreign.Properties["EzShot.CaptureSelection"] = "다른 창";
            Check(!(bool)Invoke(window, "IsOwnCaptureDrag", foreign.GetView())!, "다른 창의 데이터를 내부 기록으로 해석했습니다.");
        });
        var viewer = (ScrollViewer)Field(window, "EditorScrollViewer")!;
        viewer.UpdateLayout();
        await (Task)Invoke(window, "PlaceCaptureSelectionAsync", items, new Windows.Foundation.Point(viewer.ActualWidth / 2, viewer.ActualHeight / 2))!;
        await Step(window, session, "두 이미지 합성과 편집 대상 유지", () =>
        {
            Check(session.Core.Annotations.OfType<ImageAnnotation>().Count() == 2, "선택한 두 이미지를 모두 합성하지 않았습니다.");
            Check(((ScreenshotHistoryItem)Field(window, "_sourceItem")!).Id == current.Id, "합성할 때 원본 편집 대상을 교체했습니다.");
            Check(!(bool)Field(window, "_dropActive")!, "드롭 후 미리보기가 남았습니다.");
            AppServices.History.RemoveMany([items[0]]);
            Check(!(bool)Invoke(window, "IsOwnCaptureDrag", package.GetView())!, "삭제된 원본의 드래그를 허용했습니다.");
        });
        typeof(ImageEditorWindow).GetField("_historyNativeDragActive", flags)!.SetValue(window, false);
    }
}
