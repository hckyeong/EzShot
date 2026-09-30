using System.Reflection;
using EzShot.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

internal sealed partial class VideoSmokeApplication
{
    // 숨김 검사 창에서 공유 RAM 입력의 확정·거부·취소·표시를 검사하고 원래 비율을 복원합니다.
    private static async Task VideoMemoryBudgetChecksAsync(VideoEditorWindow window)
    {
        Program.Stage = "RAM 캐시 상단 입력과 공유 예산";
        Check(!Get<bool>(window, "_persistMemoryBudget"), "RAM 검사는 사용자 설정을 저장하지 않는 창에서 실행해야 합니다.");
        var input = Get<NumberBox>(window, "MemoryBudgetInput");
        var limit = Get<TextBlock>(window, "MemoryBudgetLimitText");
        var error = Get<TextBlock>(window, "MemoryBudgetErrorText");
        var controller = Get<object>(window, "_previewMemoryController");
        var original = MemoryStateValue<int>(controller, "Percent");
        var editor = Editor(window);
        var project = editor.Project;
        var revision = Get<long>(window, "_revision");
        var quality = Get<int>(window, "_previewQualityDivisor");
        var position = Player(window).PlaybackSession.Position;
        Check(original == 20 && input.Value == 20, "RAM 캐시 기본 비율이 20퍼센트가 아닙니다.");
        Check(input.SpinButtonPlacementMode == NumberBoxSpinButtonPlacementMode.Hidden, "RAM 입력에 증감 버튼이 표시됩니다.");
        VerifyMemoryHeaderLocation(window, input);
        Check(HasMemoryUiSubscription(controller, window), "RAM 공유 예산 알림이 편집창에 연결되지 않았습니다.");
        if (!MemoryStateValue<bool>(controller, "Available"))
        {
            Check(!input.IsEnabled && limit.Text.Contains("확인"), "RAM 조회 실패가 입력 비활성화와 안내로 표시되지 않았습니다.");
            Record("RAM 조회 불가 상태", new { available = false, inputDisabled = true });
            return;
        }
        Player(window).Pause();
        try
        {
            SetMemoryCheckText(window, input, "1");
            Check(MemoryStateValue<int>(controller, "Percent") == original, "미확정 RAM 입력이 예산을 변경했습니다.");
            await InvokeTask(window, "ApplyMemoryBudgetAsync");
            await UntilAsync(() => MemoryStateValue<int>(controller, "Percent") == 1 && input.Value == 1, window);
            Check(limit.Text.Contains("상한") && limit.Text.Contains("GiB"), "RAM 상한이 GiB 단위로 표시되지 않았습니다.");
            Check(MemoryStateValue<long>(controller, "LimitBytes") > 0, "1퍼센트 RAM 예산이 양수로 적용되지 않았습니다.");

            foreach (var invalid in new[] { "", "문자", "0", "101", "1.5" })
            {
                SetMemoryCheckText(window, input, invalid);
                await InvokeTask(window, "ApplyMemoryBudgetAsync");
                Check(MemoryStateValue<int>(controller, "Percent") == 1, "잘못된 RAM 입력이 실제 예산에 적용됐습니다.");
                Check(error.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(error.Text), "잘못된 RAM 입력에 오류 안내가 없습니다.");
                Invoke(window, "CancelMemoryBudgetInput");
            }

            SetMemoryCheckText(window, input, "2");
            Invoke(window, "CancelMemoryBudgetInput");
            Check(input.Value == 1 && MemoryStateValue<int>(controller, "Percent") == 1 && !Get<bool>(window, "_closed"),
                "RAM 입력 취소가 직전 값을 복원하지 못했거나 창을 닫았습니다.");
            Check(error.Visibility == Visibility.Collapsed, "RAM 입력 취소 후 이전 오류가 남았습니다.");

            SetMemoryCheckField(window, "_memoryPointerDown", true);
            SetMemoryCheckField(window, "_memoryPointerChanged", false);
            input.Value = 2;
            input.Text = "2";
            Check(Get<bool>(window, "_memoryPointerChanged") && MemoryStateValue<int>(controller, "Percent") == 1,
                "RAM 드래그 중간 값이 즉시 적용됐거나 변경 상태를 기록하지 못했습니다.");
            var beforeRequest = Get<long>(window, "_memoryRequest");
            Invoke(window, "MemoryBudget_PointerReleased", input, null);
            await UntilAsync(() => MemoryStateValue<int>(controller, "Percent") == 2 && Get<int?>(window, "_pendingMemoryPercent") is null, window);
            var afterRequest = Get<long>(window, "_memoryRequest");
            Check(afterRequest == beforeRequest + 1, "RAM 드래그 완료가 한 번의 요청으로 적용되지 않았습니다.");
            Invoke(window, "MemoryBudget_PointerReleased", input, null);
            Check(Get<long>(window, "_memoryRequest") == afterRequest, "중복 포인터 완료가 RAM 설정을 다시 적용했습니다.");
            Check(editor.Project.Clips.SequenceEqual(project.Clips) && editor.Project.Placements.SequenceEqual(project.Placements) &&
                editor.Project.Settings == project.Settings && Get<long>(window, "_revision") == revision &&
                Get<int>(window, "_previewQualityDivisor") == quality, "RAM 설정이 편집 이력이나 미리보기 화질을 변경했습니다.");
            Check(Math.Abs((Player(window).PlaybackSession.Position - position).TotalSeconds) < .1, "RAM 설정이 정지 재생 위치를 변경했습니다.");
            Check(!window.AppWindow.IsVisible, "RAM 검사 중 제품 창이 표시됐습니다.");
            Record("RAM 비율 직접 입력·무효 입력·취소·드래그 최종 확정", new
            {
                initialPercent = original, testedPercents = new[] { 1, 2 }, invalidInputs = 5,
                spinButtonsHidden = true, singleDragCommit = true,
                scope = "Enter와 Esc의 실제 처리 함수를 검사하며 물리 키 라우팅과 마우스 이동은 주입하지 않습니다."
            });
        }
        finally
        {
            Invoke(window, "CancelMemoryBudgetInput");
            SetMemoryCheckText(window, input, original.ToString(System.Globalization.CultureInfo.InvariantCulture));
            await InvokeTask(window, "ApplyMemoryBudgetAsync");
            await UntilAsync(() => MemoryStateValue<int>(controller, "Percent") == original, window);
        }
    }

    // 창 종료 훅 이후 공유 컨트롤러가 닫힌 창의 이벤트 대상을 보관하지 않는지 확인합니다.
    private static async Task VideoMemoryBudgetClosedChecksAsync(VideoEditorWindow window)
    {
        await Get<Task>(window, "_previewCleanupTask").WaitAsync(TimeSpan.FromSeconds(15));
        var controller = Get<object>(window, "_previewMemoryController");
        Check(Get<bool>(window, "_memoryBudgetDisposed"), "닫힌 창의 RAM 입력 수명이 종료되지 않았습니다.");
        Check(!HasMemoryUiSubscription(controller, window), "공유 RAM 컨트롤러에 닫힌 창의 알림 구독이 남았습니다.");
        var cache = Get<object>(window, "_previewFrameCache");
        Check((long)cache.GetType().GetProperty("AllocatedBytes")!.GetValue(cache)! == 0,
            "닫힌 편집창에 미리보기 프레임 배열이 남았습니다.");
        Check(MemoryStateValue<long>(controller, "UsedBytes") == 0, "닫힌 편집창의 네이티브·관리 예약이 반환되지 않았습니다.");
        Record("닫힌 편집창 RAM 알림과 예약 해제", new { detached = true, allocatedBytes = 0, sharedUsedBytes = 0 });
    }

    // 실제 상단 레이아웃에서 RAM 입력이 미리보기 영역보다 위에 배치됐는지 확인합니다.
    private static void VerifyMemoryHeaderLocation(VideoEditorWindow window, NumberBox input)
    {
        var root = Get<Grid>(window, "EditorRoot");
        var preview = Get<Grid>(window, "PreviewTabs");
        root.UpdateLayout();
        var top = input.TransformToVisual(root).TransformPoint(new Point());
        var previewTop = preview.TransformToVisual(root).TransformPoint(new Point());
        Check(input.ActualWidth > 0 && top.Y >= 0 && top.Y + input.ActualHeight <= previewTop.Y,
            "RAM 비율 입력이 편집창 맨 위 제목 영역에 배치되지 않았습니다.");
        Check(VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(input))) is EditorOptionsPanel,
            "RAM 설정이 상단 줄바꿈 패널 안에 없습니다.");
    }

    // 사용자 입력과 같은 미확정 텍스트를 설정하되 물리 포커스는 옮기지 않습니다.
    private static void SetMemoryCheckText(VideoEditorWindow window, NumberBox input, string text)
    {
        SetMemoryCheckField(window, "_editingMemoryBudget", true);
        input.Text = text;
    }

    // 숨김 입력 검사를 위해 포인터 및 편집 상태만 직접 설정합니다.
    private static void SetMemoryCheckField(VideoEditorWindow window, string name, object value) =>
        typeof(VideoEditorWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);

    // 내부 공유 컨트롤러의 공개 상태 스냅샷에서 필요한 값만 읽습니다.
    private static T MemoryStateValue<T>(object controller, string name)
    {
        var state = controller.GetType().GetProperty("State")!.GetValue(controller)!;
        return (T)state.GetType().GetProperty(name)!.GetValue(state)!;
    }

    // 공유 이벤트의 호출 목록에서 해당 창의 UI 갱신 구독만 확인합니다.
    private static bool HasMemoryUiSubscription(object controller, VideoEditorWindow window) =>
        controller.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Select(field => field.GetValue(controller)).OfType<Delegate>()
            .SelectMany(handler => handler.GetInvocationList())
            .Any(handler => ReferenceEquals(handler.Target, window) && handler.Method.Name == "MemoryBudget_Changed");
}
