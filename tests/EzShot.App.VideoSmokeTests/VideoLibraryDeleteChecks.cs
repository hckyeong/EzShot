using System.Reflection;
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
    // 별도 보관소에서 실제 Delete 처리와 영상·오디오 정리 및 사용 중 원본 보호를 검사합니다.
    private static async Task VideoLibraryDeleteAsync(VideoAsset[] sources)
    {
        var originalWorkspace = Program.Workspace;
        Program.Workspace = Path.Combine(originalWorkspace, "delete-shortcuts");
        VideoEditorWindow? window = null;
        try
        {
            Program.Stage = "목록 Delete 영구 정리";
            var seed = new VideoLibraryStore(Path.Combine(Program.Workspace, "MediaLibrary"));
            var managed = await seed.ImportRecordingAsync(sources[0] with { Id = Guid.NewGuid() });
            var preparing = await seed.ImportRecordingAsync(sources[0] with { Id = Guid.NewGuid() });
            var protectedAsset = await seed.ImportRecordingAsync(sources[2] with { Id = Guid.NewGuid() });
            var external = await seed.AddExternalAsync(sources[1] with { Id = Guid.NewGuid() });
            window = await OpenAsync();
            var list = Get<ListView>(window, "VideoList");
            var library = Get<VideoLibraryStore>(window, "_library");

            // 물리 포커스를 옮기지 않고 목록의 실제 선택 항목과 단축키 처리기를 연결합니다.
            void Select(Guid id) => list.SelectedItem = list.Items.Cast<object>()
                .Single(item => ((VideoAsset)item.GetType().GetProperty("Asset")!.GetValue(item)!).Id == id);

            // 반복 입력과 입력칸·목록 자식 요소의 포커스 분기를 검사합니다.
            bool Delete(DependencyObject? focused = null, VirtualKeyModifiers modifiers = VirtualKeyModifiers.None, bool repeat = false) =>
                (bool)Invoke(window, "TryExecuteVideoShortcut", VirtualKey.Delete, modifiers, focused ?? list, repeat)!;

            Select(managed.Id);
            Check(!Delete(new TextBox()) && !Delete(new NumberBox()) && !Delete(new ComboBox()) &&
                !Delete(modifiers: VirtualKeyModifiers.Control), "입력칸 또는 조합키의 Delete를 가로챘습니다.");
            Check(!Delete(Get<Button>(window, "PlayButton")), "목록 밖 Delete가 원본 삭제로 연결됐습니다.");
            Check(Delete(repeat: true) && library.Assets.Count == 4, "반복 Delete가 원본을 삭제했습니다.");
            Check(Delete(Get<Button>(window, "PlayButton"), repeat: true), "목록 삭제 후 포커스가 바뀐 반복 Delete가 타임라인으로 전달됐습니다.");
            Record("목록 Delete 포커스·조합키·반복 입력 보호", new { assets = library.Assets.Count });

            await InvokeTask(window, "ShowSourceAsync", managed.Id);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            var gate = Get<SemaphoreSlim>(window, "_thumbnailGate");
            await gate.WaitAsync();
            try
            {
                var focused = list.ContainerFromItem(list.SelectedItem) as DependencyObject ?? list;
                Check(Delete(focused), "목록 항목 내부의 Delete를 처리하지 않았습니다.");
                Check(Get<bool>(window, "_workspaceBusy") && File.Exists(managed.VideoPath), "썸네일 사용 종료 전에 원본을 삭제했습니다.");
                Check(Delete(repeat: true), "삭제 중 반복 Delete를 소비하지 않았습니다.");
                await InvokeTask(window, "ShowSourceAsync", managed.Id);
                Check(Get<Guid?>(window, "_sourceAsset") is null, "삭제 중 원본 미리보기를 다시 열었습니다.");
            }
            finally { gate.Release(); }
            await UntilAsync(() => !Get<bool>(window, "_workspaceBusy"), window);
            Check(!File.Exists(managed.VideoPath) && !File.Exists(managed.AudioPath) && !Directory.Exists(Path.GetDirectoryName(managed.VideoPath)),
                "영상·연결 오디오 또는 보관 폴더가 남았습니다.");
            Check(library.Assets.All(asset => asset.Id != managed.Id) && list.Items.Count == 3 && !Get<bool>(window, "_dialogOpen"),
                "삭제가 목록에 반영되지 않거나 확인창을 열었습니다.");
            Check(Delete(repeat: true) && library.Assets.Count == 3, "키를 누르고 있는 동안 다음 항목까지 삭제했습니다.");
            Record("열린 원본·썸네일 해제 후 영상과 연결 오디오 영구 삭제", new { assets = library.Assets.Count });

            Select(preparing.Id);
            var preparation = InvokeTask(window, "ShowSourceAsync", preparing.Id);
            Check(Delete(), "원본 준비 중 Delete를 처리하지 않았습니다.");
            await preparation;
            await UntilAsync(() => !Get<bool>(window, "_workspaceBusy"), window);
            Check(!File.Exists(preparing.VideoPath) && !File.Exists(preparing.AudioPath), "준비 중인 원본의 사용권이 해제되지 않았습니다.");
            Record("준비 중 미리보기 취소와 원본 정리", new { assets = library.Assets.Count });

            Select(external.Id);
            var externalBytes = await File.ReadAllBytesAsync(external.VideoPath);
            Check(Delete(), "외부 영상의 목록 제거를 처리하지 않았습니다.");
            await UntilAsync(() => !Get<bool>(window, "_workspaceBusy"), window);
            var remainingBytes = await File.ReadAllBytesAsync(external.VideoPath);
            Check(library.Assets.All(asset => asset.Id != external.Id) && externalBytes.SequenceEqual(remainingBytes),
                "외부 영상의 파일을 삭제하거나 목록에서 제거하지 않았습니다.");
            Record("외부 영상 목록 제거와 원본 파일 보존", new { assets = library.Assets.Count });

            await InvokeTask(window, "PrepareToShowAsync", protectedAsset.Id, true);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            Select(protectedAsset.Id);
            var project = Editor(window).Project;
            Check(Delete(), "사용 중인 소스의 키 입력이 전달되지 않았습니다.");
            await UntilAsync(() => !Get<bool>(window, "_workspaceBusy"), window);
            Check(File.Exists(protectedAsset.VideoPath) && Editor(window).Project.Clips.SequenceEqual(project.Clips),
                "목록 Delete가 타임라인 또는 사용 중인 원본을 삭제했습니다.");
            await InvokeTask(window, "CommitChangeAsync", Editor(window).Remove(project.Clips.Single().Id));
            Check(Delete(), "실행 취소 참조 소스의 키 입력이 전달되지 않았습니다.");
            await UntilAsync(() => !Get<bool>(window, "_workspaceBusy"), window);
            Check(File.Exists(protectedAsset.VideoPath) && library.Assets.Count == 1, "실행 취소에 필요한 원본이 삭제됐습니다.");
            Record("타임라인 클립과 실행 취소 원본 보호", new { clips = Editor(window).Project.Clips.Count });

            await new VideoProjectStore(Path.Combine(Program.Workspace, "Projects", $"{project.ProjectId:N}.json")).SaveAsync(project);
            typeof(VideoEditorWindow).GetField("_editor", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(window, new VideoTimelineEditor(VideoTimelineProject.Create()));
            await InvokeTask(window, "CommitChangeAsync", true);
            Check(Delete(), "보관 프로젝트 참조 소스의 키 입력이 전달되지 않았습니다.");
            await UntilAsync(() => !Get<bool>(window, "_workspaceBusy"), window);
            Check(library.Assets.Count == 1 && File.Exists(protectedAsset.VideoPath) && !Get<bool>(window, "_dialogOpen"),
                "보관 프로젝트의 원본을 지우거나 확인창을 열었습니다.");
            list.SelectedIndex = -1;
            Check(Delete() && library.Assets.Count == 1, "미선택 Delete가 다른 원본을 삭제했습니다.");
            var reopened = new VideoLibraryStore(Path.Combine(Program.Workspace, "MediaLibrary"));
            await reopened.LoadAsync();
            Check(reopened.Assets.Single().Id == protectedAsset.Id, "재열기 후 삭제된 목록 항목이 다시 나타났습니다.");
            CheckFocus();
            Record("보관 프로젝트·미선택 보호 및 삭제 목록 재로드", new { assets = reopened.Assets.Count });
        }
        finally
        {
            try { if (window is not null) await CloseAsync(window); }
            finally { Program.Workspace = originalWorkspace; }
        }
    }
}
