using System.Diagnostics;
using System.Reflection;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using Windows.Foundation;
using Windows.Media.Playback;

internal sealed partial class VideoSmokeApplication
{
    // 숨김 창의 네 단계 버퍼와 캐시 표시·원본 탭을 검사하고 편집·보기·시각 상태를 복원합니다.
    private static async Task VideoPreviewQualityChecksAsync(VideoEditorWindow window)
    {
        Program.Stage = "미리보기 네 단계 실제 버퍼";
        var editor = Editor(window);
        var before = editor.Project;
        var divisor = Get<int>(window, "_previewQualityDivisor");
        var wasSource = Get<bool>(window, "_showingSource");
        var sourceId = Get<Guid?>(window, "_sourceAsset");
        var position = Get<TimeSpan>(window, "_pendingSeek");
        var sourcePosition = Get<TimeSpan>(window, "_sourcePosition");
        var selected = Get<HashSet<Guid>>(window, "_selectedPlacementIds").ToArray();
        var primaryField = typeof(VideoEditorWindow).GetField("_selectedClip", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var primary = primaryField.GetValue(window);
        var editorField = typeof(VideoEditorWindow).GetField("_editor", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Player(window).Pause();
        try
        {
            if (wasSource) await InvokeTask(window, "RebuildProgramAsync");
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            await SeekAsync(window, TimeSpan.FromSeconds(.75));
            var stable = editor.Project;
            var stablePosition = editor.Project.Playhead;
            var anchor = (Point)Invoke(window, "WorldToScreen", -37d, 82d)!;
            foreach (var quality in new[] { 1, 2, 4, 8 })
            {
                var watch = Stopwatch.StartNew();
                await InvokeTask(window, "ChangePreviewQualityAsync", quality);
                await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
                var changeMs = watch.Elapsed.TotalMilliseconds;
                Check(Get<int>(window, "_previewQualityDivisor") == quality, "요청한 미리보기 품질이 적용되지 않았습니다.");
                var expected = VideoPreviewQuality.GetDimensions(stable.CanvasBounds.Width, stable.CanvasBounds.Height, quality);
                await VerifyPreviewBufferAsync(window, expected.Width, expected.Height, stablePosition, quality, changeMs, "편집본");
                await VerifyLiveCacheIndicatorAsync(window, false, quality);
                Check(editor.Project.Placements.SequenceEqual(stable.Placements) && editor.Project.Clips.SequenceEqual(stable.Clips) &&
                    editor.Project.Settings == stable.Settings && editor.Project.CompositionView == stable.CompositionView,
                    "미리보기 품질 변경이 편집 좌표·크기·보기 배율을 변경했습니다.");
                Check((Point)Invoke(window, "WorldToScreen", -37d, 82d)! == anchor, "품질 변경 후 동일 세계 좌표의 화면 위치가 달라졌습니다.");
                Check(Math.Abs((Get<TimeSpan>(window, "_pendingSeek") - stablePosition).TotalSeconds) < .06 &&
                    Math.Abs((editor.Project.Playhead - stablePosition).TotalSeconds) < .06, "품질 변경이 정지 재생 시각을 보존하지 못했습니다.");
            }

            await VerifyRapidPreviewQualityChangesAsync(window);

            var assetId = before.Clips[0].AssetId;
            var asset = (VideoAsset)Invoke(window, "FindAsset", assetId)!;
            await InvokeTask(window, "ShowSourceAsync", assetId);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            var sourceTime = TimeSpan.FromSeconds(.5);
            SetClipSpeedCheckField(window, "_pendingSeek", sourceTime);
            await InvokeTask(window, "RequestStillFrameAsync", sourceTime, CancellationToken.None);
            foreach (var quality in new[] { 1, 2, 4, 8 })
            {
                var watch = Stopwatch.StartNew();
                await InvokeTask(window, "ChangePreviewQualityAsync", quality);
                await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
                var frames = Get<object>(window, "_frameSource");
                var sourceProject = Get<VideoTimelineProject>(frames, "_project");
                var expected = VideoPreviewQuality.GetDimensions(sourceProject.CanvasBounds.Width, sourceProject.CanvasBounds.Height, quality);
                await VerifyPreviewBufferAsync(window, expected.Width, expected.Height, sourceTime, quality, watch.Elapsed.TotalMilliseconds, "원본");
                await VerifyLiveCacheIndicatorAsync(window, true, quality);
                Check(Get<bool>(window, "_showingSource") && sourceProject.Settings.PlaybackSpeed == 1 &&
                    sourceProject.Clips.Single().PlaybackSpeed == 1 && Player(window).PlaybackSession.PlaybackRate == 1,
                    "원본 품질 변경에 편집 배속이 적용됐습니다.");
                Check(Math.Abs(Player(window).PlaybackSession.NaturalDuration.TotalSeconds - asset.Duration.TotalSeconds) < .06 &&
                    Math.Abs((Get<TimeSpan>(window, "_pendingSeek") - sourceTime).TotalSeconds) < .06,
                    "원본 품질 변경이 원본 길이나 재생 시각을 바꿨습니다.");
                Check(Get<IReadOnlyDictionary<Guid, string>>(frames, "_paths")[assetId] == asset.VideoPath,
                    "원본 미리보기가 직접 원본 경로를 사용하지 않습니다.");
            }
            await InvokeTask(window, "RebuildProgramAsync");
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);

            // 작은 표본을 4K 캔버스에 배치하여 상한 없는 실제 1/1 버퍼 경로를 확인합니다.
            var originalClip = before.Clips[0];
            var clip = originalClip with { Start = TimeSpan.Zero, SourceIn = TimeSpan.Zero, SourceOut = asset.Duration, PlaybackSpeed = 1 };
            var placement = new VideoPlacement(clip.PlacementId, 0, 0, 3840, 2160);
            var project4K = new VideoTimelineProject(before.ProjectId, before.SchemaVersion, before.Settings with { PlaybackSpeed = 1 },
                [clip], TimeSpan.FromSeconds(.5), before.PixelsPerSecond,
                [before.Tracks.First(t => t.Id == clip.TrackId)], [placement], before.CompositionView);
            editorField.SetValue(window, new VideoTimelineEditor(project4K));
            if (Get<int>(window, "_previewQualityDivisor") == 1) await InvokeTask(window, "RebuildProgramAsync");
            else await InvokeTask(window, "ChangePreviewQualityAsync", 1);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            await VerifyPreviewBufferAsync(window, 3840, 2160, TimeSpan.FromSeconds(.5), 1, 0, "4K 합성 캔버스");
            Record("4K 버퍼 검증 범위", new { width = 3840, height = 2160, sourceWidth = asset.Width, sourceHeight = asset.Height,
                limitation = "작은 원본 표본의 확대 배치이므로 4K 원본 세부 묘사 품질은 이 검사로 입증하지 않습니다." });
            await VerifyPreviewQualityRejectionAsync(window, project4K, editorField);
            Check(!window.AppWindow.IsVisible, "미리보기 품질 검사 창이 표시됐습니다.");
        }
        finally
        {
            Player(window).Pause();
            editorField.SetValue(window, editor);
            editor.SetViewState(before.Playhead, before.PixelsPerSecond);
            await InvokeTask(window, "ChangePreviewQualityAsync", divisor);
            editor.SetViewState(before.Playhead, before.PixelsPerSecond);
            typeof(VideoEditorWindow).GetField("_sourceAsset", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, sourceId);
            if (wasSource && sourceId is { } id) await InvokeTask(window, "ShowSourceAsync", id);
            else await InvokeTask(window, "RebuildProgramAsync");
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            SetClipSpeedCheckField(window, "_pendingSeek", position);
            await InvokeTask(window, "RequestStillFrameAsync", position, CancellationToken.None);
            typeof(VideoEditorWindow).GetField("_sourcePosition", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, sourcePosition);
            var ids = Get<HashSet<Guid>>(window, "_selectedPlacementIds");
            ids.Clear(); ids.UnionWith(selected); primaryField.SetValue(window, primary);
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "SaveProjectAsync");
        }
    }

    // 재생 중 네 요청을 기다리지 않고 발행하여 최신 화질과 재생 의도가 유지되는지 확인합니다.
    private static async Task VerifyRapidPreviewQualityChangesAsync(VideoEditorWindow window)
    {
        Program.Stage = "재생 중 빠른 연속 화질 변경";
        var editor = Editor(window);
        var before = editor.Project;
        await SeekAsync(window, TimeSpan.FromSeconds(.4));
        Invoke(window, "StartPreparedPlayback");
        await UntilAsync(() => Player(window).PlaybackSession.PlaybackState == MediaPlaybackState.Playing, window);
        var startPosition = Player(window).PlaybackSession.Position;
        var watch = Stopwatch.StartNew();
        var requests = new[] { 1, 2, 4, 8 }.Select(quality => (Task)Invoke(window, "ChangePreviewQualityAsync", quality)!).ToArray();
        await Task.WhenAll(requests).WaitAsync(Timeout);
        await UntilAsync(() => Get<bool>(window, "_previewReady") &&
            Player(window).PlaybackSession.PlaybackState == MediaPlaybackState.Playing, window);
        var resumed = Player(window).PlaybackSession.Position;
        Player(window).Pause();
        Check(Get<int>(window, "_previewQualityDivisor") == 8, "연속 화질 변경의 마지막 1/8 요청이 적용되지 않았습니다.");
        Check(resumed >= startPosition - TimeSpan.FromMilliseconds(60), "연속 품질 변경이 재생 시각을 이전 위치로 되돌렸습니다.");
        Check(editor.Project.Clips.SequenceEqual(before.Clips) && editor.Project.Placements.SequenceEqual(before.Placements) &&
            editor.Project.Tracks.SequenceEqual(before.Tracks) && editor.Project.Settings == before.Settings &&
            editor.Project.CompositionView == before.CompositionView && editor.Project.PixelsPerSecond == before.PixelsPerSecond,
            "연속 화질 변경이 프로젝트 내용이나 보기 상태를 변경했습니다.");
        var paths = Get<IReadOnlyDictionary<Guid, string>>(Get<object>(window, "_frameSource"), "_paths");
        foreach (var id in before.Clips.Select(c => c.AssetId).Distinct())
        {
            var asset = (VideoAsset)Invoke(window, "FindAsset", id)!;
            Check(paths.TryGetValue(id, out var path) && path == asset.VideoPath, "연속 화질 변경 후 프록시 경로가 사용됐습니다.");
        }
        var dimensions = VideoPreviewQuality.GetDimensions(before.CanvasBounds.Width, before.CanvasBounds.Height, 8);
        await VerifyPreviewBufferAsync(window, dimensions.Width, dimensions.Height, resumed, 8, watch.Elapsed.TotalMilliseconds, "연속 변경 마지막 편집본");
        Record("재생 중 연속 화질 요청 보존", new { requests = new[] { 1, 2, 4, 8 }, finalDivisor = 8,
            playingRestored = true, startSeconds = startPosition.TotalSeconds, resumedSeconds = resumed.TotalSeconds,
            directOriginalPaths = paths.Count });
    }

    // 한도 초과 화질은 디코더 교체 전에 거부되어 기존 화질·버퍼·프로젝트를 유지하는지 확인합니다.
    private static async Task VerifyPreviewQualityRejectionAsync(VideoEditorWindow window, VideoTimelineProject project4K, FieldInfo editorField)
    {
        Program.Stage = "미리보기 버퍼 한도 초과 거부";
        await InvokeTask(window, "ChangePreviewQualityAsync", 8);
        await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
        var originalEditor = Editor(window);
        var oversized = new VideoTimelineProject(project4K.ProjectId, project4K.SchemaVersion, project4K.Settings,
            project4K.Clips, project4K.Playhead, project4K.PixelsPerSecond, project4K.Tracks,
            [project4K.Placements[0] with { Width = 32768, Height = 32768 }], project4K.CompositionView);
        var rejectedEditor = new VideoTimelineEditor(oversized);
        var frames = Get<object>(window, "_frameSource");
        var version = Get<int>(window, "_previewVersion");
        editorField.SetValue(window, rejectedEditor);
        var rejected = false;
        try
        {
            try { await InvokeTask(window, "ChangePreviewQualityAsync", 1); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected, "메모리 한도를 넘는 1/1 화질이 거부되지 않았습니다.");
            Check(Get<int>(window, "_previewQualityDivisor") == 8 && Get<int>(window, "_previewVersion") == version &&
                ReferenceEquals(Get<object>(window, "_frameSource"), frames) && Get<bool>(window, "_previewReady"),
                "한도 초과 요청이 기존 화질이나 정상 프레임 공급기를 변경했습니다.");
            Check(ReferenceEquals(rejectedEditor.Project, oversized) && !rejectedEditor.CanUndo && !rejectedEditor.CanRedo,
                "거부된 화질 요청이 프로젝트 또는 편집 이력을 변경했습니다.");
            Record("한도 초과 사전 검증 보존", new { requestedDivisor = 1, retainedDivisor = 8,
                requestedWidth = 32768, requestedHeight = 32768, decoderUnchanged = true,
                scope = "할당 전 검증 경로이며 큰 프레임을 실제로 할당하지 않습니다." });
        }
        finally { editorField.SetValue(window, originalEditor); }
    }

    // 실제 디코더의 출력 크기와 BGRA 바이트 수를 검사하고 프레임 요청 소요 시간을 기록합니다.
    private static async Task VerifyPreviewBufferAsync(VideoEditorWindow window, int width, int height, TimeSpan position,
        int divisor, double changeMilliseconds, string mode)
    {
        var frames = Get<object>(window, "_frameSource");
        Check(Get<int>(frames, "_width") == width && Get<int>(frames, "_height") == height,
            "실제 프레임 공급기의 너비·높이가 품질 선택과 다릅니다.");
        var watch = Stopwatch.StartNew();
        using var cancellation = new CancellationTokenSource(Timeout);
        var method = frames.GetType().GetMethod("RenderFrameAsync", BindingFlags.Public | BindingFlags.Instance)!;
        var bytes = await ((Task<byte[]>)method.Invoke(frames, [position, cancellation.Token])!).WaitAsync(Timeout);
        Check(bytes.Length == checked(width * height * 4), "실제 BGRA 프레임의 바이트 길이가 해상도와 다릅니다.");
        var center = ((height / 2) * width + width / 2) * 4;
        Record("미리보기 실제 버퍼", new { mode, divisor, width, height, bytes = bytes.Length,
            changeMilliseconds, frameMilliseconds = watch.Elapsed.TotalMilliseconds,
            centerBgra = new[] { bytes[center], bytes[center + 1], bytes[center + 2], bytes[center + 3] } });
    }
}
