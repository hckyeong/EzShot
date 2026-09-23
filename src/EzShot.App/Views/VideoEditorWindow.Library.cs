using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using EzShot.Infrastructure.VideoLibrary;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.Editing;
using Windows.Storage;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private readonly SemaphoreSlim _thumbnailGate = new(1, 1);
    private readonly Queue<VideoAssetListItem> _thumbnailLru = new();

    // 원본 식별자로 라이브러리의 최신 메타데이터를 조회합니다.
    private VideoAsset? FindAsset(Guid id) => _library.Assets.FirstOrDefault(asset => asset.Id == id);

    // 목록을 갱신하면서 이미 표시한 썸네일과 선택을 최대한 재사용합니다.
    private void ReloadAssetList()
    {
        var selected = (VideoList.SelectedItem as VideoAssetListItem)?.Asset.Id;
        var previous = _items.ToDictionary(item => item.Asset.Id);
        _items.Clear();
        foreach (var asset in _library.Assets.OrderByDescending(asset => asset.CreatedAt))
            _items.Add(previous.GetValueOrDefault(asset.Id) ?? new VideoAssetListItem(asset));
        VideoList.SelectedItem = _items.FirstOrDefault(item => item.Asset.Id == selected);
    }

    // 실제 클릭으로 완료한 목록 항목만 원본 미리보기로 엽니다.
    private async void VideoList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (_ready && e.ClickedItem is VideoAssetListItem item) await ShowSourceAsync(item.Asset.Id);
    }

    // 영상 파일을 복사하지 않고 식별자만 드래그 데이터로 전달합니다.
    private void VideoList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (!_ready || e.Items.Count != 1 || e.Items[0] is not VideoAssetListItem item || !VideoLibraryStore.IsAvailable(item.Asset))
        { e.Cancel = true; return; }
        e.Data.SetText($"EzShot.VideoAsset:{item.Asset.Id:D}");
        e.Data.RequestedOperation = DataPackageOperation.Copy;
        Timeline.BeginAssetDrag(item.Asset.Id, item.Asset.Duration);
    }

    // 목록 드래그가 끝나면 남아 있는 임시 위치 표시를 제거합니다.
    private void VideoList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) => Timeline.CancelInteraction();

    // 가상화된 목록에서 실제 표시하는 항목만 썸네일을 준비합니다.
    private async void VideoList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not VideoAssetListItem item || item.Thumbnail is not null || item.Loading) return;
        item.Loading = true;
        try
        {
            await _thumbnailGate.WaitAsync(_lifetime.Token);
            try
            {
                if (_closed || sender.ContainerFromItem(item) is null) return;
                using var lease = _library.AcquireLease(item.Asset.Id);
                var path = await _media.EnsureThumbnailAsync(item.Asset, _lifetime.Token);
                var bitmap = new BitmapImage { DecodePixelWidth = 144 };
                using var stream = await (await StorageFile.GetFileFromPathAsync(path)).OpenReadAsync();
                await bitmap.SetSourceAsync(stream);
                if (_closed) return;
                item.Thumbnail = bitmap;
                _thumbnailLru.Enqueue(item);
                while (_thumbnailLru.Count > 128) _thumbnailLru.Dequeue().Thumbnail = null;
            }
            finally { _thumbnailGate.Release(); }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // 썸네일 실패는 원본 목록을 유지하고 기본 영상 아이콘으로 표시합니다.
        }
        finally { item.Loading = false; }
    }

    // 버튼을 사용하는 사용자도 드래그와 같은 삽입 명령을 실행할 수 있게 합니다.
    private void AddAsset_Click(object sender, RoutedEventArgs e)
    {
        if (VideoList.SelectedItem is VideoAssetListItem item)
            Timeline_Requested(Timeline, new("insert", item.Asset.Id, _editor.Project.Playhead));
    }

    // 외부 영상 파일을 선택하고 원본 파일은 참조 상태로 등록합니다.
    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _dialogOpen || _workspaceBusy) return;
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id) { SuggestedStartLocation = PickerLocationId.VideosLibrary };
            picker.FileTypeFilter.Add(".mp4");
            var file = await picker.PickSingleFileAsync();
            if (file is null || _closed) return;
            var asset = await ReadExternalAssetAsync(file.Path);
            await _library.AddExternalAsync(asset, _lifetime.Token);
            ReloadAssetList();
            VideoList.SelectedItem = _items.First(item => item.Asset.Id == asset.Id);
            await ShowSourceAsync(asset.Id);
        }
        catch (Exception ex) { ShowOperationError(ex); }
    }

    // 외부 MP4의 실제 재생 길이와 유리수 프레임 정보를 읽습니다.
    internal static async Task<VideoAsset> ReadExternalAssetAsync(string path)
    {
        var clip = await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(path));
        var video = clip.GetVideoEncodingProperties();
        var asset = new VideoAsset
        {
            Id = Guid.NewGuid(), VideoPath = Path.GetFullPath(path), Duration = clip.OriginalDuration,
            Width = checked((int)video.Width), Height = checked((int)video.Height),
            FrameRateNumerator = checked((int)video.FrameRate.Numerator), FrameRateDenominator = checked((int)video.FrameRate.Denominator),
            Name = Path.GetFileNameWithoutExtension(path), CreatedAt = DateTimeOffset.Now,
            Ownership = VideoAssetOwnership.External,
            AudioKind = clip.EmbeddedAudioTracks.Count > 0 ? VideoAudioKind.Embedded : VideoAudioKind.None
        };
        asset.Validate();
        return asset;
    }

    // 참조한 원본을 보호하면서 명시적으로 요청한 목록 항목만 삭제합니다.
    private async void DeleteAsset_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _workspaceBusy || _closing || VideoList.SelectedItem is not VideoAssetListItem item) return;
        _workspaceBusy = true;
        try
        {
            var references = _editor.UsedAssetIds.ToHashSet();
            var archive = Path.Combine(_workspaceRoot, "Projects");
            if (Directory.Exists(archive))
                foreach (var path in Directory.EnumerateFiles(archive, "*.json"))
                {
                    var project = await new VideoProjectStore(path).LoadAsync(_lifetime.Token);
                    if (project is not null) references.UnionWith(project.Clips.Select(clip => clip.AssetId));
                }
            if (references.Contains(item.Asset.Id))
            {
                await ShowDialogAsync("사용 중인 원본", "현재 편집·실행 취소 기록 또는 보관한 프로젝트에서 사용 중입니다. 원본은 삭제하지 않았습니다.");
                return;
            }
            var message = item.Asset.Ownership == VideoAssetOwnership.Managed
                ? "앱 보관소의 영상과 연결 오디오를 삭제합니다. 이 작업은 되돌릴 수 없습니다."
                : "목록에서 제거합니다. 외부 원본 파일은 유지됩니다.";
            if (await ShowDialogAsync("선택 원본 삭제", message, "삭제") != ContentDialogResult.Primary) return;
            if (_showingSource && _sourceAsset == item.Asset.Id)
            { _sourceAsset = null; await RebuildProgramAsync(); }
            await _library.DeleteAsync(item.Asset.Id, references, _lifetime.Token);
            ReloadAssetList();
        }
        catch (Exception ex) { ShowOperationError(ex); }
        finally { _workspaceBusy = false; }
    }

    // 기존 편집본을 별도 파일로 보관한 뒤 빈 작업을 생성합니다.
    private async void NewProject_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _closing || _workspaceBusy || _dialogOpen) return;
        _workspaceBusy = true;
        try
        {
            Timeline.CancelInteraction();
            await SaveProjectAsync();
            if (_editor.Project.Clips.Count > 0)
                await new VideoProjectStore(Path.Combine(_workspaceRoot, "Projects", $"{_editor.Project.ProjectId:N}.json"))
                    .SaveAsync(_editor.Project, _lifetime.Token);
            _editor = new VideoTimelineEditor(VideoTimelineProject.Create());
            _selectedClip = null;
            await CommitChangeAsync(true);
        }
        catch (Exception ex) { ShowOperationError(ex); }
        finally { _workspaceBusy = false; }
    }

    // 원본과 자동 저장 파일의 보관 위치를 탐색기로 엽니다.
    private void OpenLibraryFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_workspaceRoot);
            Process.Start(new ProcessStartInfo { FileName = _workspaceRoot, UseShellExecute = true });
        }
        catch (Exception ex) { ShowOperationError(ex); }
    }

    // 원본 보관 용량을 보여주고 앞으로 캡처할 파일의 저장 위치만 변경합니다.
    private async void StorageSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _closed || _closing || _workspaceBusy || _dialogOpen) return;
        _workspaceBusy = true;
        try
        {
            var bytes = await Task.Run(() => _library.ManagedStorageBytes, _lifetime.Token);
            var panel = new StackPanel { Spacing = 12, MaxWidth = 480 };
            panel.Children.Add(new TextBlock { Text = $"확인 가능한 캡처 파일: {bytes / 1024d / 1024d:0.##} MB", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = _library.CurrentRecordingDirectory, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = "폴더를 변경하면 다음 캡처부터 새 위치에 보관합니다. 기존 영상은 현재 위치에 유지됩니다.", TextWrapping = TextWrapping.Wrap });
            if (await ShowDialogAsync("영상 보관 위치·용량", panel, "폴더 변경") != ContentDialogResult.Primary) return;
            var picker = new FolderPicker(AppWindow.Id) { SuggestedStartLocation = PickerLocationId.VideosLibrary };
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null || _closed) return;
            await _library.ChangeRecordingDirectoryAsync(folder.Path, _lifetime.Token);
            StatusText.Text = $"다음 캡처 보관 위치: {_library.CurrentRecordingDirectory}";
        }
        catch (Exception ex) { ShowOperationError(ex); }
        finally { _workspaceBusy = false; }
    }

    // 작은 클립에서도 원본 시작·끝을 숫자로 정확하게 입력할 수 있게 합니다.
    private async void EditClipRange_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _closed || _closing || _workspaceBusy || _dialogOpen) return;
        var clip = _editor.Project.Clips.FirstOrDefault(clip => clip.Id == _selectedClip);
        if (clip is null || FindAsset(clip.AssetId) is not { } asset) return;
        var start = new NumberBox { Header = "원본 시작 (초)", Value = clip.SourceIn.TotalSeconds, Minimum = 0, Maximum = asset.Duration.TotalSeconds,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
        var end = new NumberBox { Header = "원본 끝 (초)", Value = clip.SourceOut.TotalSeconds, Minimum = 0, Maximum = asset.Duration.TotalSeconds,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
        var panel = new StackPanel { Spacing = 12 };
        NumberBoxDragBehavior.Attach(start); NumberBoxDragBehavior.Attach(end);
        panel.Children.Add(start); panel.Children.Add(end);
        try
        {
            if (await ShowDialogAsync("클립 구간", panel, "적용") == ContentDialogResult.Primary)
                await RunEditAsync(() => _editor.Trim(clip.Id, TimeSpan.FromSeconds(start.Value), TimeSpan.FromSeconds(end.Value), asset.Duration));
        }
        catch (Exception ex) { ShowOperationError(ex); }
    }

    // 출력 화면의 크기와 유리수 프레임률을 프로젝트에 저장합니다.
    private async void ProjectSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _closed || _closing || _workspaceBusy || _dialogOpen) return;
        var settings = _editor.Project.Settings;
        var width = new NumberBox { Header = "가로 (px)", Value = settings.Width, Minimum = 2, Maximum = 16384, SmallChange = 2 };
        var height = new NumberBox { Header = "세로 (px)", Value = settings.Height, Minimum = 2, Maximum = 16384, SmallChange = 2 };
        var frameRate = new ComboBox { Header = "프로젝트 프레임률", HorizontalAlignment = HorizontalAlignment.Stretch };
        frameRate.Items.Add($"유지 ({(double)settings.FrameRateNumerator / settings.FrameRateDenominator:0.###} fps)");
        foreach (var text in new[] { "24", "25", "29.97 (30000/1001)", "30", "50", "59.94 (60000/1001)", "60" }) frameRate.Items.Add(text);
        frameRate.SelectedIndex = 0;
        NumberBoxDragBehavior.Attach(width); NumberBoxDragBehavior.Attach(height);
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(width); panel.Children.Add(height); panel.Children.Add(frameRate);
        panel.Children.Add(new TextBlock { Text = "다른 크기의 영상은 비율을 유지하며 빈 공간을 채웁니다.", TextWrapping = TextWrapping.Wrap });
        try
        {
            if (await ShowDialogAsync("영상 크기·프레임률", panel, "적용") != ContentDialogResult.Primary) return;
            var rates = new[] { (settings.FrameRateNumerator, settings.FrameRateDenominator), (24, 1), (25, 1), (30000, 1001), (30, 1), (50, 1), (60000, 1001), (60, 1) };
            var rate = rates[frameRate.SelectedIndex];
            var newSettings = settings with { Width = checked((int)width.Value / 2 * 2), Height = checked((int)height.Value / 2 * 2),
                FrameRateNumerator = rate.Item1, FrameRateDenominator = rate.Item2 };
            await RunEditAsync(() => _editor.SetSettings(newSettings));
        }
        catch (Exception ex) { ShowOperationError(ex); }
    }

    // 포커스가 목록 내부에 있는지 확인해 Delete가 원본에 전달되지 않게 합니다.
    private static bool IsInside(DependencyObject? child, DependencyObject parent)
    {
        while (child is not null)
        {
            if (ReferenceEquals(child, parent)) return true;
            child = VisualTreeHelper.GetParent(child);
        }
        return false;
    }

    private sealed class VideoAssetListItem : INotifyPropertyChanged
    {
        public VideoAsset Asset { get; }
        public string Name => Asset.Name;
        public string Details => $"{VideoTimelineControl.FormatTime(Asset.Duration.TotalSeconds)} · {(VideoLibraryStore.IsAvailable(Asset) ? Asset.AudioKind == VideoAudioKind.None ? "영상" : "오디오 포함" : "원본 없음")}";
        public string Created => Asset.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        public bool Loading { get; set; }
        private BitmapImage? _thumbnail;
        public event PropertyChangedEventHandler? PropertyChanged;
        public BitmapImage? Thumbnail
        {
            get => _thumbnail;
            set { _thumbnail = value; PropertyChanged?.Invoke(this, new(nameof(Thumbnail))); }
        }
        // 목록은 원본 메타데이터와 작은 표시용 썸네일만 보관합니다.
        public VideoAssetListItem(VideoAsset asset) => Asset = asset;
    }
}
