using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;

internal sealed partial class VideoSmokeApplication
{
    // 실제 창 진입 경로의 자동 배치·기존 작업 보존·재열기·실행 취소를 숨김 상태에서 검증합니다.
    private static async Task FirstCaptureAsync(VideoAsset[] assets)
    {
        Program.Stage = "첫 캡처 자동 타임라인 배치";
        var window = await OpenAsync();
        try
        {
            await InvokeTask(window, "PrepareToShowAsync", null, false);
            Check(Editor(window).Project.Clips.Count == 0, "일반 편집창 열기가 영상을 자동 배치했습니다.");
            await InvokeTask(window, "PrepareToShowAsync", assets[1].Id, false);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            Check(Editor(window).Project.Clips.Count == 0 && Get<bool>(window, "_showingSource"), "일반 원본 열기 동작이 변경됐습니다.");

            await InvokeTask(window, "PrepareToShowAsync", assets[0].Id, true);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            var project = Editor(window).Project;
            var clip = project.Clips.Single();
            Check(clip.AssetId == assets[0].Id && clip.Start == TimeSpan.Zero && clip.SourceIn == TimeSpan.Zero && clip.SourceOut == assets[0].Duration,
                "첫 캡처의 전체 구간이 0초에 배치되지 않았습니다.");
            Check(project.Tracks.Count == 1 && project.Placements.Count == 1 &&
                project.CanvasBounds == new VideoCanvasBounds(0, 0, assets[0].Width, assets[0].Height), "첫 캡처의 트랙·캔버스가 다릅니다.");
            Check(project.Settings.FrameRateNumerator == assets[0].FrameRateNumerator &&
                project.Settings.FrameRateDenominator == assets[0].FrameRateDenominator, "첫 캡처의 프레임률이 반영되지 않았습니다.");
            Check(!Get<bool>(window, "_showingSource") && Get<Guid?>(window, "_selectedClip") == clip.Id && Editor(window).CanUndo,
                "자동 배치 후 편집본·클립 선택·실행 취소가 준비되지 않았습니다.");
            var saved = await new VideoProjectStore(Path.Combine(Program.Workspace, "current-project.json")).LoadAsync();
            Check(saved is not null && saved.Clips.SequenceEqual(project.Clips), "자동 배치 결과가 저장되지 않았습니다.");
            Record("첫 캡처 전체 구간·트랙·해상도·선택·자동 저장", new { clip.Start, clip.SourceOut, project.CanvasBounds });

            await SeekAsync(window, TimeSpan.FromSeconds(1));
            project = Editor(window).Project;
            var revision = Get<long>(window, "_revision");
            await InvokeTask(window, "PrepareToShowAsync", assets[0].Id, true);
            await InvokeTask(window, "PrepareToShowAsync", assets[1].Id, true);
            Check(ReferenceEquals(project, Editor(window).Project) && Get<long>(window, "_revision") == revision,
                "반복 진입 또는 다음 캡처가 기존 클립·보기·재생 시각을 변경했습니다.");
            Record("중복 배치 방지·두 번째 캡처의 기존 편집 보존", new { clips = project.Clips.Count, project.Playhead });
        }
        finally { await CloseAsync(window); }

        window = await OpenAsync();
        try
        {
            await InvokeTask(window, "PrepareToShowAsync", assets[1].Id, true);
            Check(Editor(window).Project.Clips.Count == 1 && Editor(window).Project.Clips[0].AssetId == assets[0].Id,
                "재열기 뒤 기존 편집이 교체되거나 중복 배치됐습니다.");
            await InvokeTask(window, "CommitChangeAsync", Editor(window).Remove(Editor(window).Project.Clips[0].Id));
            await InvokeTask(window, "PrepareToShowAsync", null, false);
            Check(Editor(window).Project.Clips.Count == 0, "사용자가 비운 타임라인을 일반 열기에서 다시 채웠습니다.");
            await InvokeTask(window, "PrepareToShowAsync", assets[2].Id, true);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            Check(Editor(window).Project.Clips.Single().AssetId == assets[2].Id, "빈 타임라인의 새 캡처를 배치하지 못했습니다.");
            await InvokeTask(window, "CommitChangeAsync", Editor(window).Undo());
            Check(Editor(window).Project.Clips.Count == 0 && Editor(window).CanRedo, "자동 배치를 한 번의 실행 취소로 되돌리지 못했습니다.");
            Record("저장 복원·빈 타임라인 새 캡처·자동 배치 실행 취소", new { clips = 0, canRedo = Editor(window).CanRedo });
        }
        finally { await CloseAsync(window); }

        window = await OpenAsync();
        try
        {
            await InvokeTask(window, "PrepareToShowAsync", null, false);
            Check(Editor(window).Project.Clips.Count == 0, "빈 프로젝트 재열기가 목록의 영상을 자동 배치했습니다.");
            Record("빈 편집 재열기 유지", new { clips = 0 });
        }
        finally { await CloseAsync(window); }
    }
}
