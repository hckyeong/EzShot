using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using EzShot.Infrastructure.VideoLibrary;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private VideoImportCoordinator? _importer;
    private CancellationTokenSource? _importCancellation;
    private TaskCompletionSource? _importFinished;
    private sealed record ImportTarget(VideoTimelineEditor Editor, long History, TimeSpan Time, bool ListOnly,
        double? X = null, double? Y = null, Guid? TrackId = null, int? LayerIndex = null);

    // 드롭 진입 시 편집 세대·재생 위치·세계 좌표를 고정한다.
    private ImportTarget CaptureImportTarget(bool listOnly, double? x = null, double? y = null, VideoTimelineRequest? request = null) =>
        new(_editor, _editor.CurrentHistoryId, request?.Time ?? (_editor.Project.HasContent ? _editor.Project.Playhead : TimeSpan.Zero),
            listOnly, x, y, request?.TargetTrackId, request?.LayerIndex);

    // 오른쪽 목록은 외부 파일을 목록에만 등록하도록 안내한다.
    private void Library_DragOver(object sender, DragEventArgs args)
    {
        if (!CanImport(args.DataView)) return;
        args.AcceptedOperation = DataPackageOperation.Copy;
        args.DragUIOverride.Caption = "영상 목록에만 추가";
        args.Handled = true;
    }

    // 목록의 빈 공간에 놓아도 현재 편집본과 재생 위치는 유지한다.
    private async void Library_Drop(object sender, DragEventArgs args)
    {
        if (!CanImport(args.DataView)) return;
        var target = CaptureImportTarget(true);
        var deferral = args.GetDeferral();
        args.Handled = true; args.AcceptedOperation = DataPackageOperation.Copy;
        try { await ImportDataAsync(args.DataView, target); }
        finally { deferral.Complete(); }
    }

    // 내부 원본 식별자와 구분된 외부 파일 형식만 받는다.
    private bool CanImport(DataPackageView data) => _ready && !_closed && !_closing && !_workspaceBusy && !_dialogOpen &&
        data.Contains(StandardDataFormats.StorageItems);

    // 타임라인이 계산한 드롭 시각·목적 트랙을 가져오기 수명과 함께 고정한다.
    private Task ImportTimelineDataAsync(DataPackageView data, VideoTimelineRequest request) =>
        ImportDataAsync(data, CaptureImportTarget(false, request: request));

    // 비동기 파일 분석 동안 다른 편집을 차단하고 늦은 결과를 다른 프로젝트에 적용하지 않는다.
    private async Task ImportDataAsync(DataPackageView data, ImportTarget target)
    {
        if (!CanImport(data)) return;
        _workspaceBusy = true;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _importCancellation = cancellation;
        _importFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            if (!target.ListOnly) { _player.Pause(); PlayButton.Content = "재생"; }
            var items = await data.GetStorageItemsAsync();
            if (_closed || _closing || cancellation.IsCancellationRequested) return;
            var paths = items.Where(item => item is StorageFile).Select(item => item.Path).ToArray();
            if (paths.Length == 0) { StatusText.Text = "MP4 파일을 끌어 놓으세요. 폴더는 가져오지 않습니다."; return; }
            await ImportPathsCoreAsync(paths, target);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error) { if (!_closed) ShowOperationError(error); }
        finally { _workspaceBusy = false; _importCancellation = null; _importFinished.TrySetResult(); _importFinished = null; }
    }

    // 공통 등록 결과를 목록 또는 한 번의 편집 트랜잭션으로 반영한다.
    private async Task<VideoImportResult?> ImportPathsCoreAsync(IReadOnlyList<string> paths, ImportTarget target)
    {
        _importer ??= new(_library, ReadExternalAssetAsync);
        var result = await _importer.ImportAsync(paths, _importCancellation?.Token ?? _lifetime.Token);
        if (_closed || _closing || !ReferenceEquals(_editor, target.Editor) || _editor.CurrentHistoryId != target.History) return null;
        ReloadAssetList();
        var inserted = false;
        if (!target.ListOnly && result.Assets.Count > 0)
        {
            try { await InsertImportedAssetsAsync(result.Assets, target); inserted = true; }
            catch (Exception error) { StatusText.Text = $"목록에 {result.Assets.Count}개 등록했으나 타임라인에 넣지 못했습니다. {error.Message}"; return result; }
        }
        if (!_closed) StatusText.Text = $"영상 {result.Assets.Count}개 {(inserted ? "추가" : "목록 등록")}" +
            (result.Failures.Count == 0 ? "" : "\n" + string.Join("\n", result.Failures));
        return result;
    }

    // 임시 네이티브 이력을 해제하며 복수 영상을 한 번의 편집·미리보기·전체 맞춤으로 확정합니다.
    private async Task InsertImportedAssetsAsync(IReadOnlyList<VideoAsset> assets, ImportTarget target)
    {
        var original = _editor.Project;
        using var candidate = new VideoTimelineEditor(original);
        var first = !original.HasContent;
        if (first && !_editor.CanUndo && !_editor.CanRedo)
            candidate.SetSettings(new(assets[0].Width, assets[0].Height, assets[0].FrameRateNumerator, assets[0].FrameRateDenominator));
        var time = target.Time;
        var track = target.TrackId;
        foreach (var asset in assets)
        {
            var size = await GetDisplaySizeAsync(asset);
            (_importCancellation?.Token ?? _lifetime.Token).ThrowIfCancellationRequested();
            if (_closed || _closing || !ReferenceEquals(_editor, target.Editor) || _editor.CurrentHistoryId != target.History)
                throw new OperationCanceledException("가져오기 대상 편집이 종료되거나 변경되었습니다.");
            if (track is { } id) candidate.InsertIntoTrack(asset.Id, asset.Duration, time, id, size.Width, size.Height);
            else if (target.LayerIndex is { } layer)
                candidate.InsertAtLayer(asset.Id, asset.Duration, time, size.Width, size.Height, layer, name: asset.Name);
            else candidate.Insert(asset.Id, asset.Duration, time, size.Width, size.Height, first ? 0 : target.X, first ? 0 : target.Y, name: asset.Name);
            var clip = candidate.Project.Clips[^1];
            if (_rememberPreferences && !EzShot.App.Services.AppServices.Preferences.PreserveAspect)
            {
                var placement = candidate.Project.Placements.First(p => p.Id == clip.PlacementId);
                candidate.UpdatePlacement(placement with { PreserveAspect = false });
            }
            if (target.TrackId is not null || target.LayerIndex is not null)
            { track = clip.TrackId; time = candidate.GetClipEnd(clip.Id); }
            VideoTimelineMediaService.ValidateCanvasSize(candidate.Project.CanvasBounds.Width, candidate.Project.CanvasBounds.Height);
        }
        CancelEffectInteraction(); CancelEffectEyedropper(); _selectedEffectId = null; _effectTool = null;
        var changed = _editor.CommitImport(original, candidate.Project);
        _selectedClip = _editor.Project.Clips[^1].Id;
        SyncPlacementSelection(true);
        if (first) { RefreshEditor(); UpdateVideoLayout(); EditorRoot.UpdateLayout(); FitComposition(); }
        await CommitChangeAsync(changed);
        if (!_closed && !_closing) Timeline.FitToContent();
    }
}
