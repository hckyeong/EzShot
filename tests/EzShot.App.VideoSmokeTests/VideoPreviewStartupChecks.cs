using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

internal sealed partial class VideoSmokeApplication
{
    // 새 기능만 별도 숨김 보관소에서 실행하고 종료 시 모든 예약 반환까지 검증합니다.
    private static async Task CpuPreviewAsync(VideoAsset[] assets)
    {
        var window = await OpenAsync();
        try
        {
            await RequestAsync(window, "insert", assets[0].Id, TimeSpan.Zero, 1);
            await CheckTimelineMultiSelectionAsync(window, assets[2]);
            await VideoPreviewStartupChecksAsync(window);
        }
        finally { await CloseAsync(window); await VideoMemoryBudgetClosedChecksAsync(window); }
    }

    // 끝 시각에서 준비한 네이티브 소스가 열리고 처음부터 다시 재생되는지 짧게 검사합니다.
    private static async Task CpuPreviewEndAsync(VideoAsset[] assets)
    {
        var window = await OpenAsync();
        try
        {
            await RequestAsync(window, "insert", assets[0].Id, TimeSpan.Zero, 1);
            await CheckEndOfTimelineStartupAsync(window);
        }
        finally { await CloseAsync(window); await VideoMemoryBudgetClosedChecksAsync(window); }
    }

    // 끝 시각 최초 개방 실패와 재시작 실패를 서로 다른 제한 시간과 단계로 기록합니다.
    private static async Task CheckEndOfTimelineStartupAsync(VideoEditorWindow window)
    {
        var editor = Editor(window);
        var position = editor.Project.Playhead;
        try
        {
            Program.Stage = "끝 시각 최초 네이티브 소스 개방";
            Player(window).Pause();
            editor.SetViewState(editor.Duration, editor.Project.PixelsPerSecond);
            SetClipSpeedCheckField(window, "_preparedAudioKey", null);
            await InvokeTask(window, "RebuildProgramAsync");
            var watch = Stopwatch.StartNew();
            while (!Get<bool>(window, "_previewReady"))
            {
                CheckFocus();
                if (watch.Elapsed > TimeSpan.FromSeconds(15))
                    throw new TimeoutException($"끝 시각 최초 소스 개방 15초 초과: 비트맵={Get<long>(window, "_stillPresentedFrame")}, 대기위치={Get<TimeSpan>(window, "_pendingSeek")}, 길이={editor.Duration}, 오류={Get<string?>(window, "_previewBuildError")}");
                await Task.Delay(25);
            }
            Record("끝 시각 최초 소스 개방", new { ready = true, duration = editor.Duration, milliseconds = watch.Elapsed.TotalMilliseconds });
            Program.Stage = "끝 시각 재생 버튼의 처음부터 재시작";
            Invoke(window, "Play_Click", window, new RoutedEventArgs());
            watch.Restart();
            while (!(Player(window).PlaybackSession.Position > TimeSpan.FromMilliseconds(25) && Player(window).PlaybackSession.Position < editor.Duration / 2))
            {
                CheckFocus();
                if (watch.Elapsed > TimeSpan.FromSeconds(10))
                    throw new TimeoutException($"끝 시각 재시작 10초 초과: 재생상태={Player(window).PlaybackSession.PlaybackState}, 위치={Player(window).PlaybackSession.Position}");
                await Task.Delay(25);
            }
            Record("끝 시각 재생 버튼 처음부터 재시작", new { position = Player(window).PlaybackSession.Position, passed = true });
        }
        finally
        {
            Player(window).Pause();
            editor.SetViewState(position, editor.Project.PixelsPerSecond);
            SetClipSpeedCheckField(window, "_preparedAudioKey", null);
            await InvokeTask(window, "RebuildProgramAsync");
        }
    }

    // 숨김 창의 첫 정지 프레임·최신 탐색·픽셀 재사용과 준비된 요청 열 번의 완료 시간을 검증합니다.
    private static async Task VideoPreviewStartupChecksAsync(VideoEditorWindow window)
    {
        Program.Stage = "CPU 정지 프레임 최초 표시·최신 탐색·재사용";
        var original = Editor(window);
        var originalProject = original.Project;
        var originalClip = Get<Guid?>(window, "_selectedClip");
        var originalEffects = Get<Guid?>(window, "_selectedEffectId");
        var originalPlacements = Get<HashSet<Guid>>(window, "_selectedPlacementIds").ToArray();
        var originalQuality = Get<int>(window, "_previewQualityDivisor");
        var editor = new VideoTimelineEditor(originalProject);
        var revision = Get<long>(window, "_revision");
        SetClipSpeedCheckField(window, "_editor", editor);
        Player(window).Pause();
        try
        {
            // 기존 소리 준비 키를 비워 실제 공급기 재생성 경로를 한 번 측정합니다.
            SetClipSpeedCheckField(window, "_preparedAudioKey", null);
            var firstWatch = Stopwatch.StartNew();
            var preparing = InvokeTask(window, "RebuildProgramAsync");
            await UntilAsync(() => Get<int>(window, "_stillPresentedPreviewVersion") == Get<int>(window, "_previewVersion"), window);
            var firstMilliseconds = firstWatch.Elapsed.TotalMilliseconds;
            var observedBeforeMediaReady = !Get<bool>(window, "_previewReady");
            Check(Get<Image>(window, "StillPreviewImage").Source is WriteableBitmap && Get<Image>(window, "StillPreviewImage").Visibility == Visibility.Visible,
                "최초 정지 프레임이 비트맵 화면에 표시되지 않았습니다.");
            await preparing;
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            Record("공급기 최초 프레임 한 번 실측", new { firstMilliseconds, observedBeforeMediaReady,
                scope = "기존 디스크·RAM 캐시를 삭제하지 않은 공급기 재생성 검사이며 이전 버전과 성능을 비교하지 않습니다." });

            // 재생 소스를 분리한 상태에서도 CPU 현재 프레임만으로 정지 화면을 표시해야 합니다.
            SetClipSpeedCheckField(window, "_previewReady", false);
            Player(window).Source = null;
            try
            {
                await InvokeTask(window, "RequestStillFrameAsync", editor.Project.Playhead, CancellationToken.None);
                Check(Player(window).Source is null && Get<Image>(window, "StillPreviewImage").Source is WriteableBitmap &&
                    Get<int>(window, "_stillPresentedPreviewVersion") == Get<int>(window, "_previewVersion"),
                    "오디오·재생 소스 준비 전 현재 프레임을 표시하지 못했습니다.");
                var pendingPosition = editor.Duration / 5;
                SetClipSpeedCheckField(window, "_resumePreviewVersion", Get<int>(window, "_previewVersion"));
                SetClipSpeedCheckField(window, "_playRequested", true);
                await InvokeTask(window, "SeekProgramAsync", pendingPosition);
                Check(Get<int>(window, "_resumePreviewVersion") == -1 && !Get<bool>(window, "_playRequested") &&
                    Get<TimeSpan>(window, "_pendingSeek") == pendingPosition && editor.Project.Playhead == pendingPosition,
                    "준비 중 탐색이 예약 재생을 취소하거나 최신 대기 위치를 유지하지 못했습니다.");
            }
            finally
            {
                // 분리한 네이티브 소스는 닫혔으므로 제품의 정상 경로로 새 소스를 준비합니다.
                SetClipSpeedCheckField(window, "_preparedAudioKey", null);
                await InvokeTask(window, "RebuildProgramAsync");
            }
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);

            await CheckSourcePendingSeekAsync(window);
            var duration = editor.Duration;
            var positions = Enumerable.Range(0, 199).Select(index => TimeSpan.FromTicks(
                duration.Ticks * ((index * 37) % 997) / 1000)).Append(duration / 3).ToArray();
            var seeks = positions.Select(position => InvokeTask(window, "SeekProgramAsync", position)).ToArray();
            await Task.WhenAll(seeks);
            var coordinator = Get<object>(window, "_frameCoordinator");
            var plan = Get<VideoPreviewRenderPlan>(coordinator, "_plan");
            var expectedFrame = Math.Clamp(plan.FrameIndex(positions[^1]), 0, plan.TotalFrames - 1);
            Check(Get<long>(window, "_stillPresentedFrame") == expectedFrame && editor.Project.Playhead == positions[^1],
                "연속 탐색의 늦은 응답이 최신 시각의 정지 화면을 덮었습니다.");
            var pixels = StillPixelHash(window);
            var cache = Get<object>(window, "_previewFrameCache");
            var hitsBefore = PreviewCacheHits(cache);
            var milliseconds = new List<double>();
            for (var iteration = 0; iteration < 10; iteration++)
            {
                var watch = Stopwatch.StartNew();
                await InvokeTask(window, "RequestStillFrameAsync", positions[^1], CancellationToken.None);
                milliseconds.Add(watch.Elapsed.TotalMilliseconds);
                Check(Get<long>(window, "_stillPresentedFrame") == expectedFrame && StillPixelHash(window) == pixels,
                    "준비된 현재 프레임 요청의 결과 픽셀이 달라졌습니다.");
            }
            Check(PreviewCacheHits(cache) >= hitsBefore + 10, "준비된 현재 프레임 열 번을 캐시에서 재사용하지 못했습니다.");
            var sorted = milliseconds.Order().ToArray();
            Record("현재 프레임 열 번 요청 완료 시간", new { samples = milliseconds, medianMilliseconds = (sorted[4] + sorted[5]) / 2,
                p95Milliseconds = sorted[(int)Math.Ceiling(sorted.Length * .95) - 1], pixelsUnchanged = true,
                scope = "현재 프레임 요청 호출부터 비트맵 쓰기·Invalidate 완료까지 측정하며 모니터 표시 지연은 포함하지 않습니다." });

            var assets = editor.Project.Clips.Select(c => c.AssetId).Distinct().ToDictionary(id => id, id => (VideoAsset)Invoke(window, "FindAsset", id)!);
            var audioKey = VideoTimelineMediaService.GetPlaybackAudioKey(editor.Project, assets);
            var initialDuration = editor.Duration;
            var view = editor.Project.CompositionView;
            editor.SetCompositionView(view with { OffsetX = view.OffsetX + 12 });
            await InvokeTask(window, "RebuildProgramAsync");
            Check(ReferenceEquals(coordinator, Get<object>(window, "_frameCoordinator")) && StillPixelHash(window) == pixels,
                "보기 이동이 같은 픽셀의 프레임 공급기를 재생성했습니다.");
            var clip = editor.Project.Clips.First(c => VideoTimelineLayout.GetClipDuration(editor.Project, c) > TimeSpan.FromSeconds(.2));
            var cutTime = VideoTimelineLayout.GetClipStart(editor.Project, clip) + VideoTimelineLayout.GetClipDuration(editor.Project, clip) / 2;
            Check(editor.Split(cutTime, clip.Id, true), "단순 컷 재사용 검사용 분할을 만들지 못했습니다.");
            Check(VideoTimelineMediaService.GetPlaybackAudioKey(editor.Project, assets) == audioKey && editor.Duration == initialDuration,
                "단순 컷이 소리 준비 키 또는 전체 길이를 변경했습니다.");
            await InvokeTask(window, "RebuildProgramAsync");
            Check(ReferenceEquals(coordinator, Get<object>(window, "_frameCoordinator")) && StillPixelHash(window) == pixels,
                "단순 컷이 같은 픽셀·소리의 공급기를 재생성했습니다.");
            var beforeMute = Get<VideoPreviewRenderPlan>(coordinator, "_plan");
            var track = editor.Project.Tracks[0];
            editor.SetTrackMuted(track.Id, !track.IsMuted);
            await InvokeTask(window, "RebuildProgramAsync");
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            Check(beforeMute.HasSamePixels(Get<VideoPreviewRenderPlan>(Get<object>(window, "_frameCoordinator"), "_plan")) && StillPixelHash(window) == pixels,
                "음소거 변경이 정지 화면의 픽셀을 바꿨습니다.");
            Check(Get<string>(window, "_preparedAudioKey") == VideoTimelineMediaService.GetPlaybackAudioKey(editor.Project, assets),
                "음소거 변경 후 준비한 소리 키가 현재 편집본과 다릅니다.");

            var quality = Get<int>(window, "_previewQualityDivisor");
            await InvokeTask(window, "ChangePreviewQualityAsync", quality == 8 ? 4 : 8);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            var hitsBeforeReturn = PreviewCacheHits(cache);
            await InvokeTask(window, "ChangePreviewQualityAsync", quality);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            Check(PreviewCacheHits(cache) > hitsBeforeReturn && StillPixelHash(window) == pixels,
                "원래 품질로 돌아올 때 같은 프로필의 캐시 프레임을 재사용하지 못했습니다.");
            Check(!window.AppWindow.IsVisible, "정지 프레임 검사 중 편집창이 전경에 표시됐습니다.");
            Record("재생 소스 없는 정지 화면·최신 탐색·보기·컷·음소거·품질 복귀", new { verified = true, latestFrame = expectedFrame, rapidSeeks = positions.Length });
        }
        finally
        {
            SetClipSpeedCheckField(window, "_editor", original);
            SetClipSpeedCheckField(window, "_selectedClip", originalClip);
            SetClipSpeedCheckField(window, "_selectedEffectId", originalEffects);
            var placements = Get<HashSet<Guid>>(window, "_selectedPlacementIds");
            placements.Clear(); placements.UnionWith(originalPlacements);
            SetClipSpeedCheckField(window, "_revision", revision);
            if (Get<int>(window, "_previewQualityDivisor") != originalQuality)
                await InvokeTask(window, "ChangePreviewQualityAsync", originalQuality);
            await InvokeTask(window, "RebuildProgramAsync");
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            Invoke(window, "RefreshEditor");
        }
    }

    // 원본 준비 중 프레임 이동은 대기 시각을 누적하고 다시 준비해도 최신 위치를 보존합니다.
    private static async Task CheckSourcePendingSeekAsync(VideoEditorWindow window)
    {
        var originalSource = Get<Guid?>(window, "_sourceAsset");
        var originalPosition = Get<TimeSpan>(window, "_sourcePosition");
        var asset = (VideoAsset)Invoke(window, "FindAsset", Editor(window).Project.Clips[0].AssetId)!;
        try
        {
            await InvokeTask(window, "ShowSourceAsync", asset.Id);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            SetClipSpeedCheckField(window, "_previewReady", false);
            Player(window).Source = null;
            var initial = asset.Duration / 3;
            SetClipSpeedCheckField(window, "_pendingSeek", initial);
            SetClipSpeedCheckField(window, "_resumePreviewVersion", Get<int>(window, "_previewVersion"));
            SetClipSpeedCheckField(window, "_playRequested", true);
            await InvokeTask(window, "StepFrameAsync", 1);
            await InvokeTask(window, "StepFrameAsync", 1);
            var expected = initial + TimeSpan.FromSeconds((double)asset.FrameRateDenominator / asset.FrameRateNumerator) * 2;
            Check(Get<TimeSpan>(window, "_pendingSeek") == expected && Get<int>(window, "_resumePreviewVersion") == -1 && !Get<bool>(window, "_playRequested"),
                "원본 준비 중 프레임 이동이 대기 시각 대신 재생기 0초를 사용하거나 예약 재생을 남겼습니다.");
            await InvokeTask(window, "ShowSourceAsync", asset.Id);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            var sourcePlan = Get<VideoPreviewRenderPlan>(Get<object>(window, "_frameCoordinator"), "_plan");
            Check(Get<TimeSpan>(window, "_pendingSeek") == expected && Get<long>(window, "_stillPresentedFrame") == sourcePlan.FrameIndex(expected),
                "원본을 다시 준비할 때 최신 탐색 위치를 잃었습니다.");
            Record("준비 중 편집본·원본 탐색과 예약 재생 취소", new { pendingPosition = expected, verified = true });
        }
        finally
        {
            await InvokeTask(window, "RebuildProgramAsync");
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            SetClipSpeedCheckField(window, "_sourceAsset", originalSource);
            SetClipSpeedCheckField(window, "_sourcePosition", originalPosition);
        }
    }

    // 표시 비트맵의 실제 픽셀 해시로 정지 프레임의 동일성을 확인합니다.
    private static string StillPixelHash(VideoEditorWindow window)
    {
        var bitmap = Get<WriteableBitmap>(window, "_stillBitmap");
        using var stream = bitmap.PixelBuffer.AsStream();
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // 창 수명 캐시의 적중 횟수를 공개 진단 속성에서 읽습니다.
    private static long PreviewCacheHits(object cache) => (long)cache.GetType().GetProperty("Hits")!.GetValue(cache)!;

    // 종료 후 표시 비트맵과 RAM 예약이 함께 해제됐는지 확인합니다.
    private static void CheckStillPreviewReleased(VideoEditorWindow window)
    {
        Check(Get<object?>(window, "_stillReservation") is null && Get<WriteableBitmap?>(window, "_stillBitmap") is null &&
            Get<Image>(window, "StillPreviewImage").Source is null, "닫힌 창의 표시 비트맵 또는 예산 예약이 남았습니다.");
    }
}
