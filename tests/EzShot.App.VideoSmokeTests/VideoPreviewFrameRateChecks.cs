using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Core;
using Windows.Media.Playback;

internal sealed partial class VideoSmokeApplication
{
    // 실제 숨김 재생기·FFmpeg 프로젝트·캐시가 같은 FPS를 사용하고 원래 편집 상태는 보존되는지 확인합니다.
    private static async Task VideoPreviewFrameRateChecksAsync(VideoEditorWindow window)
    {
        Program.Stage = "미리보기 FPS 설정";
        var editor = Editor(window);
        var before = editor.Project;
        var oldLimit = Get<int>(window, "_previewFrameRateLimit");
        var oldDivisor = Get<int>(window, "_previewQualityDivisor");
        var input = Get<ComboBox>(window, "PreviewFrameRateInput");
        Player(window).Pause();
        await SeekAsync(window, TimeSpan.FromSeconds(.5));
        try
        {
            Check(input.IsEditable && input.Items.Contains("원본") && input.Items.Contains("15"), "미리보기 FPS 선택과 직접 입력이 연결되지 않았습니다.");
            foreach (var limit in new[] { 10, 15, 24, 37, 60, 1, 120, 0 })
            {
                await InvokeTask(window, "ChangePreviewFrameRateAsync", limit);
                await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
                VerifyPreviewFrameRate(window, VideoPreviewFrameRate.CreateProject(before, limit).Settings);
                Check(editor.Project.Settings == before.Settings && editor.Project.Clips.SequenceEqual(before.Clips) &&
                    editor.Project.CompositionView == before.CompositionView, "미리보기 FPS가 내보내기 설정이나 편집을 변경했습니다.");
                Check(Math.Abs((Player(window).PlaybackSession.NaturalDuration - editor.Duration).TotalSeconds) < .06,
                    "미리보기 FPS가 영상 재생 길이를 변경했습니다.");
                await VerifyLiveCacheIndicatorAsync(window, false, Get<int>(window, "_previewQualityDivisor"));
                Record("실제 미리보기 FPS 연결", new { limit, outputNumerator = before.Settings.FrameRateNumerator, outputDenominator = before.Settings.FrameRateDenominator });
            }
            foreach (var invalid in new[] { "0", "121", "-1", "1.5", "문자", "" })
            {
                await InvokeTask(window, "ApplyPreviewFrameRateTextAsync", invalid);
                Check(Get<int>(window, "_previewFrameRateLimit") == 0, "잘못된 FPS 입력이 적용됐습니다.");
            }
            await InvokeTask(window, "ApplyPreviewFrameRateTextAsync", "17");
            Check(Get<int>(window, "_previewFrameRateLimit") == 17 && input.Text == "17", "임의 FPS 직접 입력이 적용되지 않았습니다.");
            VerifyPreviewFrameRate(window, VideoPreviewFrameRate.CreateProject(before, 17).Settings);

            var asset = (VideoAsset)Invoke(window, "FindAsset", before.Clips[0].AssetId)!;
            await InvokeTask(window, "ShowSourceAsync", asset.Id);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            await InvokeTask(window, "ChangePreviewFrameRateAsync", 10);
            var nativeProject = VideoTimelineProject.Create(new(FrameRateNumerator: asset.FrameRateNumerator, FrameRateDenominator: asset.FrameRateDenominator));
            VerifyPreviewFrameRate(window, VideoPreviewFrameRate.CreateProject(nativeProject, 10).Settings);
            Check(Get<bool>(window, "_showingSource"), "FPS 변경이 원본 탭을 다른 탭으로 바꿨습니다.");
            await InvokeTask(window, "RebuildProgramAsync");
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);

            Invoke(window, "Play_Click", null, new Microsoft.UI.Xaml.RoutedEventArgs());
            await UntilAsync(() => Player(window).PlaybackSession.PlaybackState == MediaPlaybackState.Playing, window);
            var first = InvokeTask(window, "ChangePreviewFrameRateAsync", 15);
            var quality = InvokeTask(window, "ChangePreviewQualityAsync", oldDivisor == 2 ? 4 : 2);
            var last = InvokeTask(window, "ChangePreviewFrameRateAsync", 24);
            await Task.WhenAll(first, quality, last).WaitAsync(Timeout);
            await UntilAsync(() => Get<bool>(window, "_previewReady") && Player(window).PlaybackSession.PlaybackState == MediaPlaybackState.Playing, window);
            Check(Get<int>(window, "_previewFrameRateLimit") == 24, "연속 변경에서 마지막 FPS가 보존되지 않았습니다.");
            VerifyPreviewFrameRate(window, VideoPreviewFrameRate.CreateProject(before, 24).Settings);
            Check(!window.AppWindow.IsVisible, "FPS 검사 창이 전경에 표시됐습니다.");
            Record("FPS 직접 입력·원본 탭·재생 중 화질 교차 변경", new { invalidInputs = 6, customLimit = 17, lastLimit = 24, playbackResumed = true });
        }
        finally
        {
            Player(window).Pause();
            await InvokeTask(window, "ChangePreviewSettingsAsync", oldDivisor, oldLimit);
            await SeekAsync(window, before.Playhead);
        }
    }

    // 재생기의 샘플 메타데이터와 디코더 설정 및 캐시 프로필을 동시에 대조합니다.
    private static void VerifyPreviewFrameRate(VideoEditorWindow window, VideoProjectSettings expected)
    {
        var playback = Get<object>(window, "_playbackSource");
        var descriptor = Get<VideoStreamDescriptor>(playback, "_video");
        var frames = Get<object>(window, "_frameSource");
        var preview = Get<VideoTimelineProject>(frames, "_project");
        var coordinator = Get<object>(window, "_frameCoordinator");
        var plan = (VideoPreviewRenderPlan)coordinator.GetType().GetProperty("Plan")!.GetValue(coordinator)!;
        Check(descriptor.EncodingProperties.FrameRate.Numerator == expected.FrameRateNumerator &&
            descriptor.EncodingProperties.FrameRate.Denominator == expected.FrameRateDenominator &&
            preview.Settings.FrameRateNumerator == expected.FrameRateNumerator && preview.Settings.FrameRateDenominator == expected.FrameRateDenominator &&
            plan.Profile.FrameRateNumerator == expected.FrameRateNumerator && plan.Profile.FrameRateDenominator == expected.FrameRateDenominator,
            "재생기·FFmpeg·캐시의 미리보기 FPS가 일치하지 않습니다.");
    }
}
