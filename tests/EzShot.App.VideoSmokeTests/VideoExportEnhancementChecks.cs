using System.Diagnostics;
using System.Reflection;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

internal sealed partial class VideoSmokeApplication
{
    // 실제 숨김 창에서 선택 조각의 목표 길이·자동 맞춤과 빈 캐시·완성 캐시 출력을 검사합니다.
    private static async Task ExportEnhancementsAsync(VideoAsset[] assets)
    {
        var window = await OpenAsync();
        try
        {
            await RequestAsync(window, "insert", assets[1].Id, TimeSpan.Zero, 1);
            var editor = Editor(window);
            var clip = editor.Project.Clips.Single();
            Invoke(window, "ClearPlacementSelection");
            SetClipSpeedCheckField(window, "_selectedClip", clip.Id);
            Invoke(window, "SyncPlacementSelection", true);
            Invoke(window, "RefreshEditor");
            var input = Get<NumberBox>(window, "ClipDurationInput");
            Check(input.IsEnabled, "목표 길이 입력이 비활성입니다.");
            var revision = Get<long>(window, "_revision");
            input.Value = 2; input.Text = "2";
            SetClipSpeedCheckField(window, "_clipDurationTarget", new[] { clip.Id });
            await InvokeTask(window, "ApplyClipDurationAsync");
            Check(Math.Abs(editor.Duration.TotalSeconds - 2) < .00001 && editor.Project.Clips[0].PlaybackSpeed == 2.5,
                "목표 길이에서 배속이 정확하게 계산되지 않았습니다.");
            Check(Get<long>(window, "_revision") == revision + 1, "목표 길이 확정이 이력을 중복 생성했습니다.");
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            Record("목표 길이 실제 입력", new { seconds = editor.Duration.TotalSeconds, speed = editor.Project.Clips[0].PlaybackSpeed });

            Program.Stage = "창 크기 변경 후 자동 화면 맞춤";
            editor.SetCompositionView(new(4, 30, 40));
            await ResizePanelWindowAsync(window, new SizeInt32(950, 700));
            var viewport = Get<FrameworkElement>(window, "CompositionViewport");
            await UntilAsync(() => Math.Abs(editor.Project.CompositionView.Zoom - Math.Clamp(Math.Min(
                (viewport.ActualWidth - 48) / editor.Project.CanvasBounds.Width,
                (viewport.ActualHeight - 48) / editor.Project.CanvasBounds.Height), .01, 8)) < .00001, window);
            var fitted = editor.Project.CompositionView;
            Invoke(window, "RefreshEditor");
            await Task.Delay(200);
            Check(editor.Project.CompositionView == fitted, "일반 갱신이 보기 상태를 변경했습니다.");
            Record("실제 크기 변경 화면 맞춤", new { fitted, viewport.ActualWidth, viewport.ActualHeight });

            Program.Stage = "미리보기 프록시 실제 출력";
            await InvokeTask(window, "ChangePreviewSettingsAsync", 2, 10);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            Player(window).Pause();
            var coordinator = Get<object>(window, "_frameCoordinator");
            using var pause = (IDisposable)CallExportCheck(coordinator, "AcquireInteractionPause")!;
            await (Task)CallExportCheck(coordinator, "WaitForInteractionPauseAsync", CancellationToken.None)!;
            var plan = (VideoPreviewRenderPlan)coordinator.GetType().GetProperty("Plan")!.GetValue(coordinator)!;
            var cache = Get<object>(window, "_previewFrameCache");
            CallExportCheck(cache, "Clear");
            CallExportCheck(cache, "ApplyPlan", plan);
            var folder = Path.GetDirectoryName(Program.Report)!;
            var options = new VideoTimelineExportOptions { Scale = .5, FrameRate = 10, VideoBitrate = 2_000_000 };
            for (var pass = 0; pass < 2; pass++)
            {
                var file = Path.Combine(folder, pass == 0 ? "proxy-cold.mp4" : "proxy-warm.mp4");
                var timer = Stopwatch.StartNew();
                await ((Task)Invoke(window, "ExportProxySnapshotAsync", file, options, 2, 10)!).WaitAsync(TimeSpan.FromMinutes(2));
                var status = Get<TextBlock>(window, "StatusText").Text;
                Check(File.Exists(file) && status.StartsWith("내보내기 완료"), "프록시 출력 실패: " + status);
                if (pass == 1) Check(status.Contains("20프레임 재사용 · 0프레임 추가 렌더"), "완성 캐시가 재렌더됐습니다: " + status);
                Record(pass == 0 ? "누락 프레임 출력" : "완성 캐시 출력", new { elapsedMs = timer.Elapsed.TotalMilliseconds, status, file, plan.Profile, plan.TotalFrames });
            }

            Program.Stage = "소수 FPS 일반 출력";
            var fractional = Path.Combine(folder, "fractional-fps.mp4");
            await ((Task)Invoke(window, "ExportSnapshotAsync", fractional, options with { FrameRate = 2997, FrameRateDenominator = 100 })!).WaitAsync(TimeSpan.FromMinutes(2));
            Check(File.Exists(fractional) && Get<TextBlock>(window, "StatusText").Text.StartsWith("내보내기 완료"), "소수 FPS 출력 실패");
            Record("소수 FPS 출력", new { fractional, fps = 29.97 });
            Program.Stage = "프록시 취소와 공급 실패 정리";
            var media = Get<VideoTimelineMediaService>(window, "_media");
            var protectedOutput = Path.Combine(folder, "cancelled-output.mp4");
            await File.WriteAllTextAsync(protectedOutput, "기존 출력 보존");
            using (var cancel = new CancellationTokenSource())
            {
                try
                {
                    await media.ExportPreviewAsync(editor.Project, assets.ToDictionary(a => a.Id), protectedOutput, options,
                        plan.Profile, plan.TotalFrames, async (_, _, token) =>
                        { cancel.Cancel(); await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token); }, cancellationToken: cancel.Token);
                    throw new InvalidOperationException("취소된 출력이 성공했습니다.");
                }
                catch (OperationCanceledException) { }
            }
            try
            {
                await media.ExportPreviewAsync(editor.Project, assets.ToDictionary(a => a.Id), protectedOutput, options,
                    plan.Profile, plan.TotalFrames, (_, _, _) => throw new IOException("검사 공급 실패"));
                throw new InvalidOperationException("공급 실패 출력이 성공했습니다.");
            }
            catch (IOException) { }
            Check(await File.ReadAllTextAsync(protectedOutput) == "기존 출력 보존", "실패한 출력이 기존 파일을 덮어썼습니다.");
            Check(!Directory.EnumerateDirectories(folder, ".ezshot-export-*").Any(), "취소된 프록시의 임시 폴더가 남았습니다.");
            Record("취소·입력 실패 원본 출력 보존과 임시 폴더 정리", new { passed = true });
            await ResizePanelWindowAsync(window, new SizeInt32(1600, 1300));
            await Task.Delay(200);
            await CaptureLayoutAsync(window);
            Check(!window.AppWindow.IsVisible, "검사 창이 표시됐습니다.");
            CheckFocus();
        }
        finally { await CloseAsync(window); }
    }

    // 캐시의 공개 수명 API를 검사 프로세스에서만 반사 호출합니다.
    private static object? CallExportCheck(object target, string name, params object?[] args) =>
        target.GetType().GetMethod(name, BindingFlags.Public | BindingFlags.Instance)!.Invoke(target, args);
}
