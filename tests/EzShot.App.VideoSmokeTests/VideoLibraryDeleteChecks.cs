using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using EzShot.Infrastructure.VideoLibrary;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

internal sealed partial class VideoSmokeApplication
{
    // 실제 창 입력 없이 원본 소유별 파일 보존·삭제와 공통 연결 클립 제거를 검사합니다.
    private static async Task VideoLibraryDeleteAsync(VideoAsset[] sources)
    {
        var originalWorkspace = Program.Workspace;
        Program.Workspace = Path.Combine(originalWorkspace, "delete-shortcuts");
        VideoEditorWindow? window = null;
        try
        {
            Program.Stage = "목록 삭제 소유 구분과 확인";
            var seed = new VideoLibraryStore(Path.Combine(Program.Workspace, "MediaLibrary"));
            var managed = await seed.ImportRecordingAsync(sources[0] with { Id = Guid.NewGuid() });
            var preparing = await seed.ImportRecordingAsync(sources[0] with { Id = Guid.NewGuid() });
            var editing = await seed.ImportRecordingAsync(sources[2] with { Id = Guid.NewGuid() });
            var external = await seed.AddExternalAsync(sources[1] with { Id = Guid.NewGuid() });
            window = await OpenAsync();
            var list = Get<ListView>(window, "VideoList");
            var library = Get<VideoLibraryStore>(window, "_library");
            // 원본 식별자로 실제 목록 항목 하나만 선택합니다.
            void Select(Guid id)
            {
                list.SelectedItems.Clear();
                list.SelectedItems.Add(list.Items.Cast<object>().Single(item => ((VideoAsset)item.GetType().GetProperty("Asset")!.GetValue(item)!).Id == id));
            }
            // 확인 결과만 주입하고 제품의 파일·미리보기·편집 정리 경로는 그대로 실행합니다.
            Task Remove(bool approve) => InvokeTask(window, "DeleteSelectedAssetsWithConfirmationAsync", new Func<string, Task<bool>>(message =>
            {
                Check(message.Contains("영구 삭제") && message.Contains("실행 취소"), "원본과 편집 이력 삭제 안내가 빠졌습니다.");
                return Task.FromResult(approve);
            }));
            // 물리 포커스 없이 단축키의 대상·조합키·키 반복 차단을 확인합니다.
            bool Delete(DependencyObject? focused = null, VirtualKeyModifiers modifiers = VirtualKeyModifiers.None, bool repeat = false) =>
                (bool)Invoke(window, "TryExecuteVideoShortcut", VirtualKey.Delete, modifiers, focused ?? list, repeat)!;

            Select(managed.Id);
            Check(!Delete(new TextBox()) && !Delete(new NumberBox()) && !Delete(new ComboBox()) && !Delete(modifiers: VirtualKeyModifiers.Control), "입력칸 Delete를 가로챘습니다.");
            Check(!Delete(Get<Button>(window, "PlayButton")) && Delete(repeat: true), "목록 포커스·반복 입력 보호가 다릅니다.");
            await Remove(false);
            Check(File.Exists(managed.VideoPath) && list.Items.Count == 4 && !Get<bool>(window, "_workspaceBusy"), "취소했는데 원본이나 목록이 변경됐습니다.");
            Record("Delete 대상·반복 입력 보호와 캡처 삭제 취소", new { count = list.Items.Count });

            await InvokeTask(window, "ShowSourceAsync", managed.Id);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            var gate = Get<SemaphoreSlim>(window, "_thumbnailGate");
            await gate.WaitAsync();
            Task deletion;
            try
            {
                deletion = Remove(true);
                await UntilAsync(() => Get<Guid?>(window, "_deletingAssetId") == managed.Id, window);
                Check(!deletion.IsCompleted && File.Exists(managed.VideoPath), "썸네일 사용권 반환 전에 원본을 삭제했습니다.");
                Check(Delete(repeat: true), "삭제 중 반복 Delete를 소비하지 않았습니다.");
            }
            finally { gate.Release(); }
            await deletion;
            Check(!File.Exists(managed.VideoPath) && !File.Exists(managed.AudioPath) && library.DeletedSourceIds.Contains(managed.Id), "캡처 영상·오디오가 남았습니다.");
            Check(list.Items.Count == 3, "삭제된 캡처가 목록에 남았습니다.");
            Record("열린 미리보기·썸네일 반환 후 영상과 오디오 삭제", new { count = list.Items.Count });

            Select(preparing.Id);
            var preparation = InvokeTask(window, "ShowSourceAsync", preparing.Id);
            await Remove(true);
            await preparation;
            Check(!File.Exists(preparing.VideoPath) && !File.Exists(preparing.AudioPath), "준비 중인 미리보기 원본이 삭제되지 않았습니다.");
            Record("미리보기 준비 중 삭제와 자원 반환", new { count = list.Items.Count });

            await RequestAsync(window, "insert", external.Id, TimeSpan.Zero, 1);
            Select(external.Id);
            var beforeExternal = Editor(window).Project;
            var externalArchivePath = Path.Combine(Program.Workspace, "Projects", "external-removed.json");
            await new VideoProjectStore(externalArchivePath).SaveAsync(beforeExternal);
            var clipboard = new TestTimelineClipboard
            {
                Selection = Editor(window).CopySelection(beforeExternal.Clips.Select(clip => clip.Id).ToArray(), [])
            };
            SetClipSpeedCheckField(window, "_timelineClipboard", clipboard);
            var externalBytes = await File.ReadAllBytesAsync(external.VideoPath);
            Check(Delete(), "외부 영상 Delete를 처리하지 않았습니다.");
            await UntilAsync(() => !Get<bool>(window, "_workspaceBusy"), window);
            var remainingBytes = await File.ReadAllBytesAsync(external.VideoPath);
            Check(externalBytes.SequenceEqual(remainingBytes) && library.Assets.Single(asset => asset.Id == external.Id).RemovedFromLibrary,
                "외부 파일이 변경되거나 목록 제외가 저장되지 않았습니다.");
            Check(Editor(window).Project.Clips.Count == 0 && !Editor(window).UsedAssetIds.Contains(external.Id), "외부 목록 삭제 후 클립이나 실행 취소 참조가 남았습니다.");
            var externalArchive = await new VideoProjectStore(externalArchivePath).LoadAsync();
            Check(externalArchive is not null && externalArchive.Clips.Count == 0, "외부 영상의 보관 프로젝트 클립이 남았습니다.");
            await InvokeTask(window, "ExecuteTimelineClipboardAsync", "paste");
            Check(Editor(window).Project.Clips.Count == 0 && Get<TextBlock>(window, "StatusText").Text.Contains("목록에서 제거"),
                "목록에서 제거한 외부 영상을 이전 복사본으로 붙여넣었습니다.");
            Record("외부 파일 보존·연결 클립과 이력 제거·이전 복사본 붙여넣기 차단", new { clips = Editor(window).Project.Clips.Count });

            var kept = await library.AddExternalAsync(external with { Id = Guid.NewGuid() });
            Invoke(window, "ReloadAssetList");
            await RequestAsync(window, "insert", kept.Id, TimeSpan.Zero, 1);
            Check(kept.VideoPath == external.VideoPath && !library.RemovedTimelineSourceIds.Contains(kept.Id), "같은 외부 파일을 새 항목으로 다시 사용하지 못했습니다.");
            Record("보존된 외부 파일을 다시 가져와 새 클립으로 편집", new { clips = Editor(window).Project.Clips.Count });

            await RequestAsync(window, "insert", editing.Id, TimeSpan.Zero, 2);
            Select(editing.Id);
            var project = Editor(window).Project;
            var archivePath = Path.Combine(Program.Workspace, "Projects", project.ProjectId.ToString("N") + ".json");
            await new VideoProjectStore(archivePath).SaveAsync(project);
            using (var held = new FileStream(editing.VideoPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                await Remove(true);
            Check(File.Exists(editing.VideoPath) && ReferenceEquals(project, Editor(window).Project) && !library.DeletedSourceIds.Contains(editing.Id),
                "파일 삭제 실패가 클립이나 삭제 기록을 변경했습니다.");
            Record("파일 잠금 실패 시 원본·타임라인·이력 유지", new { clips = project.Clips.Count });
            await Remove(true);
            Check(!File.Exists(editing.VideoPath) && !Editor(window).UsedAssetIds.Contains(editing.Id), "확인한 원본이나 실행 취소 참조가 남았습니다.");
            Check(Editor(window).Project.Clips.Count == 1 && Editor(window).Project.Clips[0].AssetId == kept.Id, "다른 영상의 클립이 삭제됐습니다.");
            var archived = await new VideoProjectStore(archivePath).LoadAsync();
            Check(archived is not null && archived.Clips.All(clip => clip.AssetId != editing.Id), "보관 프로젝트에 삭제한 원본의 클립이 남았습니다.");
            Record("캡처 삭제 후 현재·실행 취소·보관 프로젝트의 연결 클립 정리", new { clips = Editor(window).Project.Clips.Count });

            await CloseAsync(window); window = null;
            // 목록 제외·원본 삭제 후 저장 전에 중단되어도 두 종류의 제거 기록을 함께 적용합니다.
            var staleEditor = new VideoTimelineEditor(project);
            staleEditor.Insert(external.Id, external.Duration, TimeSpan.Zero, external.Width, external.Height);
            project = staleEditor.Project;
            await new VideoProjectStore(Path.Combine(Program.Workspace, "current-project.json")).SaveAsync(project);
            await new VideoProjectStore(archivePath).SaveAsync(project);
            window = await OpenAsync();
            Check(Editor(window).Project.Clips.Count == 1 && Editor(window).Project.Clips[0].AssetId == kept.Id && Get<ListView>(window, "VideoList").Items.Count == 1,
                "다시 열었을 때 삭제한 목록이나 연결 클립이 되살아났습니다.");
            archived = await new VideoProjectStore(archivePath).LoadAsync();
            Check(archived is not null && archived.Clips.Count == 1 && archived.Clips[0].AssetId == kept.Id, "재시작 시 외부·캡처 보관 프로젝트 정리를 재개하지 않았습니다.");
            CheckFocus();
            Record("삭제 기록으로 재열기·중단 복구 시 클립 재등장 방지", new { clips = Editor(window).Project.Clips.Count });
        }
        finally
        {
            try { if (window is not null) await CloseAsync(window); }
            finally { Program.Workspace = originalWorkspace; }
        }
    }
}
