using EzShot.App.Services;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

internal sealed partial class VideoSmokeApplication
{
    // 사용자 클립보드를 건드리지 않고 실제 편집 명령과 단축키를 검증하는 저장소입니다.
    private sealed class TestTimelineClipboard : IVideoTimelineClipboard
    {
        public VideoTimelineSelection? Selection { get; set; }
        public bool FailWrite { get; set; }
        public bool HasSelection => Selection is not null;
        // 운영체제 클립보드 사용 중 오류와 정상 기록을 재현합니다.
        public void SetSelection(VideoTimelineSelection selection)
        {
            if (FailWrite) throw new InvalidOperationException("검사: 클립보드를 사용할 수 없습니다.");
            Selection = selection;
        }
        // 교체되었거나 비어 있는 클립보드까지 같은 계약으로 조회합니다.
        public Task<VideoTimelineSelection?> GetSelectionAsync() => Task.FromResult(Selection);
        // 창 종료의 보관값 해제를 검증할 수 있도록 참조를 비웁니다.
        public void Clear() => Selection = null;
    }

    // 숨김 창에서 실제 조각 복사·잘라내기·붙여넣기와 메뉴·단축키·이력을 검증합니다.
    private static async Task VideoTimelineClipboardChecksAsync(VideoEditorWindow window, VideoAsset asset)
    {
        await CheckTimelineMultiSelectionAsync(window, asset);
        Program.Stage = "선택 조각 클립보드";
        var originalEditor = Editor(window);
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var originalTimelineClips = timeline.Selection.SelectedClipIds.ToArray();
        var originalTimelineEffects = timeline.Selection.SelectedEffectIds.ToArray();
        var originalTimelineFocus = Get<bool>(window, "_timelineSelectionFocus");
        var originalExplicitSelection = Get<bool>(timeline, "_explicitSelection");
        var originalClipboard = Get<IVideoTimelineClipboard>(window, "_timelineClipboard");
        var originalClip = Get<Guid?>(window, "_selectedClip");
        var originalEffect = Get<Guid?>(window, "_selectedEffectId");
        var clipboard = new TestTimelineClipboard();
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 180)));
        try
        {
            editor.Insert(asset.Id, asset.Duration, TimeSpan.Zero, 320, 180);
            editor.Split(TimeSpan.FromSeconds(2), editor.Project.Clips[0].Id, true);
            editor.SetViewState(TimeSpan.FromSeconds(1.633), 80);
            var source = editor.Project.Clips[1];
            SetClipSpeedCheckField(window, "_editor", editor);
            SetClipSpeedCheckField(window, "_timelineClipboard", clipboard);
            SetClipSpeedCheckField(window, "_selectedEffectId", null);
            SetClipSpeedCheckField(window, "_effectTool", null);
            SetClipSpeedCheckField(window, "_showingSource", false);
            Invoke(window, "ClearPlacementSelection");
            SetClipSpeedCheckField(window, "_selectedClip", source.Id);
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
            var before = editor.Project;
            await ClipboardKeyAsync(window, VirtualKey.C);
            Check(clipboard.HasSelection && editor.Project.Clips.SequenceEqual(before.Clips), "복사가 원본을 변경했거나 복사본을 만들지 못했습니다.");
            Invoke(window, "TimelineEditMenu_Opening", window, new object());
            Check(Get<MenuFlyoutItem>(window, "CopyTimelineItem").IsEnabled && Get<MenuFlyoutItem>(window, "PasteTimelineItem").IsEnabled,
                "편집 메뉴가 선택과 클립보드 상태를 반영하지 않았습니다.");
            await ClipboardKeyAsync(window, VirtualKey.V);
            var pasted = editor.Project.Clips[^1];
            Check(editor.Project.Clips.Count == 3 && pasted.SourceIn == source.SourceIn && pasted.SourceOut == source.SourceOut &&
                pasted.AssetId == source.AssetId && pasted.TrackId != source.TrackId && pasted.PlacementId != source.PlacementId &&
                editor.GetClipStart(pasted.Id) == before.Playhead && editor.Project.Playhead == before.Playhead,
                "선택한 컷의 새 레이어 붙여넣기가 구간·독립 배치·현재 시각을 보존하지 못했습니다.");
            await ClipboardKeyAsync(window, VirtualKey.Z);
            Check(editor.Project.Clips.SequenceEqual(before.Clips), "붙여넣기를 한 번에 취소하지 못했습니다.");
            await ClipboardKeyAsync(window, VirtualKey.Z, true);
            Check(editor.Project.Clips[^1] == pasted, "붙여넣기 다시 실행 결과가 다릅니다.");
            await ClipboardKeyAsync(window, VirtualKey.Z);
            Invoke(window, "ClearPlacementSelection");
            SetClipSpeedCheckField(window, "_selectedClip", source.Id);
            Invoke(window, "RefreshEditor");
            clipboard.FailWrite = true;
            await ClipboardKeyAsync(window, VirtualKey.X);
            Check(editor.Project.Clips.SequenceEqual(before.Clips), "클립보드 기록 실패 시 조각이 잘렸습니다.");
            clipboard.FailWrite = false;
            await ClipboardKeyAsync(window, VirtualKey.X);
            Check(editor.Project.Clips.Count == 1 && editor.Project.Clips[0] == before.Clips[0], "잘라내기가 같은 레이어의 다른 컷을 변경했습니다.");
            await ClipboardKeyAsync(window, VirtualKey.V);
            Check(editor.Project.Clips.Count == 2 && editor.Project.Clips[^1].SourceIn == source.SourceIn, "잘라낸 조각이 붙여넣기되지 않았습니다.");
            Record("영상 조각 복사·잘라내기·붙여넣기·이력", new { outputStart = editor.GetClipStart(editor.Project.Clips[^1].Id), sourceIn = source.SourceIn, independentPlacement = true });

            var effect = new VideoEffect(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Text, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4),
                25, 30, 200, 80, new(Text: "복사한\n텍스트", FontSize: 24, Opacity: .7));
            await InvokeTask(window, "RunEditAsync", (Func<bool>)(() => editor.AddEffect(effect)));
            await InvokeTask(window, "SelectEffectAsync", effect.Id);
            await ClipboardKeyAsync(window, VirtualKey.C);
            await ClipboardKeyAsync(window, VirtualKey.V);
            var effectCopy = editor.Project.Effects[^1];
            Check(editor.Project.Effects.Count == 2 && effectCopy.Style == effect.Style && effectCopy.Start == editor.Project.Playhead &&
                effectCopy.TrackId != effect.TrackId && effectCopy.Id != effect.Id && Get<Guid?>(window, "_selectedEffectId") == effectCopy.Id,
                "텍스트 효과 붙여넣기의 속성·시간·독립 선택이 잘못됐습니다.");
            clipboard.Clear();
            var after = editor.Project;
            await ClipboardKeyAsync(window, VirtualKey.V);
            Check(editor.Project.Effects.SequenceEqual(after.Effects) && editor.Project.Clips.SequenceEqual(after.Clips),
                "비어 있거나 교체된 클립보드에서 이전 조각을 붙였습니다.");
            foreach (var input in new DependencyObject[] { new TextBox(), Get<NumberBox>(window, "ClipSpeedInput"), new RichEditBox() })
                foreach (var key in new[] { VirtualKey.C, VirtualKey.X, VirtualKey.V })
                    Check(!(bool)Invoke(window, "TryExecuteVideoShortcut", key, VirtualKeyModifiers.Control, input, false)!, "입력칸의 복사·잘라내기·붙여넣기를 가로챘습니다.");
            Check(!(bool)Invoke(window, "TryExecuteVideoShortcut", VirtualKey.X, VirtualKeyModifiers.Control, Get<ListView>(window, "VideoList"), false)!,
                "원본 목록 포커스에서 타임라인 잘라내기를 처리했습니다.");
            Record("효과 조각·빈 클립보드·입력 보호", new { effects = editor.Project.Effects.Count, protectedInputs = 3 });
            await CaptureLayoutAsync(window);
            CheckFocus();
        }
        finally
        {
            clipboard.Clear();
            SetClipSpeedCheckField(window, "_timelineClipboard", originalClipboard);
            SetClipSpeedCheckField(window, "_editor", originalEditor);
            Invoke(window, "ClearPlacementSelection");
            SetClipSpeedCheckField(window, "_selectedClip", originalClip);
            SetClipSpeedCheckField(window, "_selectedEffectId", originalEffect);
            SetClipSpeedCheckField(window, "_timelineSelectionFocus", originalTimelineFocus);
            timeline.Selection.Replace(originalTimelineClips, originalTimelineEffects);
            SetTrackMoveField(timeline, "_explicitSelection", originalExplicitSelection);
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
            await InvokeTask(window, "SaveProjectAsync");
        }
    }

    // 물리 키 입력 없이 실제 단축키 처리와 비동기 저장·미리보기 완료를 기다립니다.
    private static async Task ClipboardKeyAsync(VideoEditorWindow window, VirtualKey key, bool shift = false)
    {
        var modifiers = VirtualKeyModifiers.Control | (shift ? VirtualKeyModifiers.Shift : VirtualKeyModifiers.None);
        Check((bool)Invoke(window, "TryExecuteVideoShortcut", key, modifiers, Get<Button>(window, "PlayButton"), false)!, "클립보드·이력 단축키를 처리하지 않았습니다.");
        await UntilAsync(() => !Get<bool>(window, "_workspaceBusy") && Get<long>(window, "_revision") == Get<long>(window, "_savedRevision"), window);
        await AwaitEffectsReadyAsync(window);
    }
}
