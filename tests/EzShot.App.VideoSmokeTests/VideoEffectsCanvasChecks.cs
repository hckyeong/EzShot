using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

internal sealed partial class VideoSmokeApplication
{
    // 숨김 편집창의 도형·텍스트·이동 안내·현재 시각 유지·효과 시작·이력·저장을 검증합니다.
    private static async Task VideoEffectsCanvasChecksAsync(VideoEditorWindow window)
    {
        Program.Stage = "독립 효과 캔버스 입력";
        var originalEditor = Editor(window);
        var originalSelection = Get<Guid?>(window, "_selectedClip");
        var originalEffect = Get<Guid?>(window, "_selectedEffectId");
        var fixture = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 180)));
        try
        {
            SetClipSpeedCheckField(window, "_editor", fixture);
            SetClipSpeedCheckField(window, "_selectedClip", null);
            SetClipSpeedCheckField(window, "_selectedEffectId", null);
            SetClipSpeedCheckField(window, "_showingSource", false);
            Invoke(window, "ClearPlacementSelection");
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
            var rectangle = await DrawCanvasEffectAsync(window, VideoEffectKind.Rectangle, new(20, 20), new(120, 80));
            Check(fixture.Project.Clips.Count == 0 && rectangle.Start == TimeSpan.Zero && rectangle.End == TimeSpan.FromSeconds(3),
                "빈 프로젝트의 첫 효과가 독립된 기본 3초 구간으로 생성되지 않았습니다.");
            Check(Get<Guid?>(window, "_selectedEffectId") == rectangle.Id && Get<Guid?>(window, "_selectedClip") is null,
                "효과 생성 후 영상 선택과 효과 선택이 분리되지 않았습니다.");
            var beforeMove = fixture.Project.Effects.ToArray();
            Invoke(window, "SelectEffectTool", new object?[] { null });
            var center = EffectScreenPoint(window, rectangle.X + rectangle.Width / 2, rectangle.Y + rectangle.Height / 2);
            Invoke(window, "BeginEffectGesture", center);
            var zoom = fixture.Project.CompositionView.Zoom;
            Invoke(window, "UpdateEffectGesture", new Point(center.X + 20 * zoom, center.Y + 10 * zoom), false, false);
            await CompleteCanvasEffectAsync(window);
            var moved = fixture.Project.Effects.Single(effect => effect.Id == rectangle.Id);
            Check(Math.Abs(moved.X - rectangle.X - 20) < .01 && Math.Abs(moved.Y - rectangle.Y - 10) < .01,
                "효과 몸통 이동이 화면 배율을 한 번만 적용하지 않았습니다.");
            await InvokeTask(window, "RunEditAsync", (Func<bool>)fixture.Undo);
            await AwaitEffectsReadyAsync(window);
            Check(fixture.Project.Effects.SequenceEqual(beforeMove), "효과 이동이 실행 취소 한 번으로 복원되지 않았습니다.");
            await InvokeTask(window, "SelectEffectAsync", rectangle.Id);
            var corner = EffectScreenPoint(window, rectangle.X + rectangle.Width, rectangle.Y + rectangle.Height);
            Invoke(window, "BeginEffectGesture", corner);
            Invoke(window, "UpdateEffectGesture", new Point(corner.X + 20 * zoom, corner.Y + 10 * zoom), false, false);
            await CompleteCanvasEffectAsync(window);
            var resized = fixture.Project.Effects.Single(effect => effect.Id == rectangle.Id);
            Check(resized.Width > rectangle.Width && resized.Height > rectangle.Height, "효과 끝 핸들이 크기를 조절하지 않았습니다.");
            await InvokeTask(window, "RunEditAsync", (Func<bool>)fixture.Undo);
            await AwaitEffectsReadyAsync(window);
            Check(fixture.Project.Effects.SequenceEqual(beforeMove), "효과 크기 조절이 실행 취소 한 번으로 복원되지 않았습니다.");
            await InvokeTask(window, "SelectEffectAsync", rectangle.Id);
            Invoke(window, "BeginEffectGesture", EffectScreenPoint(window, rectangle.X + 30, rectangle.Y + 30));
            Invoke(window, "UpdateEffectGesture", EffectScreenPoint(window, rectangle.X + 70, rectangle.Y + 60), false, false);
            Invoke(window, "CancelEffectInteraction");
            Check(fixture.Project.Effects.SequenceEqual(beforeMove), "효과 취소가 프로젝트에 임시 좌표를 남겼습니다.");
            await InvokeTask(window, "SeekProgramAsync", TimeSpan.FromSeconds(2));
            var arrow = await DrawCanvasEffectAsync(window, VideoEffectKind.Arrow, new(240, 140), new(160, 100));
            Check(VideoEffectTiming.GetBoundaryFrame(arrow.Start, 30, 1) == 59 && arrow.End == TimeSpan.FromSeconds(3),
                "효과가 현재 시각의 한 프레임 앞에서 시작하지 않거나 기존 끝 시각이 변경됐습니다.");
            Check(arrow.FlipX && arrow.FlipY, "역방향 화살표의 가로·세로 방향이 보존되지 않았습니다.");
            await InvokeTask(window, "SeekProgramAsync", TimeSpan.Zero);
            await InvokeTask(window, "SelectEffectAsync", arrow.Id);
            Check(fixture.Project.Playhead == TimeSpan.Zero, "비활성 시간의 효과 선택이 현재 시각을 변경했습니다.");
            await CheckCanvasEffectTextAsync(window);
            await CheckEffectDragPreviewAsync(window);
            await CheckEffectTextDoubleTapAsync(window);
            await CheckTimelineTextDoubleTapAsync(window);
            if (originalEditor.Project.Clips.FirstOrDefault() is { } sourceClip &&
                Invoke(window, "FindAsset", sourceClip.AssetId) is EzShot.Core.VideoLibrary.VideoAsset sourceAsset)
                await CheckPlayheadPreservationAsync(window, sourceAsset);
            await CheckCanvasEffectPropertiesAsync(window, arrow.Id);
            await CheckEffectDraftAndEyedropperAsync(window);
            await CheckVideoPlacementEffectDraftAsync(window, originalEditor.Project);
            await CheckEffectsRevisionAsync(window, originalEditor.Project);
            await CheckPersistentEffectToolsAsync(window);
            await CheckEffectInsertionTimingAsync(window);
            await InvokeTask(window, "SaveProjectAsync");
            var saved = await new VideoProjectStore(Path.Combine(Program.Workspace, "current-project.json")).LoadAsync();
            Check(saved is not null && saved.Effects.SequenceEqual(fixture.Project.Effects)
                && saved.EffectTracks.SequenceEqual(fixture.Project.EffectTracks) && saved.BackgroundColor == fixture.Project.BackgroundColor,
                "효과 캔버스 편집이 저장 후 재로드에서 달라졌습니다.");
            Check(!window.AppWindow.IsVisible, "효과 캔버스 검사 중 제품 창이 표시됐습니다.");
            Record("빈 캔버스 효과·이동·크기 조절·취소·단일 이력·화살표 방향·시간 선택·저장", new { count = fixture.Project.Effects.Count });
        }
        finally
        {
            Invoke(window, "CancelEffectInteraction");
            SetClipSpeedCheckField(window, "_editor", originalEditor);
            SetClipSpeedCheckField(window, "_selectedClip", originalSelection);
            SetClipSpeedCheckField(window, "_selectedEffectId", originalEffect);
            SetClipSpeedCheckField(window, "_effectTool", null);
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
            await InvokeTask(window, "SaveProjectAsync");
        }
    }

    // 인라인 입력의 줄바꿈·도구 유지·연속 입력 초기화와 취소 시 해제를 검증합니다.
    private static async Task CheckCanvasEffectTextAsync(VideoEditorWindow window)
    {
        var editor = Editor(window);
        Invoke(window, "SelectEffectTool", VideoEffectKind.Text);
        Invoke(window, "BeginEffectGesture", EffectScreenPoint(window, 20, 110));
        Invoke(window, "UpdateEffectGesture", EffectScreenPoint(window, 220, 150), false, false);
        await ((Task)Invoke(window, "CompleteEffectGestureAsync")!).WaitAsync(TimeSpan.FromSeconds(60));
        var input = Get<TextBox>(window, "_effectTextBox");
        Check(input.AcceptsReturn && input.Text.Length == 0, "새 텍스트에 이전 내용이 남았거나 줄바꿈이 비활성입니다.");
        var before = editor.Project.Effects.Count;
        input.Text = "첫째 줄\r둘째 줄";
        Check(editor.Project.Effects.Count == before, "텍스트 입력 도중 확정 전 효과가 저장됐습니다.");
        await ((Task)Invoke(window, "CompleteEffectTextAsync", true)!).WaitAsync(TimeSpan.FromSeconds(60));
        await AwaitEffectsReadyAsync(window);
        var text = editor.Project.Effects.Single(effect => effect.Kind == VideoEffectKind.Text);
        Check(text.Style.Text.Replace("\r\n", "\n").Replace('\r', '\n') == "첫째 줄\n둘째 줄" && text.Height > text.Style.FontSize,
            "텍스트 확정이 여러 줄 내용과 글자 영역 높이를 보존하지 못했습니다.");
        Check(Get<VideoEffectKind?>(window, "_effectTool") == VideoEffectKind.Text, "텍스트 확정 후 입력 도구가 해제됐습니다.");
        Invoke(window, "BeginEffectGesture", EffectScreenPoint(window, 250, 20));
        await ((Task)Invoke(window, "CompleteEffectGestureAsync")!).WaitAsync(TimeSpan.FromSeconds(60));
        Check(Get<TextBox>(window, "_effectTextBox").Text == "", "다음 텍스트 생성에 이전 문장이 복사됐습니다.");
        await InvokeTask(window, "CompleteEffectTextAsync", false);
        Check(Get<VideoEffectKind?>(window, "_effectTool") is null, "텍스트 입력 취소 후 도구가 해제되지 않았습니다.");
        Invoke(window, "BeginEffectTextEdit", text, false);
        Get<TextBox>(window, "_effectTextBox").Text = "취소할 내용";
        await InvokeTask(window, "CompleteEffectTextAsync", false);
        Check(editor.Project.Effects.Single(effect => effect.Id == text.Id) == text, "텍스트 취소가 기존 내용을 바꿨습니다.");
    }

    // 각 도구로 두 번 연속 생성하고 같은 버튼·Esc·선택 버튼으로만 종료되는지 검증합니다.
    private static async Task CheckPersistentEffectToolsAsync(VideoEditorWindow window)
    {
        await InvokeTask(window, "SeekProgramAsync", TimeSpan.Zero);
        foreach (var kind in Enum.GetValues<VideoEffectKind>().Where(kind => kind != VideoEffectKind.Text))
        {
            var editor = Editor(window);
            var first = await DrawCanvasEffectAsync(window, kind, new(25, 25), new(75, 60));
            Check(Get<VideoEffectKind?>(window, "_effectTool") == kind, $"{kind} 첫 확정 후 도구가 해제됐습니다.");
            var before = editor.Project.Effects.Count;
            Invoke(window, "BeginEffectGesture", EffectScreenPoint(window, 95, 65));
            Invoke(window, "UpdateEffectGesture", EffectScreenPoint(window, 150, 100), false, false);
            await CompleteCanvasEffectAsync(window);
            Check(editor.Project.Effects.Count == before + 1 && editor.Project.Effects.Single(effect => effect.Id == first.Id) == first
                && Get<VideoEffectKind?>(window, "_effectTool") == kind, $"{kind} 두 번째 입력이 독립된 효과로 생성되거나 도구가 유지되지 않았습니다.");
            var button = Get<Dictionary<VideoEffectKind, Button>>(window, "_effectToolButtons")[kind];
            Invoke(window, kind is VideoEffectKind.Mosaic or VideoEffectKind.Blur ? "EffectTool_Click" : "DrawingTool_Click", button, new RoutedEventArgs());
            Check(Get<VideoEffectKind?>(window, "_effectTool") is null, $"{kind} 같은 도구 버튼을 눌러도 해제되지 않았습니다.");
            Invoke(window, "SelectEffectTool", kind);
            Invoke(window, "BeginEffectGesture", EffectScreenPoint(window, 180, 100));
            Invoke(window, "UpdateEffectGesture", EffectScreenPoint(window, 230, 130), false, false);
            Check((bool)Invoke(window, "TryExecuteVideoShortcut", Windows.System.VirtualKey.Escape,
                Windows.System.VirtualKeyModifiers.None, Get<Grid>(window, "EditorRoot"), false)!
                && Get<VideoEffectKind?>(window, "_effectTool") is null && Get<object?>(window, "_effectGesture") is null
                && editor.Project.Effects.Count == before + 1, $"{kind} 그리기 중 Esc가 임시 효과와 도구를 함께 해제하지 못했습니다.");
        }
        Invoke(window, "SelectEffectTool", VideoEffectKind.Mosaic);
        Invoke(window, "SetRazor", false);
        Check(Get<VideoEffectKind?>(window, "_effectTool") is null, "선택 버튼이 모자이크 도구를 해제하지 못했습니다.");
        Record("도형·모자이크·흐림 연속 생성 및 같은 버튼·Esc·선택 버튼 해제", new { tools = 6 });
    }

    // 캔버스 상단 속성 바의 배치와 기존 데이터의 배경·표시·복제 저장 호환성을 검증합니다.
    private static async Task CheckCanvasEffectPropertiesAsync(VideoEditorWindow window, Guid id)
    {
        var editor = Editor(window);
        await InvokeTask(window, "SelectEffectAsync", id);
        var options = Get<EditorOptionsPanel>(window, "EffectOptions");
        Check(!options.Children.OfType<Microsoft.UI.Xaml.Controls.Primitives.ButtonBase>().Any(button =>
            button.Content is string text && text is "효과 표시" or "타원 영역" or "복제" or "삭제"),
            "제거한 효과 옵션이나 동작 버튼이 속성 패널에 남았습니다.");
        var root = Get<FrameworkElement>(window, "EditorRoot");
        root.UpdateLayout();
        var surface = Get<Grid>(window, "CompositionSurface");
        var host = Get<Border>(window, "EffectOptionsHost");
        var viewport = Get<Grid>(window, "CompositionViewport");
        var hostTop = host.TransformToVisual(surface).TransformPoint(new Point());
        var viewportTop = viewport.TransformToVisual(surface).TransformPoint(new Point());
        Check(host.Visibility == Visibility.Visible && ReferenceEquals(host.Parent, surface)
            && ReferenceEquals(viewport.Parent, surface) && viewportTop.Y >= hostTop.Y + host.ActualHeight
            && Get<TextBlock>(window, "EffectOptionsTitle").Text == "화살표",
            "효과 설정 바가 캔버스 상단의 독립 입력 영역으로 배치되지 않았습니다.");
        await CaptureLayoutAsync(window);
        File.Copy(Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-editor-layout.png"),
            Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-effect-options-top.png"), true);
        await InvokeTask(window, "ApplyEffectStyleAsync", id, VideoEffectKind.Arrow,
            (Func<VideoEffectStyle, VideoEffectStyle>)(style => style with { ArrowAtStart = true, ArrowAtEnd = true }));
        await AwaitEffectsReadyAsync(window);
        var effect = editor.Project.Effects.Single(item => item.Id == id);
        Check(effect.Style.ArrowAtStart && effect.Style.ArrowAtEnd && effect.FlipX && effect.FlipY,
            "양방향 화살표 스타일 변경이 원래 방향을 잃었습니다.");
        await InvokeTask(window, "RunEditAsync", (Func<bool>)(() => editor.UpdateEffect(effect with { IsVisible = false })));
        await AwaitEffectsReadyAsync(window);
        Check(!editor.Project.Effects.Single(item => item.Id == id).IsVisible, "효과 숨김이 저장 상태에 반영되지 않았습니다.");
        await InvokeTask(window, "RunEditAsync", (Func<bool>)(() => editor.SetBackgroundColor("#FF123456")));
        await AwaitEffectsReadyAsync(window);
        Check(editor.Project.BackgroundColor == "#FF123456", "배경색 변경이 프로젝트에 반영되지 않았습니다.");
        var count = editor.Project.Effects.Count;
        await InvokeTask(window, "RunEditAsync", (Func<bool>)(() => editor.DuplicateEffect(id)));
        await AwaitEffectsReadyAsync(window);
        var duplicate = editor.Project.Effects.Last();
        Check(editor.Project.Effects.Count == count + 1 && duplicate.Id != id && duplicate.TrackId != effect.TrackId
            && duplicate.Style == effect.Style && duplicate.FlipX == effect.FlipX && duplicate.FlipY == effect.FlipY,
            "효과 복제가 독립 트랙이나 스타일·방향을 보존하지 못했습니다.");
    }
    // 임시 전체 합성과 최종 BGRA 스포이드가 실제 픽셀과 사용권을 함께 보존·해제하는지 검사합니다.
    private static async Task CheckEffectDraftAndEyedropperAsync(VideoEditorWindow window)
    {
        try
        {
            var project = Editor(window).Project;
            var effect = project.Effects.First();
            var draft = (VideoTimelineProject)Invoke(window, "CreateEffectPreviewProject", effect with { X = effect.X + 10 }, null)!;
            Invoke(window, "QueueEffectDraft", draft);
            await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
            var session = Get<object>(window, "_canvasInteraction");
            Check(ReadInteractionPixels(window).Length > 0 && Get<Canvas>(window, "InteractionSurface").Visibility == Visibility.Visible
                && Get<VideoCanvasBounds?>(window, "_effectDraftBounds") == draft.CanvasBounds
                && session is not null,
                "임시 효과 합성의 실제 이미지·캔버스 좌표·사용권이 준비되지 않았습니다.");
            Invoke(window, "CancelEffectInteraction");
            await CheckInteractionReleasedAsync(window, session);
            Windows.UI.Color? sampled = null;
            Invoke(window, "BeginEffectEyedropper", (Action<Windows.UI.Color>)(color => sampled = color));
            await Get<Task>(window, "_effectSampleTask").WaitAsync(TimeSpan.FromSeconds(60));
            Check(Get<byte[]?>(window, "_effectSamplePixels") is { Length: > 0 } && Get<object?>(window, "_effectSampleLease") is not null,
                "스포이드의 실제 합성 픽셀과 사용권이 준비되지 않았습니다.");
            Check((bool)Invoke(window, "TrySampleEffectColor", EffectScreenPoint(window, 319, 179), false)!
                && sampled is { A: 255, R: 0x12, G: 0x34, B: 0x56 },
                "최종 합성 BGRA 스포이드가 배경색 #FF123456과 일치하지 않습니다.");
            Check(Get<byte[]?>(window, "_effectSamplePixels") is null && Get<object?>(window, "_effectSampleLease") is null
                && Get<VideoCanvasBounds?>(window, "_effectSampleBounds") is null,
                "스포이드 선택 뒤 픽셀 배열 또는 메모리 사용권이 남았습니다.");
            Record("효과 임시 전체 프레임·취소 해제·실제 BGRA 스포이드·사용권 반환", new { background = "#FF123456" });
        }
        finally
        {
            Invoke(window, "CancelEffectInteraction");
            Invoke(window, "CancelEffectEyedropper");
            await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
            await Get<Task>(window, "_effectSampleTask").WaitAsync(TimeSpan.FromSeconds(60));
        }
    }

    // 실제 영상을 움직이는 동안 원본의 원색과 구분되는 흰 효과가 계속 합성되는지 검사합니다.
    private static async Task CheckVideoPlacementEffectDraftAsync(VideoEditorWindow window, VideoTimelineProject source)
    {
        var previousEditor = Editor(window);
        var previousClip = Get<Guid?>(window, "_selectedClip");
        var previousEffect = Get<Guid?>(window, "_selectedEffectId");
        var previousPlacements = Get<HashSet<Guid>>(window, "_selectedPlacementIds").ToArray();
        var track = new VideoTimelineTrack(Guid.NewGuid(), "검사 영상");
        var placement = new VideoPlacement(Guid.NewGuid(), 0, 0, 320, 180, false);
        var clip = source.Clips[0] with { Id = Guid.NewGuid(), TrackId = track.Id, PlacementId = placement.Id,
            Start = TimeSpan.Zero, GapBefore = TimeSpan.Zero, PlaybackSpeed = 1 };
        var effectTrack = new VideoEffectTrack(Guid.NewGuid(), "검사 효과");
        var effect = new VideoEffect(Guid.NewGuid(), effectTrack.Id, VideoEffectKind.Rectangle,
            TimeSpan.Zero, TimeSpan.FromSeconds(2), 240, 100, 40, 40, new(FillColor: "#FFFFFFFF", StrokeWidth: 0));
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion, new(320, 180),
            [clip], TimeSpan.Zero, 80, [track], [placement], new(1), [effect], [effectTrack]);
        try
        {
            SetClipSpeedCheckField(window, "_editor", new VideoTimelineEditor(project));
            Invoke(window, "ClearPlacementSelection");
            SetClipSpeedCheckField(window, "_selectedClip", clip.Id);
            SetClipSpeedCheckField(window, "_selectedEffectId", null);
            Invoke(window, "SyncPlacementSelection", true);
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
            await AwaitEffectsReadyAsync(window);
            var start = EffectScreenPoint(window, 80, 60);
            var gesture = Invoke(window, "CreatePlacementGesture", placement, start, -1)!;
            SetClipSpeedCheckField(window, "_placementGesture", gesture);
            SetClipSpeedCheckField(window, "_placementPrepared", true);
            Invoke(window, "UpdatePlacementGesture", EffectScreenPoint(window, 95, 70), false, false, true);
            await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
            Check(ReadInteractionPixels(window).Length > 0 && Get<Canvas>(window, "InteractionSurface").Visibility == Visibility.Visible
                && Get<FrameworkElement>(window, "CompositionFrozen").Visibility == Visibility.Collapsed,
                "효과가 있는 영상 이동이 전체 프레임 대신 영상 전용 고정 레이어를 사용했습니다.");
            var bounds = Get<VideoCanvasBounds>(window, "_effectDraftBounds");
            Check(bounds.X == 15 && bounds.Y == 10 && bounds.Width == 320 && bounds.Height == 180,
                "영상 이동 중 전체 합성의 캔버스 경계가 실제 이동을 반영하지 않았습니다.");
            var pixel = ReadInteractionPixel(window, 260, 120);
            Check(pixel[2] >= 245 && pixel[1] >= 245 && pixel[0] >= 245 && pixel[3] == 255,
                "영상 이동 중 전체 합성 픽셀에서 고정된 흰 효과가 사라졌습니다.");
            await CaptureLayoutAsync(window);
            File.Copy(Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-editor-layout.png"),
                Path.Combine(Path.GetDirectoryName(Program.Report)!, "video-effects-layout.png"), true);
            Record("실제 영상 배치 이동 중 전체 합성·흰 효과 픽셀 유지", new { bounds, bgra = pixel });
        }
        finally
        {
            Invoke(window, "CancelPlacementInteraction");
            Invoke(window, "CancelEffectInteraction");
            await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
            SetClipSpeedCheckField(window, "_editor", previousEditor);
            SetClipSpeedCheckField(window, "_selectedClip", previousClip);
            SetClipSpeedCheckField(window, "_selectedEffectId", previousEffect);
            var selected = Get<HashSet<Guid>>(window, "_selectedPlacementIds");
            selected.Clear(); selected.UnionWith(previousPlacements);
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
        }
    }

    // 도구를 선택한 뒤 실제 캔버스 제스처의 시작·이동·확정을 실행합니다.
    private static async Task<VideoEffect> DrawCanvasEffectAsync(VideoEditorWindow window, VideoEffectKind kind, Point start, Point end)
    {
        var before = Editor(window).Project.Effects.Select(effect => effect.Id).ToHashSet();
        Invoke(window, "SelectEffectTool", kind);
        Invoke(window, "BeginEffectGesture", EffectScreenPoint(window, start.X, start.Y));
        Invoke(window, "UpdateEffectGesture", EffectScreenPoint(window, end.X, end.Y), false, false);
        await CompleteCanvasEffectAsync(window);
        return Editor(window).Project.Effects.Single(effect => !before.Contains(effect.Id));
    }

    // 캔버스 효과 편집의 비동기 확정과 실제 프레임 준비를 최대 60초 동안 기다립니다.
    private static async Task CompleteCanvasEffectAsync(VideoEditorWindow window)
    {
        var session = Get<object?>(window, "_canvasInteraction");
        await ((Task)Invoke(window, "CompleteEffectGestureAsync")!).WaitAsync(TimeSpan.FromSeconds(60));
        await AwaitEffectsReadyAsync(window);
        if (session is not null)
            Check(InteractionField<System.Collections.IList>(session, "Pauses").Count == 0,
                "효과 확정 뒤 이전 조작의 공급 보류 임대가 반환되지 않았습니다.");
    }

    // 효과의 세계 좌표를 제품의 공통 화면 변환으로 환산합니다.
    private static Point EffectScreenPoint(VideoEditorWindow window, double x, double y) =>
        (Point)Invoke(window, "WorldToScreen", x, y)!;

    // 느린 초기 효과 렌더도 고정 지연 없이 실제 준비와 저장 완료를 관측합니다.
    private static async Task AwaitEffectsReadyAsync(VideoEditorWindow window)
    {
        var watch = Stopwatch.StartNew();
        while (!Get<bool>(window, "_previewReady") || Get<long>(window, "_revision") != Get<long>(window, "_savedRevision"))
        {
            CheckFocus();
            if (watch.Elapsed > TimeSpan.FromSeconds(60))
                throw new TimeoutException($"효과 프레임 준비 시간 초과: {Get<TextBlock>(window, "StatusText").Text}");
            await Task.Delay(25);
        }
    }
}

