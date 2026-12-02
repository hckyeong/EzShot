using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoLibrary;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

internal sealed partial class VideoSmokeApplication
{
    // 숨김 목록에서 복수 선택과 원본 소유 유형별 일괄 삭제를 검사합니다.
    private static async Task LibrarySelectionChecksAsync(VideoAsset[] assets)
    {
        Program.Stage = "영상 캡처 목록 복수 선택";
        var window = await OpenAsync();
        try
        {
            var list = Get<ListView>(window, "VideoList");
            var library = Get<VideoLibraryStore>(window, "_library");
            // 현재 목록의 원본 식별자로 선택할 항목을 찾습니다.
            object Entry(Guid id) => list.Items.Cast<object>()
                .Single(item => ((VideoAsset)item.GetType().GetProperty("Asset")!.GetValue(item)!).Id == id);
            Check(list.SelectionMode == ListViewSelectionMode.Extended, "Ctrl·Shift 확장 선택이 비활성화됐습니다.");
            list.SelectedItems.Add(Entry(assets[0].Id));
            list.SelectedItems.Add(Entry(assets[2].Id));
            var first = list.SelectedItems.ToArray();
            var project = Editor(window).Project;
            Invoke(window, "ReloadAssetList");
            Check(list.SelectedItems.Count == 2 && first.All(list.SelectedItems.Contains), "목록 갱신으로 선택이 해제됐습니다.");
            Check(ReferenceEquals(project, Editor(window).Project) && !Get<bool>(window, "_showingSource"),
                "선택만으로 편집본이나 미리보기가 전환됐습니다.");

            var external = await library.AddExternalAsync(assets[1] with { Id = Guid.NewGuid(), CreatedAt = DateTimeOffset.Now });
            var missingPath = Path.Combine(Program.Workspace, "누락 검사.mp4");
            File.Copy(Path.Combine(Program.Samples, "silent.mp4"), missingPath);
            var missing = await library.AddExternalAsync(assets[2] with { Id = Guid.NewGuid(), VideoPath = missingPath,
                CreatedAt = DateTimeOffset.Now.AddSeconds(1) });
            File.Delete(missingPath);
            Invoke(window, "ReloadAssetList");
            Check(list.SelectedItems.Count == 2 && first.All(list.SelectedItems.Contains), "새 영상 등록으로 기존 선택이 바뀌었습니다.");
            Check((bool)Invoke(window, "TryExecuteVideoShortcut", VirtualKey.A, VirtualKeyModifiers.Control, list, false)!,
                "목록 Ctrl+A를 처리하지 않았습니다.");
            Check(list.SelectedItems.Count == 5 && ReferenceEquals(project, Editor(window).Project),
                "목록 전체 선택이 타임라인을 변경하거나 항목을 누락했습니다.");
            Record("확장 선택·갱신 유지·Ctrl+A와 편집본 보호", new { selected = list.SelectedItems.Count });

            await InvokeTask(window, "PrepareToShowAsync", assets[0].Id, true);
            await UntilAsync(() => Get<bool>(window, "_previewReady"), window);
            list.SelectedItems.Clear();
            foreach (var id in new[] { assets[0].Id, assets[1].Id, external.Id, missing.Id }) list.SelectedItems.Add(Entry(id));
            // 외부 등록 원본은 삭제 대상과 다른 파일을 참조하도록 선택합니다.
            list.SelectedItems.Remove(Entry(assets[1].Id));
            var removable = await library.ImportRecordingAsync(assets[1] with { Id = Guid.NewGuid() });
            Invoke(window, "ReloadAssetList");
            list.SelectedItems.Add(Entry(removable.Id));
            var externalBytes = await File.ReadAllBytesAsync(external.VideoPath);
            var confirmations = 0;
            await InvokeTask(window, "DeleteSelectedAssetsWithConfirmationAsync", new Func<string, Task<bool>>(message =>
            {
                confirmations++;
                Check(message.Contains("캡처 영상 2개") && message.Contains("가져온 영상 2개"), "혼합 선택 삭제 범위를 잘못 안내했습니다.");
                return Task.FromResult(true);
            }));
            Check(confirmations == 1 && !File.Exists(assets[0].VideoPath) && !Editor(window).UsedAssetIds.Contains(assets[0].Id), "확인한 캡처나 편집 참조가 남았습니다.");
            Check(library.Assets.Any(asset => asset.Id == assets[2].Id) && File.Exists(assets[2].VideoPath), "선택하지 않은 영상이 삭제됐습니다.");
            Check(!File.Exists(removable.VideoPath) && library.DeletedSourceIds.Contains(removable.Id), "선택한 보관 영상이 남았습니다.");
            var remainingBytes = await File.ReadAllBytesAsync(external.VideoPath);
            Check(library.Assets.Single(asset => asset.Id == external.Id).RemovedFromLibrary && externalBytes.SequenceEqual(remainingBytes),
                "외부 영상 목록 정리에서 원본 파일이 변경됐습니다.");
            Check(library.Assets.Single(asset => asset.Id == missing.Id).RemovedFromLibrary, "선택한 경로 누락 항목이 목록에 남았습니다.");
            Check(list.Items.Count == 2, "선택하지 않은 영상 목록이 달라졌습니다.");
            Check(!Get<bool>(window, "_workspaceBusy"), "일괄 삭제 후 작업 잠금이 남았습니다.");
            Record("혼합 선택 1회 확인·캡처와 클립 삭제·외부 및 미선택 원본 보존", new { remaining = list.Items.Count });
        }
        finally { await CloseAsync(window); }
    }
}
