using System.Reflection;
using EzShot.App.Services;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using SkiaSharp;

internal sealed partial class VideoSmokeApplication
{
    // 실제 검사 원본으로 중복 디코딩 공유와 캐시 종료 뒤 마지막 임대의 수명을 확인합니다.
    private static async Task CheckVideoInteractionCacheAsync(VideoEditorWindow window, VideoTimelineProject fixture)
    {
        Program.Stage = "조작 원본 캐시 공유와 임대 수명";
        Check(fixture.Clips.Count > 0, "조작 캐시 검사를 위한 실제 원본이 없습니다.");
        var asset = (VideoAsset)Invoke(window, "FindAsset", fixture.Clips[0].AssetId)!;
        var library = Get<object>(window, "_library");
        using var libraryLease = (IDisposable)library.GetType().GetMethod("AcquireLease")!.Invoke(library, [asset.Id])!;
        var assembly = typeof(VideoEditorWindow).Assembly;
        var controllerType = assembly.GetType("EzShot.App.Services.VideoPreviewMemoryController", true)!;
        var budgetType = assembly.GetType("EzShot.App.Services.VideoPreviewMemoryBudget", true)!;
        var cacheType = assembly.GetType("EzShot.App.Services.VideoInteractionSourceCache", true)!;
        var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var managed = Activator.CreateInstance(budgetType, flags, null, [256L * 1024 * 1024, null], null)!;
        var native = Activator.CreateInstance(budgetType, flags, null, [256L * 1024 * 1024, managed], null)!;
        var audio = Activator.CreateInstance(budgetType, flags, null, [8L * 1024 * 1024, managed], null)!;
        var provider = Get<object>(Get<object>(window, "_previewMemoryController"), "_statusProvider");
        using var controller = (IDisposable)Activator.CreateInstance(controllerType, flags, null, [managed, native, audio, provider, false], null)!;
        using var managedLifetime = (IDisposable)managed;
        using var cache = (IDisposable)Activator.CreateInstance(cacheType, [AppServices.FfmpegPath!, controller])!;
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var track = Guid.NewGuid(); var secondTrack = Guid.NewGuid();
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, fixture.Settings,
            [new(Guid.NewGuid(), asset.Id, TimeSpan.Zero, asset.Duration, TrackId: track, PlacementId: first),
             new(Guid.NewGuid(), asset.Id, TimeSpan.Zero, asset.Duration, TrackId: secondTrack, PlacementId: second)],
            TimeSpan.Zero, 80, [new(track, "캐시 검사"), new(secondTrack, "캐시 공유 검사")],
            [new(first, 0, 0, asset.Width, asset.Height), new(second, asset.Width, 0, asset.Width, asset.Height)]);
        var assets = new Dictionary<Guid, VideoAsset> { [asset.Id] = asset };
        await InvokeTask(window, "GetDisplaySizeAsync", asset);
        var actualSize = Get<Dictionary<Guid, (double Width, double Height)>>(window, "_displaySizes")[asset.Id];
        var sizes = new Dictionary<Guid, (double Width, double Height)> { [asset.Id] = actualSize };
        var baseline = (long)budgetType.GetProperty("UsedBytes")!.GetValue(managed)!;
        IDisposable? firstLease = null, secondLease = null;
        try
        {
            firstLease = await AcquireCacheCheckAsync(cache, project, assets, sizes, CancellationToken.None);
            var sources = CacheCheckSources(firstLease);
            Check(ReferenceEquals(sources[first], sources[second]), "같은 원본·시각·크기의 두 배치가 디코딩 비트맵을 공유하지 않습니다.");
            var bitmap = sources[first]; var pointer = bitmap.GetPixels(); var width = bitmap.Width; var height = bitmap.Height;
            Check(pointer != IntPtr.Zero, "실제 디코딩된 소스 비트맵 픽셀이 없습니다.");
            secondLease = await AcquireCacheCheckAsync(cache, project, assets, sizes, CancellationToken.None);
            Check(ReferenceEquals(bitmap, CacheCheckSources(secondLease)[first]), "동일 키의 두 번째 획득이 원본을 다시 디코딩했습니다.");
            for (var index = 0; index < 100; index++)
            {
                using var repeated = await AcquireCacheCheckAsync(cache, project, assets, sizes, CancellationToken.None);
                Check(ReferenceEquals(bitmap, CacheCheckSources(repeated)[first]), "준비된 캐시 반복 획득이 새 디코딩 비트맵을 만들었습니다.");
                using var canceled = new CancellationTokenSource(); canceled.Cancel();
                try
                {
                    using var unexpected = await AcquireCacheCheckAsync(cache, project, assets, sizes, canceled.Token);
                    throw new InvalidOperationException("취소된 캐시 획득이 임대를 반환했습니다.");
                }
                catch (OperationCanceledException) { }
            }
            firstLease.Dispose(); firstLease = null;
            Check(bitmap.GetPixels() == pointer, "첫 임대 반환이 다른 임대의 픽셀을 폐기했습니다.");
            cache.Dispose();
            Check(bitmap.GetPixels() == pointer, "캐시 종료가 아직 임대한 픽셀을 폐기했습니다.");
            _ = bitmap.GetPixel(0, 0);
            secondLease.Dispose(); secondLease = null;
            Check((long)budgetType.GetProperty("UsedBytes")!.GetValue(managed)! == baseline,
                "마지막 소스 임대 반환 후 독립 공통 예산이 기준값으로 복귀하지 않았습니다.");
            Record("원본 캐시 중복 배치 공유·100회 재획득과 취소·마지막 임대 수명", new
            { width, height, iterations = 100, sharedBitmap = true, returnedToBaseline = true,
                scope = "기존 실제 원본 사용, 같은 비트맵 재사용으로 추가 디코딩 없음 확인, 프로세스 생성 이벤트 자체는 계측하지 않음" });
        }
        finally { firstLease?.Dispose(); secondLease?.Dispose(); }
    }

    // 내부 캐시의 공개 획득 결과를 기다려 실제 서비스 임대를 반환합니다.
    private static async Task<IDisposable> AcquireCacheCheckAsync(object cache, VideoTimelineProject project,
        IReadOnlyDictionary<Guid, VideoAsset> assets, IReadOnlyDictionary<Guid, (double Width, double Height)> sizes, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var task = (Task)cache.GetType().GetMethod("AcquireAsync")!.Invoke(cache, [project, assets, sizes, 1d, 1d, timeout.Token])!;
        await task;
        return (IDisposable)task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    // 실제 서비스 임대에 담긴 배치별 읽기 전용 비트맵 사전을 읽습니다.
    private static IReadOnlyDictionary<Guid, SKBitmap> CacheCheckSources(object lease) =>
        (IReadOnlyDictionary<Guid, SKBitmap>)lease.GetType().GetProperty("Sources")!.GetValue(lease)!;

    // 실제 창의 준비·표시·취소 경로를 반복하고 세션의 픽셀과 예약 소유권이 남지 않는지 확인합니다.
    private static async Task CheckVideoInteractionCancelCyclesAsync(VideoEditorWindow window)
    {
        Program.Stage = "조작 렌더 세션 100회 준비와 취소";
        Check(Get<object?>(window, "_canvasInteraction") is null && Get<object?>(window, "_effectGesture") is null,
            "조작 반복 검사는 진행 중인 사용자 조작이 없는 상태에서 실행해야 합니다.");
        var project = Editor(window).Project;
        var selectedClip = Get<Guid?>(window, "_selectedClip"); var selectedEffect = Get<Guid?>(window, "_selectedEffectId");
        var tool = Get<VideoEffectKind?>(window, "_effectTool"); var style = Get<VideoEffectStyle>(window, "_effectStyle");
        var selection = Get<HashSet<Guid>>(window, "_selectedPlacementIds").ToArray();
        try
        {
            for (var index = 0; index < 100; index++)
            {
                SetClipSpeedCheckField(window, "_effectTool", VideoEffectKind.Rectangle);
                Check((bool)Invoke(window, "BeginEffectGesture", EffectScreenPoint(window, 20, 20))!, "반복 효과 조작을 시작하지 못했습니다.");
                Invoke(window, "UpdateEffectGesture", EffectScreenPoint(window, 60, 50), false, false);
                await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
                var session = Get<object>(window, "_canvasInteraction");
                Check(session is not null && session.GetType().GetField("Renderer")!.GetValue(session) is not null,
                    "반복 조작에서 실제 원본 준비 및 렌더러 생성이 완료되지 않았습니다.");
                Invoke(window, "CancelEffectInteraction");
                await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
                await Get<Task>(window, "_interactionReleaseTask").WaitAsync(TimeSpan.FromSeconds(60));
                Check(Get<object?>(window, "_canvasInteraction") is null, "취소한 조작 세션이 창에 남았습니다.");
                Check(session!.GetType().GetField("Sources")!.GetValue(session) is null &&
                    session.GetType().GetField("Renderer")!.GetValue(session) is null &&
                    session.GetType().GetField("MemorySession")!.GetValue(session) is null &&
                    (long)session.GetType().GetField("ReservedBytes")!.GetValue(session)! == 0,
                    "취소한 세션에 소스·렌더러·메모리 등록 또는 예약량이 남았습니다.");
            }
            Check(Editor(window).Project.Clips.SequenceEqual(project.Clips) && Editor(window).Project.Effects.SequenceEqual(project.Effects),
                "취소 반복이 확정된 영상 또는 효과를 변경했습니다.");
            Record("실제 창 조작 100회 준비·취소·세션 예약 반환", new { iterations = 100, retainedSessionBytes = 0,
                scope = "백그라운드 캐시 증가와 분리하여 각 조작 세션의 논리 소유권을 검사함" });
        }
        finally
        {
            try
            {
                Invoke(window, "CancelEffectInteraction");
                await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
                await Get<Task>(window, "_interactionReleaseTask").WaitAsync(TimeSpan.FromSeconds(60));
            }
            finally
            {
                Editor(window).SetViewState(project.Playhead, project.PixelsPerSecond);
                SetClipSpeedCheckField(window, "_selectedClip", selectedClip); SetClipSpeedCheckField(window, "_selectedEffectId", selectedEffect);
                SetClipSpeedCheckField(window, "_effectTool", tool); SetClipSpeedCheckField(window, "_effectStyle", style);
                var restored = Get<HashSet<Guid>>(window, "_selectedPlacementIds"); restored.Clear(); restored.UnionWith(selection);
                Invoke(window, "RefreshEditor");
            }
        }
    }
}
