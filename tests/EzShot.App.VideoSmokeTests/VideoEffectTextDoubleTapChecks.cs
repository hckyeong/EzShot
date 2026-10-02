using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml.Controls;

internal sealed partial class VideoSmokeApplication
{
    // 숨김 캔버스에서 기존 텍스트의 더블클릭 재편집·취소·이력과 텍스트 도구의 선택 우선을 확인합니다.
    private static async Task CheckEffectTextDoubleTapAsync(VideoEditorWindow window)
    {
        Program.Stage = "캔버스 텍스트 더블클릭 재편집";
        var original = Editor(window);
        var originalTool = Get<VideoEffectKind?>(window, "_effectTool");
        var originalStyle = Get<VideoEffectStyle>(window, "_effectStyle");
        var originalSelection = Get<Guid?>(window, "_selectedEffectId");
        var originalClip = Get<Guid?>(window, "_selectedClip");
        var originalPlacements = Get<HashSet<Guid>>(window, "_selectedPlacementIds").ToArray();
        try
        {
            Invoke(window, "CancelEffectInteraction");
            var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 180)));
            var text = new VideoEffect(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Text,
                TimeSpan.Zero, TimeSpan.FromSeconds(3), 40, 50, 200, 60, new(Text: "기존 내용", FontSize: 24));
            editor.AddEffect(text);
            SetClipSpeedCheckField(window, "_editor", editor);
            SetClipSpeedCheckField(window, "_selectedEffectId", null);
            SetClipSpeedCheckField(window, "_effectTool", null);
            Invoke(window, "ClearPlacementSelection");
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
            var point = EffectScreenPoint(window, 80, 75);

            Check((bool)Invoke(window, "BeginEffectGesture", point)!, "텍스트의 첫 클릭 선택에 실패했습니다.");
            await CompleteCanvasEffectAsync(window);
            Check((bool)Invoke(window, "BeginEffectGesture", point)!, "텍스트의 두 번째 클릭 선택에 실패했습니다.");
            Check((bool)Invoke(window, "TryBeginEffectTextEditAt", point)!, "텍스트 더블클릭이 입력창을 열지 못했습니다.");
            Check(Get<object?>(window, "_effectGesture") is null && !Get<bool>(window, "_textEffectIsNew"),
                "더블클릭 전 이동 제스처가 남았거나 기존 텍스트를 신규 생성으로 처리했습니다.");
            var input = Get<TextBox>(window, "_effectTextBox");
            Check(input.Text == text.Style.Text && input.AcceptsReturn, "기존 내용이나 여러 줄 입력이 복원되지 않았습니다.");
            input.Text = "수정한 첫째 줄\r둘째 줄";
            Check(!(bool)Invoke(window, "TryBeginEffectTextEditAt", point)! && ReferenceEquals(input, Get<TextBox>(window, "_effectTextBox")),
                "입력 중 더블클릭이 입력창과 작성 내용을 초기화했습니다.");
            await InvokeTask(window, "CompleteEffectGestureAsync");
            await InvokeTask(window, "CompleteEffectTextAsync", true);
            await AwaitEffectsReadyAsync(window);
            var edited = editor.Project.Effects.Single();
            Check(edited.Id == text.Id && edited.TrackId == text.TrackId && edited.Start == text.Start && edited.End == text.End
                && edited.X == text.X && edited.Y == text.Y && edited.Style.Text.Contains("둘째 줄"),
                "내용 재편집이 기존 효과의 식별자·트랙·시간·위치를 바꾸거나 새 효과를 만들었습니다.");
            await InvokeTask(window, "RunEditAsync", (Func<bool>)editor.Undo);
            await AwaitEffectsReadyAsync(window);
            Check(editor.Project.Effects.Single() == text, "텍스트 수정이 실행 취소 한 번으로 복원되지 않았습니다.");
            Record("선택 모드 더블클릭·여러 줄 확정·단일 실행 취소", new { text.Id });

            Invoke(window, "SelectEffectTool", VideoEffectKind.Text);
            point = EffectScreenPoint(window, 80, 75);
            Invoke(window, "BeginEffectGesture", point);
            await CompleteCanvasEffectAsync(window);
            Check(Get<TextBox?>(window, "_effectTextBox") is null && editor.Project.Effects.Count == 1,
                "텍스트 도구의 첫 클릭이 기존 글자 위에 빈 입력창을 생성했습니다.");
            Check((bool)Invoke(window, "TryBeginEffectTextEditAt", point)!, "텍스트 도구에서 기존 글자를 재편집하지 못했습니다.");
            Get<TextBox>(window, "_effectTextBox").Text = "취소할 내용";
            await InvokeTask(window, "CompleteEffectTextAsync", false);
            Check(editor.Project.Effects.Single() == text, "재편집 취소가 원래 텍스트를 변경했습니다.");
            Record("텍스트 도구 재편집·중복 생성 방지·취소", new { effects = editor.Project.Effects.Count });

            Invoke(window, "SelectEffectTool", VideoEffectKind.Text);
            Invoke(window, "BeginEffectGesture", point);
            Invoke(window, "UpdateEffectGesture", EffectScreenPoint(window, 90, 80), false, false);
            await CompleteCanvasEffectAsync(window);
            var moved = editor.Project.Effects.Single();
            Check(Math.Abs(moved.X - text.X - 10) < .01 && Math.Abs(moved.Y - text.Y - 5) < .01,
                "텍스트 도구의 기존 글자 드래그 이동이 동작하지 않습니다.");
            Invoke(window, "BeginEffectGesture", EffectScreenPoint(window, 280, 145));
            await InvokeTask(window, "CompleteEffectGestureAsync");
            Check(Get<TextBox>(window, "_effectTextBox").Text == "" && Get<bool>(window, "_textEffectIsNew"),
                "빈 공간 클릭으로 새 텍스트를 입력할 수 없습니다.");
            await InvokeTask(window, "CompleteEffectTextAsync", false);
            Record("기존 텍스트 드래그·빈 공간 신규 입력", new { moved.X, moved.Y });

            point = EffectScreenPoint(window, 90, 80);
            var cover = text with { Id = Guid.NewGuid(), TrackId = Guid.NewGuid(), Kind = VideoEffectKind.Rectangle };
            editor.AddEffect(cover);
            Check(!(bool)Invoke(window, "TryBeginEffectTextEditAt", point)!, "위 도형에 가려진 텍스트를 재편집했습니다.");
            editor.RemoveEffect(cover.Id);
            editor.SetEffectTrackVisible(text.TrackId, false);
            Check(!(bool)Invoke(window, "TryBeginEffectTextEditAt", point)!, "숨긴 텍스트가 더블클릭에 반응했습니다.");
            editor.SetEffectTrackVisible(text.TrackId, true);
            editor.SetViewState(TimeSpan.FromSeconds(3), editor.Project.PixelsPerSecond);
            Check(!(bool)Invoke(window, "TryBeginEffectTextEditAt", point)!, "표시 구간 밖 텍스트가 더블클릭에 반응했습니다.");
            editor.SetViewState(TimeSpan.Zero, editor.Project.PixelsPerSecond);
            Invoke(window, "SelectEffectTool", VideoEffectKind.Mosaic);
            Check(!(bool)Invoke(window, "TryBeginEffectTextEditAt", point)!, "다른 효과 그리기 중 더블클릭이 텍스트 편집으로 전환했습니다.");
            Record("겹친 도형·숨김·시간 밖·다른 도구의 입력 보호", new { cases = 4 });
        }
        finally
        {
            Invoke(window, "CancelEffectInteraction");
            await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
            SetClipSpeedCheckField(window, "_editor", original);
            SetClipSpeedCheckField(window, "_effectTool", originalTool);
            SetClipSpeedCheckField(window, "_effectStyle", originalStyle);
            SetClipSpeedCheckField(window, "_selectedEffectId", originalSelection);
            SetClipSpeedCheckField(window, "_selectedClip", originalClip);
            var placements = Get<HashSet<Guid>>(window, "_selectedPlacementIds");
            placements.Clear(); placements.UnionWith(originalPlacements);
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
        }
    }
}
