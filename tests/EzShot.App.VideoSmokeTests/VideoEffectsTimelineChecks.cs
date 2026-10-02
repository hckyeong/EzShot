using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

internal sealed partial class VideoSmokeApplication
{
    // 축소된 효과 행의 표시와 실제 입력 경로를 숨김 창에서 검증하고 프로젝트를 복원합니다.
    private static void TimelineEffectsChecks(VideoEditorWindow window)
    {
        var timeline = Get<VideoTimelineControl>(window, "Timeline");
        var original = Editor(window).Project;
        var previousSnap = timeline.SnapEnabled;
        var previousCollapsed = timeline.EffectsCollapsed;
        var lower = new VideoEffectTrack(Guid.NewGuid(), "아래 효과");
        var upper = new VideoEffectTrack(Guid.NewGuid(), "위 효과", false);
        var effect = new VideoEffect(Guid.NewGuid(), lower.Id, VideoEffectKind.Text,
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), 0, 0, 100, 60, new(Text: "긴 전체 효과 이름\n둘째 줄"));
        var shortEffect = effect with { Id = Guid.NewGuid(), TrackId = upper.Id, Kind = VideoEffectKind.Mosaic,
            Start = TimeSpan.FromSeconds(4), End = TimeSpan.FromSeconds(4.01) };
        var project = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion,
            new(PlaybackSpeed: 2), [], TimeSpan.Zero, 80, effects: [effect, shortEffect], effectTracks: [lower, upper]);
        try
        {
            timeline.SetProject(project, null);
            timeline.EffectsCollapsed = false;
            timeline.SetSelectedEffectId(effect.Id);
            var rows = Get<VideoTimelineRows>(timeline, "_rows");
            Check(rows.EffectCount == 2 && rows.Count == 2 && rows.Height == 56, "효과 혼합 행의 높이가 다릅니다.");
            var visuals = Get<Canvas>(timeline, "_visuals");
            var effectLabel = visuals.Children.OfType<TextBlock>().Single(label => label.Text.Contains("긴 전체 효과 이름"));
            effectLabel.Measure(new Size(effectLabel.Width, double.PositiveInfinity));
            Check(effectLabel.MaxLines == 1 && effectLabel.FontSize == 11 && effectLabel.DesiredSize.Height <= 20,
                "여러 줄 텍스트의 효과 이름이 작은 행 밖으로 표시됩니다.");
            Check(!visuals.Children.OfType<TextBlock>().Any(text => text.Text.Contains("끌어 놓으세요")), "효과 전용 프로젝트에 빈 영상 안내가 남았습니다.");
            Check(visuals.Children.OfType<Rectangle>().Any(rect => rect.Height == 20 && Math.Abs(rect.Width - .8) < .001),
                "짧은 효과 막대의 시간 폭을 확대했습니다.");
            Check(Invoke(timeline, "HitClip", 1.5d, 28 + 28 + 10d) is ValueTuple<VideoTimelineClip?, double> hit && hit.Item1 is null,
                "효과 행을 영상 클립으로 선택했습니다.");
            Check((VideoEffect?)Invoke(timeline, "HitEffect", 4.02d, 38d, true) == shortEffect,
                "짧은 효과의 같은 행 클릭 보완이 누락되었습니다.");
            timeline.SnapEnabled = true;
            Check((TimeSpan)Invoke(timeline, "ResolveSeekTime", 3.04d)! == effect.End,
                "재생 선 탐색이 효과 끝에 스냅되지 않았습니다.");
            Check((TimeSpan)Invoke(timeline, "ResolveTimeBoundary", 3.04d)! == effect.End,
                "컷 안내가 효과 경계에 스냅되지 않았습니다.");
            Check((TimeSpan)Invoke(timeline, "ResolveTimeBoundary", 4.51d)! == TimeSpan.FromSeconds(4.51)
                && (TimeSpan)Invoke(timeline, "ResolveSeekTime", 4.51d)! == shortEffect.End,
                "효과 끝 뒤의 컷 안내 시각과 실제 탐색 제한을 구분하지 않았습니다.");
            timeline.SetPlayhead(TimeSpan.FromSeconds(2.123));
            var cut = (VideoTimelineRequest)Invoke(timeline, "ResolveEffectRazorRequest", effect, 2.16d)!;
            Check(cut.Action == "effect-split" && cut.Time == timeline.Playhead && cut.PreserveTime,
                "효과 컷이 현재 시각을 보존하지 않았습니다.");
            timeline.SnapEnabled = false;
            var request = EffectMoveRequest(timeline, effect, 5, 28 + 18);
            Check(request is { Action: "effect-move", TargetTrackId: not null } && request.TargetTrackId == upper.Id
                && request.Time == TimeSpan.FromSeconds(5), "효과 이동이 트랙이나 절대 시각을 보존하지 않았습니다.");
            request = EffectMoveRequest(timeline, effect, 5, 28 + 28);
            Check(request?.LayerIndex == 0 && request.TargetTrackId is null, "효과 새 레이어 위치에 원본 단독 트랙 제거를 반영하지 않았습니다.");
            Check(EffectMoveRequest(timeline, effect, 5, 28 + 90)?.LayerIndex == 0, "효과를 맨 아래 레이어로 이동하지 못했습니다.");
            timeline.CancelInteraction();
            timeline.ToggleEffectsCollapsed();
            Check(Get<VideoTimelineRows>(timeline, "_rows").Items is [{ Kind: VideoTimelineRowKind.EffectSummary }], "효과 접기가 한 줄 요약으로 표시되지 않았습니다.");
            Check(visuals.Children.OfType<Rectangle>().Any(rect => rect.Height == 20 && Math.Abs(rect.Width - .8) < .001),
                "접힌 효과 요약에서 짧은 시간 구간을 잃었습니다.");
            Check(visuals.Children.OfType<Rectangle>().Any(rect => rect.StrokeThickness == 2), "접힌 요약에서 효과 선택 표시를 잃었습니다.");
            CheckMixedTimelineRows(timeline, original, effect, shortEffect, lower, upper);
            Record("효과 작은 행·짧은 막대·절대 시각·컷 스냅·트랙 분리", new { verified = true });
        }
        finally
        {
            timeline.CancelInteraction();
            timeline.SetSelectedEffectId(null);
            timeline.SetProject(original, Get<Guid?>(window, "_selectedClip"));
            timeline.EffectsCollapsed = previousCollapsed;
            timeline.SnapEnabled = previousSnap;
        }
    }

    // 작은 효과 행의 혼합 순서·시간 집계·더블클릭 접기와 드롭을 검증합니다.
    private static void CheckMixedTimelineRows(VideoTimelineControl timeline, VideoTimelineProject original,
        VideoEffect effect, VideoEffect shortEffect, VideoEffectTrack lower, VideoEffectTrack upper)
    {
        timeline.CancelInteraction();
        timeline.EffectsCollapsed = false;
        var clip = original.Clips[0];
        var track = original.Tracks.Single(item => item.Id == clip.TrackId);
        var overlap = effect with { Id = Guid.NewGuid(), TrackId = upper.Id, Start = TimeSpan.FromSeconds(1.5), End = TimeSpan.FromSeconds(2.5) };
        var project = new VideoTimelineProject(Guid.NewGuid(), original.SchemaVersion, original.Settings, [clip], TimeSpan.Zero, 80,
            [track], [original.Placements.Single(item => item.Id == clip.PlacementId)], effects: [effect, shortEffect, overlap],
            effectTracks: [lower, upper], layerOrder: [lower.Id, track.Id, upper.Id]);
        timeline.SetProject(project, clip.Id);
        var rows = Get<VideoTimelineRows>(timeline, "_rows");
        Check(rows.Items.Select(item => item.TrackId).SequenceEqual(new[] { upper.Id, track.Id, lower.Id }),
            "화면 행 순서가 영상과 효과의 글로벌 레이어 순서를 따르지 않습니다.");
        Check((VideoEffect?)Invoke(timeline, "HitEffect", 2d, 28 + rows.Top(1) + 15, false) is null,
            "혼합 영상 행에서 효과를 선택했습니다.");
        var request = EffectMoveRequest(timeline, effect, 5, 28 + rows.Top(1) + 15);
        Check(request?.LayerIndex == 1 && request.TargetTrackId is null, "영상 행 상단으로 효과를 올릴 글로벌 위치가 다릅니다.");
        request = EffectMoveRequest(timeline, effect, 5, 28 + rows.Top(2) - 15);
        Check(request?.LayerIndex == 0, "영상 행 아래로 효과를 내릴 글로벌 위치가 다릅니다.");
        timeline.CancelInteraction();
        var videoRequest = TrackMoveRequest(timeline, clip, 5, 28 + 10);
        Check(videoRequest.LayerIndex == 2 && videoRequest.TargetTrackId is null,
            "영상 클립을 효과보다 위로 이동할 때 글로벌 레이어 위치가 다릅니다.");
        timeline.CancelInteraction();
        var scroll = Get<ScrollViewer>(timeline, "_scroll");
        SetTrackMoveField(timeline, "_pressedTrack", track.Id);
        SetTrackMoveField(timeline, "_operation", "reorder-layer");
        SetTrackMoveField(timeline, "_dragging", true);
        SetTrackMoveField(timeline, "_pointerPoint", new Point(50, 28 - scroll.VerticalOffset));
        Invoke(timeline, "UpdateDragTarget");
        var reorder = (VideoTimelineRequest)Invoke(timeline, "CreateLayerReorderRequest")!;
        Check(reorder.Action == "reorder-layer" && reorder.Id == track.Id && reorder.LayerIndex == 2,
            "영상 헤더가 효과를 넘어 글로벌 레이어 순서를 바꾸지 못했습니다.");
        timeline.CancelInteraction();
        timeline.EffectsCollapsed = true;
        rows = Get<VideoTimelineRows>(timeline, "_rows");
        Check(rows.Count == 2 && rows.Items[0].Kind == VideoTimelineRowKind.EffectSummary && rows.Items[1].TrackId == track.Id,
            "혼합 레이어의 효과 요약이 한 줄로 모이지 않았습니다.");
        Check(Get<Canvas>(timeline, "_visuals").Children.OfType<TextBlock>().Any(label => label.Text == "2개"),
            "효과 요약에 시간 구간별 겹침 수가 표시되지 않았습니다.");
        Check(project.LayerOrder.SequenceEqual(new[] { lower.Id, track.Id, upper.Id }), "접기가 실제 합성 순서를 바꿨습니다.");
        SetTrackMoveField(timeline, "_pressPoint", new Point(140, 28 + 10 - scroll.VerticalOffset - 7));
        _ = TrackMoveRequest(timeline, clip, 5, 28 + 10);
        Check(!timeline.EffectsCollapsed && Get<VideoTimelineRows>(timeline, "_rows").Count == 3,
            "접힌 요약에서 순서 드래그를 시작해도 실제 레이어를 펼치지 않았습니다.");
        timeline.CancelInteraction();
        CheckCollapsedHorizontalDrag(timeline, project, clip, lower.Id, upper.Id);
        CheckEffectDoubleTap(timeline, project, effect);
        Record("혼합 레이어 행·종류를 넘는 이동·헤더 재정렬·효과 요약 시간 유지", new { layerCount = 3 });
    }

    // 왼쪽 이름의 접기·펼치기와 막대·고정 눈금·표시 토글·드래그 제외를 확인합니다.
    private static void CheckEffectDoubleTap(VideoTimelineControl timeline, VideoTimelineProject project, VideoEffect effect)
    {
        var previousRazor = timeline.RazorMode;
        try
        {
            timeline.CancelInteraction();
            timeline.SetProject(project, project.Clips[0].Id);
            timeline.EffectsCollapsed = false;
            timeline.RazorMode = false;
            timeline.SetSelectedEffectId(effect.Id);
            var rows = Get<VideoTimelineRows>(timeline, "_rows");
            var contentPoint = new Point(340, 28 + rows.Top(rows.FindTrack(effect.TrackId)) + 10);
            var viewportPoint = new Point(180, 38);
            var headerPoint = new Point(50, 38);
            Check(!(bool)Invoke(timeline, "TryToggleEffectsAt", contentPoint, viewportPoint)!,
                "효과 막대 더블클릭이 레이어를 접었습니다.");
            Check(!(bool)Invoke(timeline, "TryToggleEffectsAt", contentPoint, new Point(180, 10))!,
                "세로 스크롤 뒤 고정 눈금을 효과 행으로 잘못 판정해 접었습니다.");
            Check(!(bool)Invoke(timeline, "TryToggleEffectsAt", contentPoint, new Point(120, 38))!,
                "효과 표시 토글의 더블클릭이 레이어를 접었습니다.");
            var videoPoint = new Point(340, 28 + rows.Top(rows.FindTrack(project.Clips[0].TrackId)) + 10);
            Check(!(bool)Invoke(timeline, "TryToggleEffectsAt", videoPoint, headerPoint)!,
                "영상 행 더블클릭이 효과 레이어를 접었습니다.");
            timeline.RazorMode = true;
            Check(!(bool)Invoke(timeline, "TryToggleEffectsAt", contentPoint, viewportPoint)!,
                "효과 컷 도중 더블클릭 접기가 개입했습니다.");
            timeline.RazorMode = false;
            SetTrackMoveField(timeline, "_dragging", true);
            Check(!(bool)Invoke(timeline, "TryToggleEffectsAt", contentPoint, headerPoint)!,
                "드래그 중 더블클릭 접기가 개입했습니다.");
            timeline.CancelInteraction();
            timeline.BeginAssetDrag(project.Clips[0].AssetId, TimeSpan.FromSeconds(1));
            Check(!(bool)Invoke(timeline, "TryToggleEffectsAt", contentPoint, headerPoint)!,
                "소스 삽입 중 더블클릭 접기가 개입했습니다.");
            timeline.CancelInteraction();
            SetTrackMoveField(timeline, "_pressedEffect", effect);
            SetTrackMoveField(timeline, "_operation", "effect-move");
            Check((bool)Invoke(timeline, "TryToggleEffectsAt", contentPoint, headerPoint)!
                && timeline.EffectsCollapsed && !timeline.IsInteracting
                && Get<Guid?>(timeline, "_selectedEffect") == effect.Id,
                "두 번째 클릭의 이동 준비를 정리하고 선택을 유지한 채 효과를 접지 못했습니다.");
            rows = Get<VideoTimelineRows>(timeline, "_rows");
            var summary = new Point(340, 28 + rows.Top(0) + 10);
            Check(!(bool)Invoke(timeline, "TryToggleEffectsAt", summary, viewportPoint)! && timeline.EffectsCollapsed,
                "접힌 요약 막대 더블클릭이 레이어를 펼쳤습니다.");
            Check((bool)Invoke(timeline, "TryToggleEffectsAt", summary, headerPoint)!
                && !timeline.EffectsCollapsed && Get<VideoTimelineRows>(timeline, "_rows").Count == 3,
                "요약 줄 더블클릭이 혼합 효과 레이어를 다시 펼치지 못했습니다.");
            SetTrackMoveField(timeline, "_pressedTrack", effect.TrackId);
            SetTrackMoveField(timeline, "_operation", "reorder-layer");
            Check((bool)Invoke(timeline, "TryToggleEffectsAt", contentPoint, new Point(50, 38))!
                && timeline.EffectsCollapsed && !timeline.IsInteracting,
                "효과 이름 더블클릭이 재정렬 준비를 취소하고 접지 못했습니다.");
            Check(ReferenceEquals(Get<VideoTimelineProject>(timeline, "_project"), project),
                "더블클릭 접기가 효과 시각·모양·레이어 순서 데이터를 변경했습니다.");
            Record("효과 이름만 더블클릭 접기·요약 이름 펼치기·막대/컷/표시/드래그 제외", new { verified = true });
        }
        finally
        {
            timeline.CancelInteraction();
            timeline.EffectsCollapsed = false;
            timeline.RazorMode = previousRazor;
        }
    }

    // 축소된 효과 행을 펼칠 때 영상의 가로 이동과 원래 트랙 위치가 보존되는지 확인합니다.
    private static void CheckCollapsedHorizontalDrag(VideoTimelineControl timeline, VideoTimelineProject source,
        VideoTimelineClip clip, Guid lowerEffect, Guid upperEffect)
    {
        var project = new VideoTimelineProject(source.ProjectId, source.SchemaVersion, source.Settings, source.Clips,
            source.Playhead, source.PixelsPerSecond, source.Tracks, source.Placements, source.CompositionView,
            source.Effects, source.EffectTracks, source.BackgroundColor, source.RetainedCanvasBounds,
            [clip.TrackId, lowerEffect, upperEffect]);
        timeline.SetProject(project, clip.Id);
        timeline.EffectsCollapsed = true;
        var scroll = Get<ScrollViewer>(timeline, "_scroll");
        var rows = Get<VideoTimelineRows>(timeline, "_rows");
        var collapsedTop = rows.Top(rows.FindTrack(clip.TrackId));
        var start = new Point(140 + 5 * timeline.PixelsPerSecond - scroll.HorizontalOffset,
            28 + collapsedTop + 20 - scroll.VerticalOffset);
        SetTrackMoveField(timeline, "_pressedClip", clip);
        SetTrackMoveField(timeline, "_operation", "move");
        SetTrackMoveField(timeline, "_dragging", true);
        SetTrackMoveField(timeline, "_grabOffset", 0d);
        SetTrackMoveField(timeline, "_pressPoint", start);
        SetTrackMoveField(timeline, "_pointerPoint", new Point(start.X + 24, start.Y));
        Invoke(timeline, "UpdateDragTarget");
        var request = (VideoTimelineRequest)Invoke(timeline, "CreateClipDragRequest")!;
        Check(timeline.EffectsCollapsed && request.TargetTrackId == clip.TrackId && request.LayerIndex is null,
            "접힌 영상의 가로 이동이 효과를 펼치거나 원래 레이어를 바꿨습니다.");
        SetTrackMoveField(timeline, "_pointerPoint", new Point(start.X + 24, start.Y + 5));
        Invoke(timeline, "UpdateDragTarget");
        Check(timeline.EffectsCollapsed, "5 DIP의 미세 상하 흔들림으로 효과가 펼쳐졌습니다.");
        SetTrackMoveField(timeline, "_pointerPoint", new Point(start.X + 24, start.Y + 7));
        Invoke(timeline, "UpdateDragTarget");
        rows = Get<VideoTimelineRows>(timeline, "_rows");
        var addedHeight = rows.Top(rows.FindTrack(clip.TrackId)) - collapsedTop;
        request = (VideoTimelineRequest)Invoke(timeline, "CreateClipDragRequest")!;
        Check(!timeline.EffectsCollapsed && addedHeight == 28 && Get<double>(timeline, "_layerDragCoordinateOffset") == addedHeight
            && Math.Abs((double)Invoke(timeline, "LayerDragY")! - (collapsedTop + 27 + addedHeight)) < .001
            && request.TargetTrackId == clip.TrackId && request.LayerIndex is null,
            "펼침으로 추가된 행 높이를 보정하지 않아 영상이 효과 레이어로 이동했습니다.");
        Check(Get<double?>(timeline, "_pendingVerticalOffset") == scroll.VerticalOffset + addedHeight
            && Get<double>(timeline, "_layerDragMinimumHeight") >= scroll.VerticalOffset + addedHeight + scroll.ViewportHeight,
            "펼친 원본 행의 화면 위치를 보존할 스크롤 여유와 좌표 복원을 예약하지 않았습니다.");
        SetTrackMoveField(timeline, "_pointerPoint", new Point(start.X + 24, start.Y - 43));
        Invoke(timeline, "UpdateDragTarget");
        request = (VideoTimelineRequest)Invoke(timeline, "CreateClipDragRequest")!;
        Check(request.LayerIndex == 1 && request.TargetTrackId is null,
            "펼침 뒤 실제 상하 이동에 원본 행의 좌표 보정이 유지되지 않았습니다.");
        timeline.CancelInteraction();
        Check(Get<double>(timeline, "_layerDragCoordinateOffset") == 0, "드래그 종료 후 펼침 좌표 보정이 다음 입력에 남았습니다.");
        timeline.EffectsCollapsed = true;
        SetTrackMoveField(timeline, "_pressedTrack", clip.TrackId);
        SetTrackMoveField(timeline, "_operation", "reorder-layer");
        SetTrackMoveField(timeline, "_dragging", true);
        SetTrackMoveField(timeline, "_pressPoint", start);
        SetTrackMoveField(timeline, "_pointerPoint", new Point(start.X + 24, start.Y));
        Invoke(timeline, "UpdateDragTarget");
        Check(timeline.EffectsCollapsed && Invoke(timeline, "CreateLayerReorderRequest") is null,
            "접힌 영상 헤더의 가로 이동에서 재정렬 요청이 발생했습니다.");
        SetTrackMoveField(timeline, "_pointerPoint", new Point(start.X + 24, start.Y + 7));
        Invoke(timeline, "UpdateDragTarget");
        request = (VideoTimelineRequest)Invoke(timeline, "CreateLayerReorderRequest")!;
        Check(request.LayerIndex == 0, "접힌 헤더를 펼친 순간 기존 레이어 순서를 바꿨습니다.");
        timeline.CancelInteraction();
        Record("접힌 영상 가로 이동 보존·상하 임계·펼침 좌표 보정·헤더 재정렬 방지", new { addedHeight });
    }

    // 실제 효과 이동 계산과 요청 생성을 같은 포인터 좌표로 실행합니다.
    private static VideoTimelineRequest? EffectMoveRequest(VideoTimelineControl timeline, VideoEffect effect, double seconds, double contentY)
    {
        timeline.CancelInteraction();
        var scroll = Get<ScrollViewer>(timeline, "_scroll");
        SetTrackMoveField(timeline, "_pressedEffect", effect);
        SetTrackMoveField(timeline, "_operation", "effect-move");
        SetTrackMoveField(timeline, "_dragging", true);
        SetTrackMoveField(timeline, "_grabOffset", 0d);
        SetTrackMoveField(timeline, "_pointerPoint", new Point(140 + seconds * timeline.PixelsPerSecond - scroll.HorizontalOffset,
            contentY - scroll.VerticalOffset));
        Invoke(timeline, "UpdateDragTarget");
        return (VideoTimelineRequest?)Invoke(timeline, "CreateEffectDragRequest");
    }
}
