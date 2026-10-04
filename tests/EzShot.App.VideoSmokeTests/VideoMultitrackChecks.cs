using System.Diagnostics;
using System.Reflection;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

internal sealed partial class VideoSmokeApplication
{
    // 숨김 제품 창에서 트랙 편집·재생·캐시와 패널·스냅·단축키·조각 클립보드를 검증합니다.
    private static async Task MultitrackAsync(VideoAsset[] assets)
    {
        Program.Stage = "다중 트랙 숨김 편집창";
        var window = await OpenAsync();
        try
        {
            Check(assets.Length == 3, "다중 트랙 검사는 세 종류의 원본이 필요합니다.");
            Check(Editor(window).Project.Clips.Count == 0, "다중 트랙 검사는 비어 있는 시험 프로젝트에서 시작해야 합니다.");
            foreach (var asset in assets)
            {
                await RequestAsync(window, "insert", asset.Id, TimeSpan.Zero, Editor(window).Project.Clips.Count + 1);
                if (Editor(window).Project.Clips.Count == 2) await MultitrackPlaybackAsync(window, 2);
            }
            var editor = Editor(window);
            Check(editor.Project.Tracks.Count == 3 && editor.Project.Placements.Count == 3, "새 영상이 독립 트랙과 객체를 만들지 않았습니다.");
            Check(editor.Project.Clips.All(c => c.Start == TimeSpan.Zero), "동시 삽입의 절대 시작이 다릅니다.");
            Check(editor.Duration == assets.Max(a => a.Duration) && editor.Duration == TimeSpan.FromSeconds(5), "동시 재생 길이가 원본 길이의 최댓값과 다릅니다.");
            Check(VideoTimelineLayout.GetActiveClips(editor.Project, TimeSpan.FromSeconds(1)).Count == 3, "동시에 활성인 세 클립을 찾지 못했습니다.");
            Record("독립 트랙 동시 삽입", new { tracks = 3, placements = 3, duration = editor.Duration.TotalSeconds });
            await TimelineTrackMoveAsync(window);
            await VideoAssetInsertChecksAsync(window);
            await ClipSpeedInputChecksAsync(window);

            Program.Stage = "배치 절반 크기와 음수 원점";
            var first = editor.Project.Placements[0];
            var second = editor.Project.Placements[1];
            var third = editor.Project.Placements[2];
            await MultitrackPlacementAsync(window, first with { X = 0, Y = 0 });
            await MultitrackPlacementAsync(window, second with { X = first.Width, Y = 0, Width = second.Width / 2, Height = second.Height / 2 });
            await MultitrackPlacementAsync(window, third with { X = -160, Y = -120, Width = 160, Height = 120 });
            Check(editor.Project.CanvasBounds == new VideoCanvasBounds(-160, -120, 1228, 480), "50% 배치와 음수 객체의 전체 경계가 다릅니다.");
            var expanded = editor.Project.CanvasBounds;
            var secondHalf = editor.Project.Placements.Single(p => p.Id == second.Id);
            await MultitrackPlacementAsync(window, secondHalf with { X = 100 });
            Check(editor.Project.CanvasBounds == new VideoCanvasBounds(-160, -120, 800, 480), "안쪽 이동 후 캔버스가 축소되지 않았습니다.");
            await ButtonEditAsync(window, "Undo_Click", 3);
            Check(editor.Project.CanvasBounds == expanded, "실행 취소가 전체 캔버스를 복구하지 못했습니다.");
            await ButtonEditAsync(window, "Redo_Click", 3);
            Check(editor.Project.CanvasBounds.Width == 800 && editor.Project.Placements[0] == (first with { X = 0, Y = 0 }), "다시 실행이 다른 객체의 세계 좌표를 변경했습니다.");
            var thirdClip = editor.Project.Clips.Single(c => c.PlacementId == third.Id);
            await MultitrackCommitAsync(window, editor.Remove(thirdClip.Id));
            Check(editor.Project.CanvasBounds == new VideoCanvasBounds(0, 0, 640, 360), "외곽 객체 삭제 후 캔버스가 줄어들지 않았습니다.");
            await ButtonEditAsync(window, "Undo_Click", 3);
            Check(editor.Project.CanvasBounds == new VideoCanvasBounds(-160, -120, 800, 480), "삭제 취소가 객체와 음수 원점을 복구하지 못했습니다.");
            Record("배치 크기·음수 좌표·자동 축소·이력", new { expanded, contracted = editor.Project.CanvasBounds });

            MultitrackTransformChecks(window);
            MultitrackPanChecks(window);
            MultitrackSnapChecks(window);
            await MultitrackResizeChecksAsync(window);
            await VideoCropChecksAsync(window);
            await VideoGroupSelectionChecksAsync(window);
            await VideoPreviewStartupChecksAsync(window);
            await VideoPreviewQualityChecksAsync(window);
            await VideoPreviewFrameRateChecksAsync(window);
            await VideoCacheIndicatorChecksAsync(window);
            await VideoMemoryBudgetChecksAsync(window);
            TimelineWaveformChecks(window);
            TimelineEffectsChecks(window);
            await VideoEffectsCanvasChecksAsync(window);
            await MultitrackFrozenFramesAsync(window);
            Program.Stage = "선택 클립 분할과 트랙 설정";
            var splitClip = editor.Project.Clips[1];
            var stableBounds = editor.Project.CanvasBounds;
            await RequestAsync(window, "split", splitClip.Id, TimeSpan.FromSeconds(2), 4);
            var pieces = editor.Project.Clips.Where(c => c.TrackId == splitClip.TrackId).ToArray();
            Check(pieces.Length == 2 && pieces.All(c => c.PlacementId == splitClip.PlacementId), "분할 조각이 화면 객체를 공유하지 않습니다.");
            Check(editor.Project.Placements.Count == 3 && editor.Project.CanvasBounds == stableBounds && editor.Duration == TimeSpan.FromSeconds(5), "분할이 해상도나 총 길이를 변경했습니다.");
            await MultitrackCommitAsync(window, editor.SetTrackMuted(splitClip.TrackId, true));
            await MultitrackCommitAsync(window, editor.ReorderTrack(splitClip.TrackId, 0));
            Check(editor.Project.Tracks[0].Id == splitClip.TrackId && editor.Project.Tracks[0].IsMuted, "트랙 순서 또는 음소거가 적용되지 않았습니다.");
            Check(editor.Project.CanvasBounds == stableBounds, "트랙 순서 또는 음소거가 해상도를 변경했습니다.");
            var canonical = editor.Project;
            for (var count = 5; count <= 9; count++)
            {
                await RequestAsync(window, "insert", assets[(count - 5) % assets.Length].Id, TimeSpan.Zero, count);
                if (count == 5) await MultitrackPlaybackAsync(window, 4);
            }
            await MultitrackPlaybackAsync(window, 8);
            for (var count = 8; count >= 4; count--) await ButtonEditAsync(window, "Undo_Click", count);
            Check(editor.Project.Clips.SequenceEqual(canonical.Clips) && editor.Project.Placements.SequenceEqual(canonical.Placements), "8개 재생 검사 후 기준 편집본 복구에 실패했습니다.");
            foreach (var speed in new[] { .5, 1.37, 2, 1 })
            {
                // 제거된 전체 배속 UI 대신 기존 저장 데이터의 배속을 직접 적용해 호환성을 확인합니다.
                await InvokeTask(window, "CommitChangeAsync", editor.SetSettings(editor.Project.Settings with { PlaybackSpeed = speed }));
                await UntilAsync(() => Get<bool>(window, "_previewReady") && Math.Abs(Player(window).PlaybackSession.NaturalDuration.TotalSeconds - 5 / speed) < .05, window);
                Check(Player(window).PlaybackSession.PlaybackRate == 1, "미리보기 배속이 중복 적용됐습니다.");
                await SeekAsync(window, TimeSpan.FromSeconds(.6 / speed));
                Record("출력 시간축 배속·탐색", new { speed, duration = Player(window).PlaybackSession.NaturalDuration.TotalSeconds });
            }

            Check(editor.Project.CompositionView == new VideoCompositionView(.25, 70, 40), "편집과 실행 취소가 화면 보기 상태를 변경했습니다.");
            Program.Stage = "다중 트랙 저장 일치";
            var saved = await new VideoProjectStore(Path.Combine(Program.Workspace, "current-project.json")).LoadAsync().WaitAsync(Timeout);
            Check(saved is not null && saved.Clips.SequenceEqual(editor.Project.Clips) && saved.Tracks.SequenceEqual(editor.Project.Tracks) &&
                saved.Placements.SequenceEqual(editor.Project.Placements) && saved.CompositionView == editor.Project.CompositionView, "다중 트랙 자동 저장과 현재 편집본이 다릅니다.");
            Check(Get<VideoTimelineProject>(Get<VideoTimelineControl>(window, "Timeline"), "_project").Clips.SequenceEqual(editor.Project.Clips), "타임라인 표시와 편집 모델이 다릅니다.");
            Check(assets.All(a => File.Exists(a.VideoPath)), "다중 트랙 편집이 원본을 제거했습니다.");
            Check(!window.AppWindow.IsVisible, "다중 트랙 검사 창이 표시됐습니다.");
            Record("다중 트랙 자동 저장·원본 보존", new { clips = saved!.Clips.Count, tracks = saved.Tracks.Count, placements = saved.Placements.Count, saved.CanvasBounds });
            typeof(VideoEditorWindow).GetField("_selectedClip", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, editor.Project.Clips[0].Id);
            Invoke(window, "RefreshComposition");
            await PanelLayoutAsync(window);
            await TimelineTimeSnappingAsync(window);
            await VideoShortcutsAsync(window);
            await VideoTimelineClipboardChecksAsync(window, assets[2]);
            await CaptureLayoutAsync(window);
        }
        finally { await CloseAsync(window); await VideoMemoryBudgetClosedChecksAsync(window); }
    }

    // 제품 배치 확정 경로가 저장과 합성 준비를 완료할 때까지 기다립니다.
    private static async Task MultitrackPlacementAsync(VideoEditorWindow window, VideoPlacement placement)
    {
        await InvokeTask(window, "ApplyPlacementAsync", placement);
        await UntilAsync(() => Get<bool>(window, "_previewReady") && Get<long>(window, "_savedRevision") == Get<long>(window, "_revision"), window);
        Check(Editor(window).Project.Placements.Single(p => p.Id == placement.Id) == placement, "배치 확정이 모델에 반영되지 않았습니다.");
    }

    // 모델 명령을 실제 앱의 저장 및 미리보기 갱신 경로에 연결합니다.
    private static async Task MultitrackCommitAsync(VideoEditorWindow window, bool changed)
    {
        Check(changed, "검사 대상 편집 명령이 변경을 만들지 않았습니다.");
        await InvokeTask(window, "CommitChangeAsync", changed);
        await UntilAsync(() => Get<bool>(window, "_previewReady") && Get<long>(window, "_savedRevision") == Get<long>(window, "_revision"), window);
    }

    // 숨김 플레이어의 동시 클립 수별 실제 탐색 완료와 재생 위치 진행을 확인합니다.
    private static async Task MultitrackPlaybackAsync(VideoEditorWindow window, int count)
    {
        Program.Stage = $"다중 트랙 {count}개 재생과 탐색";
        Check(Editor(window).Project.Tracks.Count == count, "동시 재생 검사 트랙 개수가 다릅니다.");
        await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
        Check(Math.Abs(Player(window).PlaybackSession.NaturalDuration.TotalSeconds - Editor(window).Duration.TotalSeconds) < .1, "실제 미리보기 길이가 프로젝트와 다릅니다.");
        await SeekAsync(window, TimeSpan.FromSeconds(.4));
        var before = Editor(window).Project.Playhead;
        Invoke(window, "StartPreparedPlayback");
        try { await UntilAsync(() => Player(window).PlaybackSession.Position > before + TimeSpan.FromSeconds(.15), window); }
        finally { Player(window).Pause(); }
        await SeekAsync(window, TimeSpan.FromSeconds(3.2));
        await SeekAsync(window, TimeSpan.FromSeconds(.75));
        Record("다중 트랙 실제 탐색·재생 위치 진행", new { clips = Editor(window).Project.Clips.Count, tracks = count, duration = Player(window).PlaybackSession.NaturalDuration.TotalSeconds });
    }

    // 실제 세계 좌표 변환과 수정키 수식 및 천 회 변환 지연을 확인합니다.
    private static void MultitrackTransformChecks(VideoEditorWindow window)
    {
        Program.Stage = "화면 좌표·비율·중심 변환";
        var editor = Editor(window);
        var timelineZoom = editor.Project.PixelsPerSecond;
        var view = new VideoCompositionView(.25, 70, 40);
        editor.SetCompositionView(view);
        Invoke(window, "RefreshComposition");
        typeof(VideoEditorWindow).GetField("_panView", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, view);
        editor.SetCompositionView(view with { OffsetX = 500 });
        Invoke(window, "CancelPlacementInteraction");
        Check(editor.Project.CompositionView == view, "화면 이동 취소가 원래 보기를 복원하지 않았습니다.");
        var screen = (Point)Invoke(window, "WorldToScreen", -160d, 80d)!;
        Check(screen == new Point(30, 60), "25% 보기의 세계 좌표 변환이 다릅니다.");
        var world = (Point)Invoke(window, "ScreenToWorld", screen)!;
        Check(world == new Point(-160, 80), "화면 좌표 역변환이 다릅니다.");
        Invoke(window, "ZoomComposition", 2d, screen);
        Check((Point)Invoke(window, "ScreenToWorld", screen)! == world, "보기 확대가 포인터 아래 세계 좌표를 변경했습니다.");
        Check(editor.Project.PixelsPerSecond == timelineZoom, "화면 확대가 시간축 배율을 변경했습니다.");
        editor.SetCompositionView(view);
        Invoke(window, "RefreshComposition");
        var transform = typeof(VideoEditorWindow).GetMethod("TransformPlacement", BindingFlags.Static | BindingFlags.NonPublic)!;
        var original = new VideoPlacement(Guid.NewGuid(), 10, 20, 200, 100);
        var moved = TransformSmokePlacement(transform, original, -1, 20 / .25, 10 / .25, false, false);
        Check(moved.X == 90 && moved.Y == 60, "25% 보기 드래그 이동량이 영상 픽셀과 다릅니다.");
        var axis = TransformSmokePlacement(transform, original, -1, 80, 40, true, false);
        Check(axis.X == 90 && axis.Y == 20, "Shift 이동의 축 고정이 다릅니다.");
        var resized = TransformSmokePlacement(transform, original, 3, 40, 5, false, false);
        Check(resized.Width == 240 && resized.Height == 120, "기본 비율 고정이 다릅니다.");
        var centered = TransformSmokePlacement(transform, original, 3, 25, 0, false, true);
        Check(centered.Width == 250 && centered.Height == 125 && centered.X == -15 && centered.Y == 7.5, "Alt 중심 크기 변경이 다릅니다.");
        var unlocked = original with { PreserveAspect = false };
        var free = TransformSmokePlacement(transform, unlocked, 3, 40, 5, false, false);
        Check(free.Width == 240 && free.Height == 105, "비율 해제 상태의 독립 크기 변경이 다릅니다.");
        var shift = TransformSmokePlacement(transform, unlocked, 3, 40, 5, true, false);
        Check(shift.Width == 240 && shift.Height == 120, "Shift 임시 비율 고정이 다릅니다.");
        var samples = new double[1000];
        for (var i = 0; i < samples.Length; i++)
        {
            var start = Stopwatch.GetTimestamp();
            _ = TransformSmokePlacement(transform, original, i % 4, i % 30, i % 20, i % 2 == 0, i % 3 == 0);
            samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        Array.Sort(samples);
        Record("좌표·Shift·Alt·비율 변환", new { view, cases = 8, iterations = samples.Length, p95Milliseconds = samples[949] });
    }

    // 제품의 정적 배치 수식을 반사 호출하여 포인터 처리와 동일한 계산을 사용합니다.
    private static VideoPlacement TransformSmokePlacement(MethodInfo method, VideoPlacement original, int corner, double dx, double dy, bool shift, bool centered) =>
        (VideoPlacement)method.Invoke(null, [original, corner, dx, dy, shift, centered])!;

    // 확대·축소한 숨김 창에서 바깥 여백 이동과 영상·손잡이 우선순위 및 취소를 검증합니다.
    private static void MultitrackPanChecks(VideoEditorWindow window)
    {
        Program.Stage = "캔버스 밖 왼쪽 드래그 화면 이동";
        var editor = Editor(window);
        var original = editor.Project;
        var selectedField = typeof(VideoEditorWindow).GetField("_selectedClip", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var originalSelection = selectedField.GetValue(window);
        var clip = VideoTimelineLayout.GetActiveClips(original, original.Playhead).First();
        selectedField.SetValue(window, clip.Id);
        try
        {
            foreach (var zoom in new[] { .25, 2 })
            {
                var view = new VideoCompositionView(zoom, 70, 40);
                editor.SetCompositionView(view);
                Invoke(window, "RefreshComposition");
                var bounds = editor.Project.CanvasBounds;
                var center = new Point(bounds.X + bounds.Width / 2d, bounds.Y + bounds.Height / 2d);
                var outside = new[] { new Point(bounds.X - 80, center.Y), new Point(bounds.X + bounds.Width + 80, center.Y),
                    new Point(center.X, bounds.Y - 80), new Point(center.X, bounds.Y + bounds.Height + 80) };
                foreach (var world in outside)
                {
                    var start = (Point)Invoke(window, "WorldToScreen", world.X, world.Y)!;
                    Check((bool)Invoke(window, "TryBeginCompositionPan", start, true, false)!, "캔버스 바깥 왼쪽 드래그가 화면 이동으로 시작되지 않았습니다.");
                    Check((bool)Invoke(window, "UpdateCompositionPan", new Point(start.X + 60, start.Y - 30))!, "화면 이동 상태가 이어지지 않았습니다.");
                    Check(editor.Project.CompositionView == (view with { OffsetX = 130, OffsetY = 10 }), "화면 이동량에 영상 배율이 중복 적용됐습니다.");
                    Invoke(window, "ZoomComposition", 2d, start);
                    Check(editor.Project.CompositionView.Zoom == zoom, "드래그 중 휠 확대가 보기 배율을 바꿨습니다.");
                    Check(editor.Project.CanvasBounds == original.CanvasBounds && editor.Project.Placements.SequenceEqual(original.Placements), "화면 이동이 영상 좌표나 해상도를 바꿨습니다.");
                    Check(Equals(selectedField.GetValue(window), clip.Id), "화면 이동이 선택 영상을 해제했습니다.");
                    Invoke(window, "CancelPlacementInteraction");
                    Check(editor.Project.CompositionView == view, "화면 이동 취소가 원래 보기를 복구하지 못했습니다.");
                }
                var inside = (Point)Invoke(window, "WorldToScreen", center.X, center.Y)!;
                Check(!(bool)Invoke(window, "TryBeginCompositionPan", inside, true, false)!, "캔버스 안 왼쪽 클릭이 화면 이동으로 처리됐습니다.");
                Check(!(bool)Invoke(window, "TryBeginCompositionPan", new Point(-100, -100), false, false)!, "오른쪽 클릭이 화면 이동으로 처리됐습니다.");
                var selected = original.Placements.Single(p => p.Id == clip.PlacementId);
                var corner = (Point)Invoke(window, "WorldToScreen", selected.X + selected.Width, selected.Y + selected.Height)!;
                Check(!(bool)Invoke(window, "TryBeginCompositionPan", new Point(corner.X + 4, corner.Y + 4), true, false)!, "캔버스 밖 모서리 손잡이보다 화면 이동이 우선됐습니다.");
                Check((bool)Invoke(window, "TryBeginCompositionPan", inside, false, true)!, "기존 중앙 버튼 화면 이동이 차단됐습니다.");
                Invoke(window, "CancelPlacementInteraction");
            }
            Record("바깥 여백 이동·손잡이 우선·취소", new { zooms = new[] { .25, 2 }, sides = 4, movement = new { x = 60, y = -30 } });
        }
        finally
        {
            Invoke(window, "CancelPlacementInteraction");
            editor.SetCompositionView(original.CompositionView);
            selectedField.SetValue(window, originalSelection);
            Invoke(window, "RefreshComposition");
        }
    }

    // 숨김 편집창의 실제 이동 경로에서 흡착·안내선·임시 해제·축 고정·취소를 확인합니다.
    private static void MultitrackSnapChecks(VideoEditorWindow window)
    {
        Program.Stage = "영상 공간 정렬 스냅";
        var originalEditor = Editor(window);
        var selectedField = typeof(VideoEditorWindow).GetField("_selectedClip", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var originalSelection = selectedField.GetValue(window);
        var editorField = typeof(VideoEditorWindow).GetField("_editor", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var gestureField = typeof(VideoEditorWindow).GetField("_placementGesture", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var gestureType = typeof(VideoEditorWindow).GetNestedType("PlacementGesture", BindingFlags.NonPublic)!;
        var editor = new VideoTimelineEditor(VideoTimelineProject.Create());
        var assetId = originalEditor.Project.Clips.First().AssetId;
        editor.Insert(assetId, TimeSpan.FromSeconds(5), TimeSpan.Zero, 200, 100, 100, 100);
        editor.Insert(assetId, TimeSpan.FromSeconds(5), TimeSpan.Zero, 80, 40, 600, 500);
        editor.SetCompositionView(new(.25, 70, 40));
        var selected = editor.Project.Placements[^1];
        var project = editor.Project;
        try
        {
            editorField.SetValue(window, editor);
            selectedField.SetValue(window, project.Clips[^1].Id);
            Invoke(window, "SyncPlacementSelection", true);
            var gesture = Invoke(window, "CreatePlacementGesture", selected, new Point(0, 0), -1)!;
            gestureField.SetValue(window, gesture);
            Invoke(window, "UpdatePlacementGesture", new Point(-124, -99), false, false, false);
            var current = (VideoPlacement)gestureType.GetProperty("Current")!.GetValue(gesture)!;
            Check(current.X == 100 && current.Y == 100, "25% 보기에서 두 축 정렬이 적용되지 않았습니다.");
            var guides = Get<Canvas>(window, "CompositionGuides").Children.OfType<Microsoft.UI.Xaml.Shapes.Line>()
                .Where(line => Equals(line.Tag, "PlacementSnapGuide")).ToArray();
            Check(guides.Length == 2 && guides.Any(line => line.X1 == 95 && line.X2 == 95) &&
                guides.Any(line => line.Y1 == 65 && line.Y2 == 65), "스냅 안내선이 화면 좌표와 일치하지 않습니다.");
            Invoke(window, "UpdatePlacementGesture", new Point(-124, -99), false, false, true);
            current = (VideoPlacement)gestureType.GetProperty("Current")!.GetValue(gesture)!;
            Check(current.X == 104 && current.Y == 104, "Ctrl 임시 해제가 원시 드래그 위치를 보존하지 않습니다.");
            Check(!Get<Canvas>(window, "CompositionGuides").Children.OfType<Microsoft.UI.Xaml.Shapes.Line>().Any(), "스냅 해제 뒤 안내선이 남았습니다.");
            Invoke(window, "UpdatePlacementGesture", new Point(-124, -99), true, false, false);
            current = (VideoPlacement)gestureType.GetProperty("Current")!.GetValue(gesture)!;
            Check(current.X == 100 && current.Y == 500, "스냅이 Shift 축 고정을 변경했습니다.");
            Check(ReferenceEquals(editor.Project, project), "스냅 미리보기가 편집 이력이나 캔버스를 확정했습니다.");
            Invoke(window, "CancelPlacementInteraction");
            Check(gestureField.GetValue(window) is null && !Get<Canvas>(window, "CompositionGuides").Children.OfType<Microsoft.UI.Xaml.Shapes.Line>().Any(),
                "드래그 취소 뒤 스냅 상태가 남았습니다.");
            Record("공간 스냅·안내선·Ctrl·Shift·취소", new { zoom = .25, guides = 2, cases = 7 });
        }
        finally
        {
            Invoke(window, "CancelPlacementInteraction");
            editorField.SetValue(window, originalEditor);
            selectedField.SetValue(window, originalSelection);
            Invoke(window, "RefreshComposition");
        }
    }

    // 실제 선택 제스처가 합성 타일을 준비하고 취소 시 세션 자원을 해제하는지 검증합니다.
    private static async Task MultitrackFrozenFramesAsync(VideoEditorWindow window)
    {
        Program.Stage = "다중 트랙 드래그 정지 프레임 준비";
        await SeekAsync(window, TimeSpan.FromSeconds(1));
        typeof(VideoEditorWindow).GetField("_selectedClip", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, Editor(window).Project.Clips[0].Id);
        Invoke(window, "SyncPlacementSelection", true);
        var gesture = Invoke(window, "CreatePlacementGesture", Editor(window).Project.Placements[0], new Point(0, 0), -1)!;
        typeof(VideoEditorWindow).GetField("_placementGesture", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, gesture);
        var started = Stopwatch.GetTimestamp();
        object? session = null;
        try
        {
            await InvokeTask(window, "PreparePlacementFramesAsync", gesture);
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            await Get<Task>(window, "_effectDraftTask").WaitAsync(TimeSpan.FromSeconds(60));
            session = Get<object>(window, "_canvasInteraction");
            var pixels = ReadInteractionPixels(window);
            Check(pixels.Length > 0 && pixels.Where((_, index) => index % 4 == 3).Any(alpha => alpha == 255),
                "다중 영상 조작의 실제 합성 타일이 준비되지 않았습니다.");
            Record("다중 영상 실제 합성 타일 준비", new { bytes = pixels.Length, milliseconds = elapsed });
        }
        finally { Invoke(window, "CancelPlacementInteraction"); }
        await CheckInteractionReleasedAsync(window, session);
        Check(Editor(window).Project.CompositionView == new VideoCompositionView(.25, 70, 40), "정지 프레임 준비가 사용자 보기 배율을 변경했습니다.");
    }
}
