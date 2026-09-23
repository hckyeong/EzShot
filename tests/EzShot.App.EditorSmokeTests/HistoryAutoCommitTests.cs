using System.Reflection;
using EzShot.App.Services;
using EzShot.App.Views;
using EzShot.Core.History;
using EzShot.ImageEditing.ShareX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SkiaSharp;

internal sealed partial class SmokeApplication
{
    // 목록 전환의 실제 처리기를 거쳐 편집·텍스트 보관, 다중 선택, 재진입과 원본 초기화를 확인합니다.
    private static async Task HistoryAutoCommit(ImageEditorWindow window, ShareXEditorSession session)
    {
        var originalItem = (ScreenshotHistoryItem)Field(window, "_sourceItem")!;
        var originalPng = originalItem.PngBytes.ToArray();
        var other = ScreenshotHistoryItem.Create("전환 대상", CreatePng(), false, DateTimeOffset.Now);
        await Step(window, session, "편집과 입력 중 텍스트 준비", () =>
        {
            AppServices.History.Add(other);
            Invoke(window, "SelectEditorUiTool", "Rectangle");
            session.PointerPressed(new SKPoint(15, 15));
            session.PointerReleased(new SKPoint(180, 120));
            Invoke(window, "SelectEditorUiTool", "Text");
            Invoke(window, "BeginInlineTextEdit", new SKPoint(35, 45), null!);
            ((TextBox)Field(window, "InlineTextEditor")!).Text = "자동 확정\r\n둘째 줄";
        });
        var list = (ListView)Field(window, "RecentCaptureListView")!;
        var entryA = list.Items.Cast<object>().Single(entry => HistoryEntryItem(entry).Id == originalItem.Id);
        var entryB = list.Items.Cast<object>().Single(entry => HistoryEntryItem(entry).Id == other.Id);
        DrawingSet(window, "_isHistorySelectionInternal", true);
        list.SelectedItems.Clear();
        list.SelectedItems.Add(entryB);
        list.SelectedItems.Add(entryA);
        DrawingSet(window, "_isHistorySelectionInternal", false);
        Invoke(window, "RecentCaptureListView_SelectionChanged", list, null!);
        await ((Task)Field(window, "_sourceImageLoadTask")!).WaitAsync(StageTimeout);
        var current = (ShareXEditorSession)Field(window, "_session")!;
        var committed = AppServices.History.Items.Single(item => item.Id == originalItem.Id);
        await Step(window, current, "확인창 없는 전환·원본·다중 선택 보존", () =>
        {
            Check(((ScreenshotHistoryItem)Field(window, "_sourceItem")!).Id == other.Id, "목록 전환이 완료되지 않았습니다.");
            Check(committed.EditedPngBytes is { Length: > 0 }, "편집 PNG가 보관되지 않았습니다.");
            Check(committed.PngBytes.SequenceEqual(originalPng), "캡처 원본이 바뀌었습니다.");
            Check(!committed.DisplayPngBytes.SequenceEqual(originalPng), "편집 결과가 원본과 같습니다.");
            Check(list.SelectedItems.Count == 2 && list.SelectedItems.Contains(entryA) && list.SelectedItems.Contains(entryB), "결과 갱신이 다중 선택을 초기화했습니다.");
            Check(AppServices.History.Items.Count == 2, "새 캡처 기록이 중복 추가됐습니다.");
            CheckPixels(committed.DisplayPngBytes, (byte[])Invoke(window, "GetHistorySavePngBytes", originalItem)!);
        });
        current = await SwitchHistoryAndWait(window, originalItem);
        await Step(window, current, "오래된 기록 참조로 재진입해도 확정 결과 복원", () =>
        {
            CheckPixels(committed.DisplayPngBytes, current.RenderPng());
            Check(current.HasChanges && !current.CanUndo, "확정된 편집 시작점이 잘못됐습니다.");
            Check(current.Core.Annotations.Count == 0, "확정 결과가 주석으로 중복 복원됐습니다.");
        });
        current = await SwitchHistoryAndWait(window, other);
        Check(ReferenceEquals(committed, AppServices.History.Items.Single(item => item.Id == originalItem.Id)), "변경 없는 재전환에서 PNG를 다시 생성했습니다.");
        current = await SwitchHistoryAndWait(window, originalItem);
        await Step(window, current, "초기화는 처음 캡처한 원본 복원", () =>
        {
            Invoke(window, "ResetEditButton_Click", window, new RoutedEventArgs());
            CheckPixels(originalPng, current.RenderPng());
        });
        current = await SwitchHistoryAndWait(window, other);
        Check(AppServices.History.Items.Single(item => item.Id == originalItem.Id).EditedPngBytes is null, "초기화 후 이전 편집 결과가 남았습니다.");
        current = await SwitchHistoryAndWait(window, originalItem);
        await Step(window, current, "초기화한 기록의 재진입", () => CheckPixels(originalPng, current.RenderPng()));
    }

    // 놓기 전 포인터·자르기 영역·효과 패널을 전환 시 확정하고 창을 다시 열어도 결과를 보존합니다.
    private static async Task HistoryPendingCommit(ImageEditorWindow window, ShareXEditorSession session, string tool)
    {
        var original = (ScreenshotHistoryItem)Field(window, "_sourceItem")!;
        var other = ScreenshotHistoryItem.Create("다음 이미지", CreatePng(), false, DateTimeOffset.Now);
        await Step(window, session, "미확정 편집 준비", () =>
        {
            AppServices.History.Add(other);
            Invoke(window, "SelectEditorUiTool", tool);
            if (tool == "Padding") session.SetOption("Padding.padding", 12d);
            else
            {
                session.PointerPressed(new SKPoint(20, 20));
                session.PointerMoved(new SKPoint(180, 120));
                DrawingSet(window, "_pointerActive", true);
                DrawingSet(window, "_lastPointerPoint", new SKPoint(180, 120));
            }
        });
        var next = await SwitchHistoryAndWait(window, other);
        var committed = AppServices.History.Items.Single(item => item.Id == original.Id);
        await Step(window, next, "미확정 편집 자동 적용", () =>
        {
            Check(committed.EditedPngBytes is not null, "미확정 편집이 버려졌습니다.");
            using var result = SKBitmap.Decode(committed.DisplayPngBytes);
            var expectedWidth = tool == "Crop" ? 160 : tool == "Padding" ? 344 : 320;
            var expectedHeight = tool == "Crop" ? 100 : tool == "Padding" ? 264 : 240;
            Check(result.Width == expectedWidth && result.Height == expectedHeight, "자동 적용 치수가 다릅니다.");
            Check((Visibility) ((FrameworkElement)Field(window, "EditorEffectPanel")!).Visibility == Visibility.Collapsed, "이전 효과 패널이 남았습니다.");
        });
        var reopened = (ImageEditorWindow)Activator.CreateInstance(typeof(ImageEditorWindow), BindingFlags.NonPublic | BindingFlags.Instance, null, [original], null)!;
        reopened.AppWindow.Hide();
        try
        {
            await ((Task)Field(reopened, "_sourceImageLoadTask")!).WaitAsync(StageTimeout);
            var restored = (ShareXEditorSession)Field(reopened, "_session")!;
            await Step(reopened, restored, "새 편집창에서도 확정 결과 복원", () => CheckPixels(committed.DisplayPngBytes, restored.RenderPng()));
        }
        finally { reopened.Close(); }
    }

    // 보관할 기록이 삭제된 경우 현재 편집을 버리거나 삭제 기록을 되살리지 않습니다.
    private static async Task HistoryCommitFailure(ImageEditorWindow window, ShareXEditorSession session)
    {
        var original = (ScreenshotHistoryItem)Field(window, "_sourceItem")!;
        var other = ScreenshotHistoryItem.Create("다음 이미지", CreatePng(), false, DateTimeOffset.Now);
        await Step(window, session, "삭제된 편집 대상 준비", () =>
        {
            AppServices.History.Add(other);
            session.CommitText(new SKPoint(20, 20), "보존할 편집");
            AppServices.History.RemoveMany([original]);
        });
        var expected = session.RenderPng();
        var switched = await ((Task<bool>)Invoke(window, "TrySwitchSourceItemAsync", other, true)!).WaitAsync(StageTimeout);
        await Step(window, session, "확정 실패 시 현재 편집 보존", () =>
        {
            Check(!switched && ReferenceEquals(session, Field(window, "_session")), "확정 실패에도 이전 세션이 폐기됐습니다.");
            CheckPixels(expected, session.RenderPng());
            Check(AppServices.History.Items.All(item => item.Id != original.Id), "삭제 기록이 되살아났습니다.");
            Check(((TextBlock)Field(window, "EditorStatusText")!).Text.Contains("보관하지 못해"), "확정 실패 원인이 표시되지 않았습니다.");
        });
    }

    // 실제 전환 메서드의 확정 성공과 다음 이미지 로딩까지 기다립니다.
    private static async Task<ShareXEditorSession> SwitchHistoryAndWait(ImageEditorWindow window, ScreenshotHistoryItem item)
    {
        Check(await ((Task<bool>)Invoke(window, "TrySwitchSourceItemAsync", item, true)!).WaitAsync(StageTimeout), "기록 전환 확정 실패");
        await ((Task)Field(window, "_sourceImageLoadTask")!).WaitAsync(StageTimeout);
        return (ShareXEditorSession)Field(window, "_session")!;
    }

    // 비공개 목록 모델에서 기록 식별자를 읽어 실제 선택 항목을 구분합니다.
    private static ScreenshotHistoryItem HistoryEntryItem(object entry) =>
        (ScreenshotHistoryItem)entry.GetType().GetProperty("Item")!.GetValue(entry)!;
}
