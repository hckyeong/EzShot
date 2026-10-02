using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Playback;
using Windows.System;

internal sealed partial class VideoSmokeApplication
{
    // 사용자 클립보드를 보존하며 숨김 창의 재생·도구·편집 이력과 입력 보호를 검증합니다.
    private static async Task VideoShortcutsAsync(VideoEditorWindow window)
    {
        Program.Stage = "영상 기본 단축키";
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var project = Editor(window).Project;
        var selected = Get<Guid?>(window, "_selectedClip");
        var focusedButton = Get<Button>(window, "PlayButton");
        var control = VirtualKeyModifiers.Control;
        var redo = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift;
        var originalClipboard = Get<EzShot.App.Services.IVideoTimelineClipboard>(window, "_timelineClipboard");
        SetClipSpeedCheckField(window, "_timelineClipboard", new TestTimelineClipboard());

        // 물리 포커스를 옮기지 않고 실제 입력 처리기에 포커스 종류와 키 상태를 전달합니다.
        bool Key(VirtualKey key, VirtualKeyModifiers modifiers = VirtualKeyModifiers.None, DependencyObject? focused = null, bool repeated = false) =>
            (bool)Invoke(window, "TryExecuteVideoShortcut", key, modifiers, focused ?? focusedButton, repeated)!;

        try
        {
            Check(Key(VirtualKey.C) && timeline.RazorMode, "C가 자르기 도구를 선택하지 않았습니다.");
            Check(Key(VirtualKey.V) && !timeline.RazorMode, "V가 선택 도구로 돌아가지 않았습니다.");
            Check(Key(VirtualKey.C, control) && !timeline.RazorMode, "Ctrl+C 복사가 컷 도구로 잘못 처리됐습니다.");
            Check(!Key(VirtualKey.Space, VirtualKeyModifiers.Menu), "Alt+Space 시스템 키를 가로챘습니다.");
            foreach (var input in new DependencyObject[] { new TextBox(), Get<NumberBox>(window, "ClipSpeedInput"), new RichEditBox(), new ComboBox(), new MenuFlyoutItem() })
            {
                Check(!Key(VirtualKey.C, focused: input) && !Key(VirtualKey.Space, focused: input) &&
                    !Key(VirtualKey.Z, control, input) && !Key(VirtualKey.Z, redo, input), "입력칸 또는 메뉴의 편집 키를 가로챘습니다.");
            }
            Record("C·V 도구 전환과 입력칸·조합키 보호", new { protectedControlTypes = 5 });

            await InvokeTask(window, "SeekProgramAsync", TimeSpan.FromSeconds(.5));
            Check(Key(VirtualKey.Space), "Space 재생 키를 처리하지 않았습니다.");
            await UntilAsync(() => Player(window).PlaybackSession.PlaybackState == MediaPlaybackState.Playing, window);
            Check(Key(VirtualKey.Space, repeated: true) && Player(window).PlaybackSession.PlaybackState == MediaPlaybackState.Playing,
                "Space를 누르고 있을 때 재생이 반복 전환됐습니다.");
            Check(Key(VirtualKey.Space), "Space 일시정지 키를 처리하지 않았습니다.");
            await UntilAsync(() => Player(window).PlaybackSession.PlaybackState == MediaPlaybackState.Paused, window);
            Record("Space 재생·일시정지와 키 반복 방지", new { paused = true });

            var clip = project.Clips.Single(item => item.Id == selected);
            var start = VideoTimelineLayout.GetClipStart(project, clip);
            var end = VideoTimelineLayout.GetClipEnd(project, clip);
            await InvokeTask(window, "SeekProgramAsync", start + TimeSpan.FromTicks((end - start).Ticks / 2));
            var count = project.Clips.Count;
            Check(Key(VirtualKey.K, control), "Ctrl+K 분할을 처리하지 않았습니다.");
            await UntilAsync(() => Editor(window).Project.Clips.Count == count + 1 && Get<long>(window, "_revision") == Get<long>(window, "_savedRevision") && Get<bool>(window, "_previewReady"), window);
            var split = Editor(window).Project.Clips.ToArray();
            Check(Key(VirtualKey.Z, control), "Ctrl+Z 실행 취소를 처리하지 않았습니다.");
            await UntilAsync(() => Editor(window).Project.Clips.Count == count && Get<long>(window, "_revision") == Get<long>(window, "_savedRevision") && Get<bool>(window, "_previewReady"), window);
            Check(Editor(window).Project.Clips.SequenceEqual(project.Clips), "단축키 실행 취소가 원본 편집을 복원하지 않았습니다.");
            Check(Key(VirtualKey.Z, redo), "Ctrl+Shift+Z 다시 실행을 처리하지 않았습니다.");
            await UntilAsync(() => Editor(window).Project.Clips.Count == count + 1 && Get<long>(window, "_revision") == Get<long>(window, "_savedRevision") && Get<bool>(window, "_previewReady"), window);
            Check(Editor(window).Project.Clips.SequenceEqual(split), "단축키 다시 실행 결과가 분할 결과와 다릅니다.");
            Check(Key(VirtualKey.Z, control), "검사 분할을 되돌리지 못했습니다.");
            await UntilAsync(() => Editor(window).Project.Clips.Count == count && Get<long>(window, "_revision") == Get<long>(window, "_savedRevision") && Get<bool>(window, "_previewReady"), window);
            Record("Ctrl+K 분할·Ctrl+Z 실행 취소·Ctrl+Shift+Z 다시 실행", new { restored = true, clips = count });
            CheckFocus();
        }
        finally
        {
            SetClipSpeedCheckField(window, "_timelineClipboard", originalClipboard);
            Player(window).Pause();
            Invoke(window, "SetRazor", false);
            await InvokeTask(window, "SeekProgramAsync", project.Playhead);
        }
    }
}
