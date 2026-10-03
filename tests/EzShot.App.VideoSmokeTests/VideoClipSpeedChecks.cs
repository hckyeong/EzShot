using System.Globalization;
using System.Reflection;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml.Controls;

internal sealed partial class VideoSmokeApplication
{
    // 숨김 제품 창의 실제 배속 입력에서 한 번의 저장·뒤쪽 이동·분할·취소를 검증합니다.
    private static async Task ClipSpeedInputChecksAsync(VideoEditorWindow window)
    {
        Program.Stage = "선택 클립 배속 입력과 뒤쪽 자동 이동";
        var editor = Editor(window);
        var original = editor.Project;
        var selected = original.Clips.MaxBy(c => VideoTimelineLayout.GetClipDuration(original, c))!;
        var originalCount = original.Clips.Count;
        Invoke(window, "ClearPlacementSelection");
        SetClipSpeedCheckField(window, "_selectedClip", selected.Id);
        Invoke(window, "SyncPlacementSelection", true);
        var middle = editor.GetClipStart(selected.Id) + VideoTimelineLayout.GetClipDuration(original, selected) / 2;
        await RequestAsync(window, "split", selected.Id, middle, originalCount + 1);
        var right = editor.Project.Clips.Single(c => c.TrackId == selected.TrackId && c.Id != selected.Id);
        await RequestAsync(window, "move", right.Id, editor.GetClipStart(right.Id) + TimeSpan.FromSeconds(1), originalCount + 1);
        var beforeSpeed = editor.Project;
        var first = beforeSpeed.Clips.Single(c => c.Id == selected.Id);
        right = beforeSpeed.Clips.Single(c => c.Id == right.Id);
        var gap = right.Start - first.Start - VideoTimelineLayout.GetClipBaseDuration(first);
        await InvokeTask(window, "SeekProgramAsync", editor.GetClipStart(first.Id));
        Invoke(window, "ClearPlacementSelection");
        SetClipSpeedCheckField(window, "_selectedClip", first.Id);
        Invoke(window, "SyncPlacementSelection", true);
        Invoke(window, "RefreshEditor");
        var input = Get<NumberBox>(window, "ClipSpeedInput");
        Check(input.IsEnabled, "단일 클립 선택 후 배속 입력이 활성화되지 않았습니다.");
        var revision = Get<long>(window, "_revision");
        input.Value = .5;
        input.Text = .5.ToString(CultureInfo.InvariantCulture);
        SetClipSpeedCheckField(window, "_clipSpeedTarget", new[] { first.Id });
        Check(ReferenceEquals(editor.Project, beforeSpeed) || editor.Project.Clips.SequenceEqual(beforeSpeed.Clips), "미확정 입력이 편집본을 변경했습니다.");
        await InvokeTask(window, "ApplyClipSpeedAsync");
        await UntilAsync(() => Get<bool>(window, "_previewReady") && Get<long>(window, "_savedRevision") == Get<long>(window, "_revision"), window);
        Check(Get<long>(window, "_revision") == revision + 1, "배속 입력 한 번이 여러 편집을 만들었습니다.");
        var changed = editor.Project.Clips.Single(c => c.Id == first.Id);
        var moved = editor.Project.Clips.Single(c => c.Id == right.Id);
        Check(changed.PlaybackSpeed == .5 && changed.SourceIn == first.SourceIn && changed.SourceOut == first.SourceOut && changed.Start == first.Start,
            "배속 입력이 선택 원본 구간 또는 시작 시각을 바꿨습니다.");
        Check(moved.Start - changed.Start - VideoTimelineLayout.GetClipBaseDuration(changed) == gap,
            "배속 변경 후 같은 트랙의 기존 빈 간격이 달라졌습니다.");
        Check(editor.Project.Clips.Where(c => c.TrackId != first.TrackId).SequenceEqual(beforeSpeed.Clips.Where(c => c.TrackId != first.TrackId)),
            "클립 배속이 다른 트랙을 이동했습니다.");
        await UntilAsync(() => Math.Abs(Player(window).PlaybackSession.NaturalDuration.TotalSeconds - editor.Duration.TotalSeconds) < .05, window);
        Check(Player(window).PlaybackSession.PlaybackRate == 1, "클립 배속에 재생기 배속이 중복 적용됐습니다.");
        var splitHead = editor.GetClipStart(first.Id) + TimeSpan.FromSeconds(1);
        await InvokeTask(window, "SeekProgramAsync", splitHead);
        await ButtonEditAsync(window, "Split_Click", originalCount + 2);
        Check(editor.GetClipEnd(first.Id) == splitHead, "배속 클립의 재생 선 분할 위치가 다릅니다.");
        Check(editor.Project.Clips.Where(c => c.TrackId == first.TrackId && c.Id != right.Id).All(c => c.PlaybackSpeed == .5),
            "배속 클립을 분할한 조각이 배속을 상속하지 않았습니다.");
        await ButtonEditAsync(window, "Undo_Click", originalCount + 1);
        await ButtonEditAsync(window, "Undo_Click", originalCount + 1);
        Check(editor.Project.Clips.SequenceEqual(beforeSpeed.Clips), "한 번의 배속 실행 취소가 뒤쪽 위치까지 복구하지 못했습니다.");
        await ButtonEditAsync(window, "Undo_Click", originalCount + 1);
        await ButtonEditAsync(window, "Undo_Click", originalCount);
        Check(editor.Project.Clips.SequenceEqual(original.Clips), "배속 검사 후 원래 프로젝트가 복구되지 않았습니다.");
        await InvokeTask(window, "SeekProgramAsync", original.Playhead);
        await InvokeTask(window, "SaveProjectAsync");
        Check(!window.AppWindow.IsVisible, "배속 검사 중 제품 창이 표시됐습니다.");
        Record("클립 배속 실제 입력·단일 이력·빈 간격·재생 길이·재생 선 분할·취소", new { speed = .5, gapSeconds = gap.TotalSeconds });
    }

    // 숨김 검사에서 배속 입력 대상과 단일 선택 상태를 지정합니다.
    private static void SetClipSpeedCheckField(VideoEditorWindow window, string name, object? value) =>
        typeof(VideoEditorWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
}
