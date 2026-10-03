using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;

internal sealed partial class VideoSmokeApplication
{
    // 숨김 창에서 즉시 도형·연속 합성·끝점 편집·혼합 레이어의 최신 계약을 검증한다.
    private static async Task CheckEffectsRevisionAsync(VideoEditorWindow window, VideoTimelineProject source)
    {
        Program.Stage = "효과 연속 합성 및 혼합 레이어 회귀";
        CheckPlaybackPauseGenerationLifetime();
        var previousEditor = Editor(window);
        var previousClip = Get<Guid?>(window, "_selectedClip");
        var previousEffect = Get<Guid?>(window, "_selectedEffectId");
        var previousTool = Get<VideoEffectKind?>(window, "_effectTool");
        var previousStyle = Get<VideoEffectStyle>(window, "_effectStyle");
        var previousPlacements = Get<HashSet<Guid>>(window, "_selectedPlacementIds").ToArray();
        try
        {
            Check(source.Clips.Count > 0, "효과 회귀 검사의 원색 영상 원본이 없습니다.");
            var project = CreateRevisionVideoProject(source);
            SetClipSpeedCheckField(window, "_editor", new VideoTimelineEditor(project));
            SetClipSpeedCheckField(window, "_selectedEffectId", null);
            SetClipSpeedCheckField(window, "_effectTool", null);
            SetClipSpeedCheckField(window, "_effectStyle", new VideoEffectStyle(StrokeColor: "#FFFFFFFF", FillColor: "#FFFFFFFF", StrokeWidth: 4));
            Invoke(window, "ClearPlacementSelection");
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
            await AwaitEffectsReadyAsync(window);
            await CheckVideoInteractionCacheAsync(window, project);
            await CheckImmediateEffectShapesAsync(window);
            await CheckVideoInteractionCancelCyclesAsync(window);
            // 단색 원본 위에 대비 경계를 넣어 모자이크 영역 이동을 실제 픽셀로 구분합니다.
            await DrawCanvasEffectAsync(window, VideoEffectKind.Rectangle, new(175, 55), new(195, 85));
            await CheckContinuousEffectFramesAsync(window, VideoEffectKind.Mosaic);
            await CheckContinuousEffectFramesAsync(window, VideoEffectKind.Arrow);
            await CheckCanvasPanInteractionAsync(window);
            await CheckEffectEndpointRevisionAsync(window);
            await CheckPendingEffectCommitRevisionAsync(window);
            await CheckMixedLayerFrameRevisionAsync(window, source);
            CheckLetterboxEffectSelectionRevision(window, source);
            Check(!window.AppWindow.IsVisible, "효과 회귀 검사 중 숨김 제품 창이 표시됐습니다.");
        }
        finally
        {
            Invoke(window, "CancelEffectInteraction");
            Invoke(window, "CancelPlacementInteraction");
            await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
            SetClipSpeedCheckField(window, "_editor", previousEditor);
            SetClipSpeedCheckField(window, "_selectedClip", previousClip);
            SetClipSpeedCheckField(window, "_selectedEffectId", previousEffect);
            SetClipSpeedCheckField(window, "_effectTool", previousTool);
            SetClipSpeedCheckField(window, "_effectStyle", previousStyle);
            var selected = Get<HashSet<Guid>>(window, "_selectedPlacementIds");
            selected.Clear(); selected.UnionWith(previousPlacements);
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
            await AwaitEffectsReadyAsync(window);
        }
    }

    // 실제 타일이 준비된 새 도형의 흰 픽셀과 선택 장식 제외를 확인합니다.
    private static async Task CheckImmediateEffectShapesAsync(VideoEditorWindow window)
    {
        var editor = Editor(window);
        var before = editor.Project.Effects.ToArray();
        foreach (var kind in new[] { VideoEffectKind.Rectangle, VideoEffectKind.Ellipse, VideoEffectKind.Line, VideoEffectKind.Arrow })
        {
            Invoke(window, "SelectEffectTool", kind);
            Invoke(window, "BeginEffectGesture", EffectScreenPoint(window, 40, 30));
            Invoke(window, "UpdateEffectGesture", EffectScreenPoint(window, 160, 100), false, false);
            await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
            var pixels = ReadInteractionPixels(window);
            var white = 0;
            for (var offset = 0; offset < pixels.Length; offset += 4)
                if (pixels[offset] >= 235 && pixels[offset + 1] >= 235 && pixels[offset + 2] >= 235 && pixels[offset + 3] == 255) white++;
            var guides = Get<Canvas>(window, "EffectGuides").Children.OfType<FrameworkElement>().ToArray();
            Check(white > 5 && !guides.Any(element => Equals(element.Tag, "EffectOutline") || Equals(element.Tag, "EffectHandle")),
                $"새 {EffectRevisionKindName(kind)} 도형의 실제 픽셀이 없거나 선택 테두리와 손잡이가 표시됐습니다.");
            Invoke(window, "CancelEffectInteraction");
            await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
        }
        Check(editor.Project.Effects.SequenceEqual(before), "즉시 도형 표시 취소가 프로젝트 내용을 변경했습니다.");
        Record("새 사각형·원·직선·화살표 즉시 표시 및 선택 장식 제외", new { kinds = 4 });
    }

    // 지속적인 포인터 갱신이 실제 합성 결과를 계속 무효화하지 않는지 관측한다.
    private static async Task CheckContinuousEffectFramesAsync(VideoEditorWindow window, VideoEffectKind kind)
    {
        var before = Editor(window).Project.Effects.ToArray();
        Invoke(window, "SelectEffectTool", kind);
        Invoke(window, "BeginEffectGesture", EffectScreenPoint(window, 40, 30));
        var timer = Stopwatch.StartNew();
        var updates = 0;
        var displayed = false;
        var displayedFrames = 0;
        byte[]? previous = null;
        object? session = null;
        HashSet<int>? decoders = null;
        try
        {
            while (timer.Elapsed < TimeSpan.FromSeconds(8))
            {
                var offset = updates % 35;
                Invoke(window, "UpdateEffectGesture", EffectScreenPoint(window, 170 + offset, 100 + offset / 2.0), false, false);
                updates++;
                var pixels = ReadInteractionPixels(window);
                if (Get<Canvas>(window, "InteractionSurface").Visibility == Visibility.Visible && pixels.Length > 0)
                {
                    displayed = true;
                    if (previous is null || !previous.AsSpan().SequenceEqual(pixels)) { displayedFrames++; previous = pixels; }
                    session ??= Get<object>(window, "_canvasInteraction");
                    decoders ??= InteractionDecoderProcesses();
                    Check(InteractionDecoderProcesses().IsSubsetOf(decoders), "원본 준비 후 연속 효과 입력에서 새 FFmpeg 프로세스가 관측됐습니다.");
                }
                CheckFocus();
                if (timer.Elapsed >= TimeSpan.FromSeconds(3) && displayedFrames >= 2) break;
                await Task.Delay(10);
            }
            Check(displayed && displayedFrames >= 2 && updates >= 20,
                $"연속 {EffectRevisionKindName(kind)} 입력 중 실제 합성 이미지가 두 번 이상 표시되지 않았습니다. 갱신 {updates}회, 표시 {displayedFrames}회.");
            await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
            var finalPixels = ReadInteractionPixels(window);
            Check(finalPixels.Length > 0 && ReferenceEquals(session, Get<object>(window, "_canvasInteraction")),
                "연속 효과의 최종 타일이 없거나 같은 조작 중 세션이 교체됐습니다.");
            Check(finalPixels.Where((_, index) => index % 4 == 3).Any(alpha => alpha == 255), "연속 효과 프레임이 비어 있습니다.");
            if (kind == VideoEffectKind.Arrow)
            {
                var white = 0;
                for (var offset = 0; offset < finalPixels.Length; offset += 4)
                    if (finalPixels[offset] >= 235 && finalPixels[offset + 1] >= 235 && finalPixels[offset + 2] >= 235) white++;
                Check(white > 5, "연속 화살표 합성에 흰 화살표 픽셀이 없습니다.");
            }
            Record("연속 효과 입력 중 실제 프레임 교체", new { kind, updates, displayedFrames, elapsedMs = timer.ElapsedMilliseconds });
        }
        finally
        {
            Invoke(window, "CancelEffectInteraction");
            await CheckInteractionReleasedAsync(window, session);
        }
        Check(Editor(window).Project.Effects.SequenceEqual(before), "연속 효과 취소가 편집 이력을 변경했습니다.");
    }

    // 도구 해제 후 확정 도형의 손잡이와 선 끝점 방향 변경·실행 취소를 검증합니다.
    private static async Task CheckEffectEndpointRevisionAsync(VideoEditorWindow window)
    {
        var editor = Editor(window);
        var rectangle = await DrawCanvasEffectAsync(window, VideoEffectKind.Rectangle, new(20, 20), new(80, 70));
        Check(EffectHandleCount(window) == 8, "확정된 사각형의 여덟 손잡이가 유지되지 않았습니다.");
        var line = await DrawCanvasEffectAsync(window, VideoEffectKind.Line, new(40, 40), new(130, 100));
        Check(EffectHandleCount(window) == 2, "확정된 직선에 끝점 두 개 이외의 손잡이가 표시됐습니다.");
        var arrow = await DrawCanvasEffectAsync(window, VideoEffectKind.Arrow, new(50, 50), new(160, 120));
        Check(EffectHandleCount(window) == 2, "확정된 화살표에 끝점 두 개 이외의 손잡이가 표시됐습니다.");
        Invoke(window, "SelectEffectTool", new object?[] { null });
        var start = EffectScreenPoint(window, arrow.X, arrow.Y);
        var end = EffectScreenPoint(window, arrow.X + arrow.Width, arrow.Y + arrow.Height);
        Check((int)Invoke(window, "HitEffectHandle", start)! == 100 && (int)Invoke(window, "HitEffectHandle", end)! == 101,
            "화살표 시작과 끝 손잡이가 끝점 전용 식별자 100·101로 판정되지 않았습니다.");
        Invoke(window, "BeginEffectGesture", end);
        Invoke(window, "UpdateEffectGesture", EffectScreenPoint(window, arrow.X - 20, arrow.Y - 15), false, false);
        await CompleteCanvasEffectAsync(window);
        var changed = editor.Project.Effects.Single(effect => effect.Id == arrow.Id);
        Check(changed.FlipX && changed.FlipY && changed.Width > 0 && changed.Height > 0,
            "화살표 끝점을 시작점 너머로 이동해도 방향이 뒤집히지 않았습니다.");
        await InvokeTask(window, "RunEditAsync", (Func<bool>)editor.Undo);
        await AwaitEffectsReadyAsync(window);
        Check(editor.Project.Effects.Single(effect => effect.Id == arrow.Id) == arrow,
            "화살표 끝점 편집이 실행 취소 한 번으로 정확히 복원되지 않았습니다.");
        Check(editor.Project.Effects.Any(effect => effect.Id == rectangle.Id) && editor.Project.Effects.Any(effect => effect.Id == line.Id),
            "화살표 끝점 실행 취소가 다른 도형까지 변경했습니다.");
        Record("사각형 여덟 손잡이·선 두 끝점·화살표 방향 교차 및 단일 실행 취소", new { arrow.Id });
    }

    // 저장과 미리보기가 병렬 시작해도 이전 확정 완료가 새 효과 조작을 보존하는지 확인합니다.
    private static async Task CheckPendingEffectCommitRevisionAsync(VideoEditorWindow window)
    {
        var gate = Get<SemaphoreSlim>(window, "_saveGate");
        await gate.WaitAsync();
        var held = true;
        Task? pending = null;
        try
        {
            Invoke(window, "SelectEffectTool", VideoEffectKind.Rectangle);
            Invoke(window, "BeginEffectGesture", EffectScreenPoint(window, 25, 25));
            Invoke(window, "UpdateEffectGesture", EffectScreenPoint(window, 75, 65), false, false);
            var previewVersion = Get<int>(window, "_previewVersion");
            pending = InvokeTask(window, "CompleteEffectGestureAsync");
            Check(!pending.IsCompleted, "이전 효과 확정이 저장 대기 상태에 진입하지 않았습니다.");
            Invoke(window, "SelectEffectTool", VideoEffectKind.Arrow);
            Invoke(window, "BeginEffectGesture", EffectScreenPoint(window, 100, 40));
            Invoke(window, "UpdateEffectGesture", EffectScreenPoint(window, 220, 120), false, false);
            await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
            var gesture = Get<object>(window, "_effectGesture");
            var displayed = ReadInteractionPixels(window);
            var session = Get<object>(window, "_canvasInteraction");
            var version = Get<int>(window, "_effectDraftVersion");
            Check(displayed.Length > 0 && Get<Canvas>(window, "InteractionSurface").Visibility == Visibility.Visible,
                "새 조작의 실제 합성 프레임이 준비되지 않았습니다.");
            gate.Release(); held = false;
            await pending.WaitAsync(TimeSpan.FromSeconds(60));
            Check(Get<int>(window, "_previewVersion") > previewVersion, "이전 확정이 실제 미리보기 재준비 경로를 실행하지 않았습니다.");
            Check(ReferenceEquals(gesture, Get<object>(window, "_effectGesture"))
                && ReferenceEquals(session, Get<object>(window, "_canvasInteraction"))
                && displayed.AsSpan().SequenceEqual(ReadInteractionPixels(window))
                && Get<Canvas>(window, "InteractionSurface").Visibility == Visibility.Visible
                && version == Get<int>(window, "_effectDraftVersion"),
                "이전 효과 확정 완료가 이후 조작의 프레임 또는 수명을 취소했습니다.");
            Record("저장 대기 중 새 효과 조작의 프레임 및 수명 보존", new { version, actualPointerCapture = false });
        }
        finally
        {
            if (held) gate.Release();
            if (pending is not null) await pending.WaitAsync(TimeSpan.FromSeconds(60));
            Invoke(window, "CancelEffectInteraction");
            await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
        }
    }

    // 늘이기를 명시적으로 끈 영상의 빈 여백에서는 아래 효과를 선택하고 콘텐츠 가림을 유지한다.
    private static void CheckLetterboxEffectSelectionRevision(VideoEditorWindow window, VideoTimelineProject source)
    {
        var basis = CreateRevisionVideoProject(source);
        var clip = basis.Clips.Single();
        var placement = basis.Placements.Single() with { Height = 320, Stretch = false };
        var track = new VideoEffectTrack(Guid.NewGuid(), "여백 효과");
        var effect = new VideoEffect(Guid.NewGuid(), track.Id, VideoEffectKind.Rectangle, TimeSpan.Zero,
            TimeSpan.FromSeconds(2), 80, 0, 100, 40, new(FillColor: "#FFFFFFFF", StrokeWidth: 0));
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(320, 320),
            [clip], TimeSpan.Zero, 80, basis.Tracks, [placement], new(1), [effect], [track],
            layerOrder: [track.Id, clip.TrackId]);
        var previous = Editor(window);
        try
        {
            Invoke(window, "CancelEffectInteraction");
            SetClipSpeedCheckField(window, "_editor", new VideoTimelineEditor(project));
            SetClipSpeedCheckField(window, "_selectedEffectId", null);
            SetClipSpeedCheckField(window, "_effectTool", null);
            Invoke(window, "ClearPlacementSelection");
            Invoke(window, "RefreshEditor");
            var sizes = Get<Dictionary<Guid, (double Width, double Height)>>(window, "_displaySizes");
            var hasSize = sizes.TryGetValue(clip.AssetId, out var size);
            var content = (VideoPlacement)Invoke(window, "CropContentBounds", placement)!;
            var evidence = $"원본 {clip.AssetId}, 클립 {clip.Id}, 표시 크기 캐시 {hasSize}, "
                + $"크기 {size.Width}×{size.Height}, 늘이기 {placement.Stretch}, 배치 {placement}, 콘텐츠 {content}";
            Check(hasSize && content.Y > 20 && content.Y < 160 && content.Y + content.Height > 160,
                $"여백 검사 원본의 실제 콘텐츠 영역이 시험 좌표를 충족하지 않습니다. {evidence}");
            Check(!(bool)Invoke(window, "IsVideoAboveEffectAt", effect, new Point(120, 20))!
                && (bool)Invoke(window, "IsVideoAboveEffectAt", effect, new Point(120, 160))!,
                $"비율 유지 영상의 여백과 실제 콘텐츠 가림 판정이 일치하지 않습니다. {evidence}");
            Check((bool)Invoke(window, "BeginEffectGesture", EffectScreenPoint(window, 120, 20))!
                && Get<Guid?>(window, "_selectedEffectId") == effect.Id,
                "위 영상의 빈 여백에 보이는 아래 효과를 선택하지 못했습니다.");
            Record("영상 여백의 하위 효과 선택 및 실제 콘텐츠 가림", new { effect.Id });
        }
        finally
        {
            Invoke(window, "CancelEffectInteraction");
            SetClipSpeedCheckField(window, "_editor", previous);
            Invoke(window, "RefreshEditor");
        }
    }

    // 같은 원색 영상 위아래에 놓인 흰 효과를 실제 제품 디코더 픽셀로 대조한다.
    private static async Task CheckMixedLayerFrameRevisionAsync(VideoEditorWindow window, VideoTimelineProject source)
    {
        var baseProject = CreateRevisionVideoProject(source);
        var first = baseProject.Clips.Single();
        var upperTrack = new VideoTimelineTrack(Guid.NewGuid(), "위 영상");
        var upperPlacement = baseProject.Placements.Single() with { Id = Guid.NewGuid() };
        var upper = first with { Id = Guid.NewGuid(), TrackId = upperTrack.Id, PlacementId = upperPlacement.Id };
        var effectTrack = new VideoEffectTrack(Guid.NewGuid(), "흰 효과");
        var effect = new VideoEffect(Guid.NewGuid(), effectTrack.Id, VideoEffectKind.Rectangle, TimeSpan.Zero,
            TimeSpan.FromSeconds(2), 80, 50, 100, 60, new(FillColor: "#FFFFFFFF", StrokeWidth: 0));
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(320, 180),
            [first, upper], TimeSpan.Zero, 80, [baseProject.Tracks[0], upperTrack], [baseProject.Placements[0], upperPlacement],
            new(1), [effect], [effectTrack], layerOrder: [first.TrackId, effectTrack.Id, upperTrack.Id]);
        var previous = Editor(window);
        try
        {
            var editor = new VideoTimelineEditor(project);
            SetClipSpeedCheckField(window, "_editor", editor);
            Invoke(window, "ClearPlacementSelection");
            SetClipSpeedCheckField(window, "_selectedEffectId", null);
            var draft = (VideoTimelineProject)Invoke(window, "CreateEffectPreviewProject", null, null)!;
            Check(draft.LayerOrder.SequenceEqual(project.LayerOrder), "효과 임시 프로젝트 복사가 영상·효과 혼합 순서를 잃었습니다.");
            var baseline = await RenderRevisionPixelsAsync(window, baseProject);
            var covered = await RenderRevisionPixelsAsync(window, draft);
            var center = (80 * 320 + 120) * 4;
            Check(covered.AsSpan(center, 4).SequenceEqual(baseline.AsSpan(center, 4))
                && !(covered[center] >= 240 && covered[center + 1] >= 240 && covered[center + 2] >= 240),
                "위 영상이 아래 흰 효과를 가리지 못했거나 원색 기준 픽셀이 흰색입니다.");
            editor.ReorderLayer(effectTrack.Id, 2);
            var topDraft = (VideoTimelineProject)Invoke(window, "CreateEffectPreviewProject", null, null)!;
            Check(topDraft.LayerOrder.SequenceEqual(editor.Project.LayerOrder), "재정렬 뒤 임시 프로젝트가 공통 순서를 잃었습니다.");
            var exposed = await RenderRevisionPixelsAsync(window, topDraft);
            Check(exposed[center] >= 245 && exposed[center + 1] >= 245 && exposed[center + 2] >= 245 && exposed[center + 3] == 255,
                "흰 효과를 최상위로 옮겨도 실제 합성 픽셀이 흰색으로 바뀌지 않았습니다.");
            var outside = (20 * 320 + 20) * 4;
            Check(exposed.AsSpan(outside, 4).SequenceEqual(covered.AsSpan(outside, 4)), "레이어 재정렬이 효과 영역 밖 원색 영상 픽셀을 변경했습니다.");
            Record("제품 디코더 영상·흰 효과·위 영상 픽셀 및 혼합 순서 복사", new
            { covered = covered.AsSpan(center, 4).ToArray(), exposed = exposed.AsSpan(center, 4).ToArray() });
        }
        finally { SetClipSpeedCheckField(window, "_editor", previous); Invoke(window, "RefreshEditor"); }
    }

    // 원본 사용권을 재사용하는 단일 원색 영상 시험 프로젝트를 만든다.
    private static VideoTimelineProject CreateRevisionVideoProject(VideoTimelineProject source)
    {
        var track = new VideoTimelineTrack(Guid.NewGuid(), "회귀 검사 영상");
        var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, 320, 180, false);
        var clip = source.Clips[0] with { Id = Guid.NewGuid(), TrackId = track.Id, PlacementId = placement.Id,
            Start = TimeSpan.Zero, GapBefore = TimeSpan.Zero, PlaybackSpeed = 1 };
        return new(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(320, 180), [clip], TimeSpan.Zero, 80, [track], [placement], new(1));
    }

    // 검사 오류에 표시할 효과 종류를 한국어로 변환한다.
    private static string EffectRevisionKindName(VideoEffectKind kind) => kind switch
    {
        VideoEffectKind.Rectangle => "사각형", VideoEffectKind.Ellipse => "원", VideoEffectKind.Line => "직선",
        VideoEffectKind.Arrow => "화살표", VideoEffectKind.Mosaic => "모자이크", _ => "효과"
    };

    // 현재 효과 가이드의 실제 손잡이 개수를 센다.
    private static int EffectHandleCount(VideoEditorWindow window) => Get<Canvas>(window, "EffectGuides").Children
        .OfType<FrameworkElement>().Count(element => Equals(element.Tag, "EffectHandle"));

    // 제품의 프레임 공급자로 렌더하고 호출 완료까지 기다린다.
    private static async Task<byte[]> RenderRevisionPixelsAsync(VideoEditorWindow window, VideoTimelineProject project) =>
        await ((Task<byte[]>)Invoke(window, "RenderEffectFrameAsync", project, 320, 180, CancellationToken.None)!).WaitAsync(TimeSpan.FromSeconds(60));
}

