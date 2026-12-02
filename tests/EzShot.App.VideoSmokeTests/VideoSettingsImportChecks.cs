using EzShot.App.Services;
using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using EzShot.Infrastructure.Settings;
using EzShot.Infrastructure.VideoLibrary;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

internal sealed partial class VideoSmokeApplication
{
    // 확인 응답을 주입하여 실제 대화상자 없이 교체·취소·손상 입력의 상태 보존을 검사합니다.
    private static async Task ExternalOpenChecksAsync(VideoEditorWindow window, string source)
    {
        var dialog = (ContentDialog)Invoke(window, "CreateExternalOpenDialog", source)!;
        Check(dialog.DefaultButton == ContentDialogButton.Close && dialog.CloseButtonText == "취소" &&
            dialog.PrimaryButtonText == "새 파일 열기" && (string)dialog.Title == "현재 편집을 종료할까요?" &&
            (string)dialog.Content == $"현재 영상 편집을 종료하고 ‘{Path.GetFileName(source)}’을 엽니다. 필요한 결과는 먼저 저장·내보내 주세요. 계속하시겠습니까?",
            "외부 열기 확인창의 문구 또는 취소 기본 버튼이 다릅니다.");
        var original = Editor(window);
        var project = original.Project;
        var history = original.CurrentHistoryId;
        var selected = Get<ListView>(window, "VideoList").SelectedItem;
        var library = Get<VideoLibraryStore>(window, "_library");
        var ids = library.Assets.Select(a => a.Id).ToArray();
        var hash = System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(source));
        Func<string, Task<bool>> cancel = _ => Task.FromResult(false);
        await InvokeTask(window, "OpenExternalFileCoreAsync", source, cancel);
        Check(ReferenceEquals(original, Editor(window)) && ReferenceEquals(project, original.Project) && original.CurrentHistoryId == history,
            "외부 열기 취소가 기존 편집과 이력을 변경했습니다.");
        Check(ReferenceEquals(selected, Get<ListView>(window, "VideoList").SelectedItem) && ids.SequenceEqual(library.Assets.Select(a => a.Id)),
            "외부 열기 취소가 선택 또는 목록을 변경했습니다.");
        var corrupt = Path.Combine(Program.Workspace, "손상 외부.mp4");
        await File.WriteAllBytesAsync(corrupt, [1, 2, 3]);
        Func<string, Task<bool>> approve = _ => Task.FromResult(true);
        await InvokeTask(window, "OpenExternalFileCoreAsync", corrupt, approve);
        Check(ReferenceEquals(original, Editor(window)) && original.CurrentHistoryId == history && ids.SequenceEqual(library.Assets.Select(a => a.Id)),
            "손상 외부 파일이 현재 작업 또는 목록을 변경했습니다.");
        await InvokeTask(window, "OpenExternalFileCoreAsync", source, approve);
        var replacement = Editor(window);
        Check(!ReferenceEquals(original, replacement) && replacement.Project.Clips.Count == 1 &&
            replacement.Project.Clips[0].Start == TimeSpan.Zero && !replacement.CanUndo && !replacement.CanRedo,
            "외부 열기 승인 결과의 첫 클립 또는 실행 취소 초기화가 올바르지 않습니다.");
        var unchangedBytes = await File.ReadAllBytesAsync(source);
        Check(hash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(unchangedBytes)),
            "외부 열기가 원본 파일을 변경했습니다.");
        Record("외부 열기 취소·손상·승인·원본 보존", new { replacement.Project.ProjectId });
    }

    // 외부 편집 검증을 닫기·자원 해제까지 마친 뒤 원본 누락 복원과 목록 정리를 별도로 검증합니다.
    private static async Task SettingsImportChecksAsync()
    {
        Program.Stage = "설정 복원과 외부 영상 드롭";
        Directory.CreateDirectory(Program.Workspace);
        var window = await OpenAsync();
        try
        {
            var source = Path.Combine(Program.Workspace, "외부 한글 영상.mp4");
            File.Copy(Path.Combine(Program.Samples, "silent.mp4"), source);
            var bytes = await File.ReadAllBytesAsync(source);
            var package = new DataPackage();
            package.SetStorageItems(new[] { await StorageFile.GetFileFromPathAsync(source) });
            var view = package.GetView();
            var target = Invoke(window, "CaptureImportTarget", true, null, null, null)!;
            var before = Editor(window).Project;
            await InvokeTask(window, "ImportDataAsync", view, target);
            var library = Get<VideoLibraryStore>(window, "_library");
            Check(library.Assets.Count == 1 && ReferenceEquals(before, Editor(window).Project), "목록 드롭이 편집본을 변경하거나 등록하지 못했습니다.");
            Check(!Get<bool>(window, "_showingSource"), "목록 드롭이 원본 미리보기로 전환됐습니다.");
            var firstId = library.Assets[0].Id;

            target = Invoke(window, "CaptureImportTarget", false, 200d, 300d, null)!;
            await InvokeTask(window, "ImportDataAsync", view, target);
            var editor = Editor(window);
            Check(editor.Project.Clips.Count == 1 && editor.Project.Placements[0].X == 0 && editor.Project.Placements[0].Y == 0,
                "빈 캔버스의 첫 영상이 원점에 생성되지 않았습니다.");
            Check(library.Assets.Count == 1 && editor.Project.Clips[0].AssetId == firstId, "변하지 않은 파일을 중복 등록했습니다.");
            await InvokeTask(window, "SeekProgramAsync", TimeSpan.FromSeconds(1));
            var original = editor.Project;
            var duplicate = new DataPackage();
            duplicate.SetStorageItems(new[] { await StorageFile.GetFileFromPathAsync(source), await StorageFile.GetFileFromPathAsync(source) });
            target = Invoke(window, "CaptureImportTarget", false, 400d, 50d, null)!;
            await InvokeTask(window, "ImportDataAsync", duplicate.GetView(), target);
            Check(editor.Project.Clips.Count == 3 && editor.Project.Tracks.Count == 3 && editor.Project.Playhead == original.Playhead,
                "복수 캔버스 드롭의 트랙 또는 재생 위치가 다릅니다.");
            Check(editor.Project.Clips.Skip(1).All(c => editor.GetClipStart(c.Id) == original.Playhead), "복수 소스가 같은 현재 시각에 들어가지 않았습니다.");
            await ButtonEditAsync(window, "Undo_Click", 1);
            Check(editor.Project.Clips.SequenceEqual(original.Clips), "한 번의 실행 취소로 복수 삽입을 취소하지 못했습니다.");
            await ButtonEditAsync(window, "Redo_Click", 3);
            await ButtonEditAsync(window, "Undo_Click", 1);
            var track = editor.Project.Tracks[0].Id;
            var end = editor.GetClipEnd(editor.Project.Clips[0].Id);
            await Get<VideoTimelineControl>(window, "Timeline").ExternalDropRequested!(duplicate.GetView(), new("insert", Guid.Empty, end, TargetTrackId: track));
            Check(editor.Project.Clips.Count == 3 && editor.Project.Tracks.Count == 1, "기존 트랙 드롭이 다른 트랙을 생성했습니다.");
            Check(editor.GetClipStart(editor.Project.Clips[2].Id) == editor.GetClipEnd(editor.Project.Clips[1].Id), "복수 파일이 순서대로 이어지지 않았습니다.");
            var afterBytes = await File.ReadAllBytesAsync(source);
            Check(bytes.SequenceEqual(afterBytes), "외부 드롭이 원본 바이트를 변경했습니다.");
            await ButtonEditAsync(window, "Undo_Click", 1);
            await ExternalOpenChecksAsync(window, source);
            // 사용 중인 미리보기 원본을 강제 삭제하지 않고 정상 종료·해제 후 외부 누락을 재현합니다.
            await CloseAsync(window);
            await Get<Task>(window, "_previewCleanupTask").WaitAsync(Timeout);
            Program.Stage = "종료 후 외부 원본 누락 복원";
            File.Delete(source);
            window = await OpenAsync();
            editor = Editor(window);
            library = Get<VideoLibraryStore>(window, "_library");
            Check(editor.Project.Clips.Count == 1 && editor.Project.Clips[0].AssetId == firstId,
                "누락 원본 복원이 저장된 편집 참조를 임의로 제거했습니다.");
            Invoke(window, "ReloadAssetList");
            var list = Get<ListView>(window, "VideoList");
            list.SelectedIndex = 0;
            await InvokeTask(window, "DeleteSelectedAssetAsync");
            Check(list.Items.Count == 0 && library.Assets[0].RemovedFromLibrary && editor.Project.Clips.Count == 0 && !editor.UsedAssetIds.Contains(firstId),
                "누락된 외부 소스의 목록·연결 클립·실행 취소 참조를 제거하지 못했습니다.");
            Record("외부 드롭 목록·빈 캔버스·복수 트랙·기존 트랙·실행 취소·누락 목록 제거", new { firstId, sourceBytes = bytes.Length });
        }
        finally { await CloseAsync(window); }
        await PersistentWindowChecksAsync();
    }

    // 주입한 설정 저장기로 다섯 종류 창의 크기를 숨김 상태에서 저장하고 새 창에 복원한다.
    private static async Task PersistentWindowChecksAsync()
    {
        var path = Path.Combine(Program.Workspace, "설정", "window-state.json");
        var store = new WindowStateStore(path);
        foreach (var key in new[] { "Main", "ImageEditor", "VideoEditor", "RecordingSave", "RecordingSaveProgress" })
        {
            var first = new Window();
            PreventTestWindowActivation(first); first.AppWindow.Hide();
            var controller = new WindowStateController(first, key, store);
            first.AppWindow.Resize(new(980, 720));
            Invoke(controller, "Capture");
            await controller.FlushAsync();
            first.Close();
            var fresh = new WindowStateStore(path);
            await fresh.LoadAsync();
            var second = new Window();
            PreventTestWindowActivation(second); second.AppWindow.Hide();
            var restored = new WindowStateController(second, key, fresh);
            Check(restored.Restored && second.AppWindow.Size.Width == 980 && second.AppWindow.Size.Height == 720,
                $"{key} 창 크기가 새 창에서 복원되지 않았습니다.");
            second.Close();
        }
        Record("종류별 창 크기 저장·새 저장기·새 창 복원", new { count = 5, width = 980, height = 720 });
        var settings = new JsonSettingsStore(Path.Combine(Program.Workspace, "설정", "settings.json"));
        await settings.SaveAsync(new() { RecordingFrameRate = 48, VideoPreviewDivisor = 4, VideoPreviewRamPercent = 23 });
        var preferences = new AtomicJsonStore<EzShot.Core.Settings.EditorPreferences>(Path.Combine(Program.Workspace, "설정", "editor-preferences.json"), EzShot.Core.Settings.EditorPreferences.Normalize);
        await preferences.SaveAsync(new() { ExportFps = 59.94, ImageNumbers = new() { ["fontSize"] = 37 }, Snap = false });
    }

    // 이전 검사 프로세스가 종료한 뒤 남긴 설정만 새 프로세스에서 읽어 복원한다.
    private static async Task RestoreSettingsInNewProcessAsync()
    {
        var root = Path.Combine(Program.Workspace, "설정");
        var store = new WindowStateStore(Path.Combine(root, "window-state.json"));
        await store.LoadAsync();
        foreach (var key in new[] { "Main", "ImageEditor", "VideoEditor", "RecordingSave", "RecordingSaveProgress" })
        {
            Check(store.Get(key) is not null, $"{key} 저장 기록이 없습니다.");
            var window = new Window();
            PreventTestWindowActivation(window); window.AppWindow.Hide();
            var controller = new WindowStateController(window, key, store);
            Check(controller.Restored && window.AppWindow.Size.Width == 980 && window.AppWindow.Size.Height == 720,
                $"새 프로세스에서 {key} 크기가 복원되지 않았습니다.");
            window.Close();
        }
        var settings = await new JsonSettingsStore(Path.Combine(root, "settings.json")).LoadAsync();
        Check(settings.RecordingFrameRate == 48 && settings.VideoPreviewDivisor == 4 && settings.VideoPreviewRamPercent == 23, "새 프로세스에서 일반 설정이 복원되지 않았습니다.");
        var preferences = await new AtomicJsonStore<EzShot.Core.Settings.EditorPreferences>(Path.Combine(root, "editor-preferences.json")).LoadAsync();
        Check(preferences.ExportFps == 59.94 && preferences.ImageNumbers["fontSize"] == 37 && !preferences.Snap, "새 프로세스에서 편집 설정이 복원되지 않았습니다.");
        Record("별도 프로세스의 다섯 창·일반 설정·편집 옵션 복원", new { processId = Environment.ProcessId, settings.RecordingFrameRate, preferences.ExportFps });
    }
}
