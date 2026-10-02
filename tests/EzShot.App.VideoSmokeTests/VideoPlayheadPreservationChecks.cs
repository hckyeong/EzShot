using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using Microsoft.UI.Xaml.Controls;

internal sealed partial class VideoSmokeApplication
{
    // 선택·삽입·재편집·조작 시작은 현재 시각을 유지하고 명시적인 탐색만 재생 선을 이동하는지 확인합니다.
    private static async Task CheckPlayheadPreservationAsync(VideoEditorWindow window, VideoAsset asset)
    {
        Program.Stage = "영상 편집 현재 시각 유지";
        var original = Editor(window);
        var originalTool = Get<VideoEffectKind?>(window, "_effectTool");
        var originalStyle = Get<VideoEffectStyle>(window, "_effectStyle");
        var originalSelection = Get<Guid?>(window, "_selectedEffectId");
        var originalClip = Get<Guid?>(window, "_selectedClip");
        var originalPlacements = Get<HashSet<Guid>>(window, "_selectedPlacementIds").ToArray();
        var originalLimit = Get<int>(window, "_previewFrameRateLimit");
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        try
        {
            Invoke(window, "CancelEffectInteraction");
            var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 180)));
            editor.Insert(asset.Id, asset.Duration, TimeSpan.Zero, 320, 180);
            editor.Insert(asset.Id, asset.Duration, TimeSpan.FromSeconds(8), 320, 180);
            var later = editor.Project.Clips[^1];
            var text = new VideoEffect(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Text,
                TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(7), 40, 50, 200, 60, new(Text: "시간 유지", FontSize: 24));
            editor.AddEffect(text);
            var position = TimeSpan.FromSeconds(1.633);
            editor.SetViewState(position, editor.Project.PixelsPerSecond);
            SetClipSpeedCheckField(window, "_editor", editor);
            SetClipSpeedCheckField(window, "_selectedEffectId", null);
            SetClipSpeedCheckField(window, "_effectTool", null);
            Invoke(window, "ClearPlacementSelection");
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
            await AwaitEffectsReadyAsync(window);

            Invoke(window, "Timeline_Requested", timeline, new VideoTimelineRequest("select", later.Id, TimeSpan.FromSeconds(9)));
            Check(editor.Project.Playhead == position && timeline.Playhead == position && Get<Guid?>(window, "_selectedClip") == later.Id,
                "표시 구간 밖의 소스 선택이 현재 시각을 이동하거나 선택을 잃었습니다.");
            Check(Get<HashSet<Guid>>(window, "_selectedPlacementIds").Count == 0, "표시 구간 밖 소스의 캔버스 손잡이가 활성화됐습니다.");
            await InvokeTask(window, "SelectEffectAsync", text.Id);
            Check(editor.Project.Playhead == position && timeline.Playhead == position, "표시 구간 밖 효과 선택이 시작점으로 이동했습니다.");
            await InvokeTask(window, "EditTimelineEffectTextAsync", text.Id);
            Check(Get<TextBox>(window, "_effectTextBox").Text == text.Style.Text && editor.Project.Playhead == position,
                "표시 구간 밖 텍스트 재편집이 현재 시각을 이동했습니다.");
            Get<TextBox>(window, "_effectTextBox").Text = "현재 시간 그대로 수정";
            await InvokeTask(window, "CompleteEffectTextAsync", true);
            await AwaitEffectsReadyAsync(window);
            Check(editor.Project.Playhead == position && timeline.Playhead == position, "텍스트 확정이 현재 시각을 이동했습니다.");
            Record("비활성 소스·효과 선택 및 텍스트 재편집 시각 유지", new { position });

            foreach (var limit in new[] { 0, 24, 10 })
            {
                SetClipSpeedCheckField(window, "_previewFrameRateLimit", limit);
                foreach (var panOnly in new[] { false, true })
                {
                    Invoke(window, "BeginCanvasInteraction", panOnly);
                    Check(editor.Project.Playhead == position && timeline.Playhead == position,
                        "캔버스 조작이 정지 시각을 미리보기 프레임 경계로 이동했습니다.");
                    Invoke(window, "CancelEffectInteraction");
                }
            }
            SetClipSpeedCheckField(window, "_previewFrameRateLimit", originalLimit);
            await InvokeTask(window, "InsertVideoAsync", asset.Id, TimeSpan.FromSeconds(15), null, null, null, null, null);
            Check(editor.Project.Clips[^1].Start == TimeSpan.FromSeconds(15) && editor.Project.Playhead == position && timeline.Playhead == position,
                "영상 삽입이 지정한 위치에 추가되지 않거나 재생 선을 삽입점으로 옮겼습니다.");
            await InvokeTask(window, "RunEditAsync", (Func<bool>)editor.Undo);
            await InvokeTask(window, "RunEditAsync", (Func<bool>)editor.Redo);
            Check(editor.Project.Playhead == position && timeline.Playhead == position, "실행 취소·다시 실행이 현재 시각을 변경했습니다.");
            Record("미리보기 FPS별 조작·화면 이동·영상 삽입·실행 취소 시각 유지", new { limits = 3, insertion = 15 });

            await InvokeTask(window, "ShowSourceAsync", asset.Id);
            await AwaitEffectsReadyAsync(window);
            Invoke(window, "Timeline_Requested", timeline, new VideoTimelineRequest("select", later.Id, TimeSpan.FromSeconds(9)));
            await UntilAsync(() => !Get<bool>(window, "_showingSource") && Get<bool>(window, "_previewReady"), window);
            Check(editor.Project.Playhead == position && timeline.Playhead == position,
                "원본 보기에서 소스를 선택해 편집본으로 돌아올 때 현재 시각이 변경됐습니다.");
            await InvokeTask(window, "ShowSourceAsync", asset.Id);
            await InvokeTask(window, "SelectEffectAsync", text.Id);
            await AwaitEffectsReadyAsync(window);
            Check(editor.Project.Playhead == position && timeline.Playhead == position,
                "원본 보기에서 효과를 선택해 편집본으로 돌아올 때 현재 시각이 변경됐습니다.");
            Invoke(window, "Timeline_Requested", timeline, new VideoTimelineRequest("seek", Guid.Empty, TimeSpan.FromSeconds(2.5)));
            Check(editor.Project.Playhead == TimeSpan.FromSeconds(2.5) && timeline.Playhead == editor.Project.Playhead,
                "명시적인 타임라인 탐색이 차단됐습니다.");
            await InvokeTask(window, "StepFrameAsync", 1);
            Check(editor.Project.Playhead > TimeSpan.FromSeconds(2.5) && editor.Project.Playhead < TimeSpan.FromSeconds(2.54),
                "한 프레임 이동 버튼이 차단됐습니다.");
            Record("원본에서 편집본 복귀 시각 보존·명시 탐색·한 프레임 이동 유지", new { verified = true });
        }
        finally
        {
            Invoke(window, "CancelEffectInteraction");
            SetClipSpeedCheckField(window, "_editor", original);
            SetClipSpeedCheckField(window, "_effectTool", originalTool);
            SetClipSpeedCheckField(window, "_effectStyle", originalStyle);
            SetClipSpeedCheckField(window, "_selectedEffectId", originalSelection);
            SetClipSpeedCheckField(window, "_selectedClip", originalClip);
            SetClipSpeedCheckField(window, "_previewFrameRateLimit", originalLimit);
            var placements = Get<HashSet<Guid>>(window, "_selectedPlacementIds");
            placements.Clear(); placements.UnionWith(originalPlacements);
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
        }
    }
}
