using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.Recording;
using EzShot.Infrastructure.VideoEditing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private CancellationTokenSource? _exportCancellation;
    private Task? _exportTask;

    // 기존 저장 옵션에 해당하는 형식·크기·FPS·품질을 선택하고 편집본을 출력합니다.
    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _closed || _closing || _workspaceBusy || _exportCancellation is not null || _editor.Project.Clips.Count == 0 || _dialogOpen) return;
        try
        {
            var format = new ComboBox { Header = "파일 형식", HorizontalAlignment = HorizontalAlignment.Stretch };
            format.Items.Add("MP4 동영상"); format.Items.Add("GIF 이미지"); format.SelectedIndex = 0;
            var scale = new ComboBox { Header = "해상도 배율", HorizontalAlignment = HorizontalAlignment.Stretch };
            scale.Items.Add("100%"); scale.Items.Add("75%"); scale.Items.Add("50%"); scale.SelectedIndex = 0;
            var fps = new ComboBox { Header = "저장 FPS", HorizontalAlignment = HorizontalAlignment.Stretch };
            fps.Items.Add($"프로젝트 ({(double)_editor.Project.Settings.FrameRateNumerator / _editor.Project.Settings.FrameRateDenominator:0.###})");
            foreach (var value in new[] { 15, 24, 30, 60 }) fps.Items.Add(value.ToString());
            fps.SelectedIndex = 0;
            var bitrate = new NumberBox { Header = "MP4 비트레이트 (Mbps)", Minimum = .1, Maximum = 200, Value = 8,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
            var palette = new ComboBox { Header = "GIF 팔레트 색 수", HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
            foreach (var value in new[] { 256, 128, 64, 32 }) palette.Items.Add(value.ToString());
            palette.SelectedIndex = 0;
            format.SelectionChanged += (_, _) => { bitrate.Visibility = format.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
                palette.Visibility = format.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed; };
            var panel = new StackPanel { Spacing = 12, MinWidth = 310 };
            NumberBoxDragBehavior.Attach(bitrate);
            foreach (var control in new Control[] { format, scale, fps, bitrate, palette }) panel.Children.Add(control);
            if (await ShowDialogAsync("편집 영상 내보내기", panel, "저장 위치 선택") != ContentDialogResult.Primary || _closed) return;
            var gif = format.SelectedIndex == 1;
            var options = new VideoTimelineExportOptions
            {
                Format = gif ? VideoTimelineExportFormat.Gif : VideoTimelineExportFormat.Mp4,
                Scale = new[] { 1d, .75, .5 }[scale.SelectedIndex],
                FrameRate = fps.SelectedIndex == 0 ? null : new[] { 15, 24, 30, 60 }[fps.SelectedIndex - 1],
                VideoBitrate = checked((int)(bitrate.Value * 1_000_000)),
                PaletteSize = new[] { 256, 128, 64, 32 }[palette.SelectedIndex]
            };
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedStartLocation = PickerLocationId.VideosLibrary,
                SuggestedFileName = $"EzShot_Edit_{DateTime.Now:yyyyMMdd_HHmmss}" };
            picker.FileTypeChoices.Add(gif ? "GIF 이미지" : "MP4 동영상", new List<string> { gif ? ".gif" : ".mp4" });
            var file = await picker.PickSaveFileAsync();
            if (file is null || _closed) return;
            _exportTask = ExportSnapshotAsync(file.Path, options);
            await _exportTask;
        }
        catch (Exception ex) { ShowOperationError(ex); }
    }

    // 출력 시작 시의 프로젝트와 원본 사용권을 고정하여 편집·삭제와 분리합니다.
    private async Task ExportSnapshotAsync(string outputPath, VideoTimelineExportOptions options)
    {
        var snapshot = _editor.Project;
        var assets = _library.Assets.ToDictionary(asset => asset.Id);
        var leases = new List<IDisposable>();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _exportCancellation = cancellation;
        ExportButton.IsEnabled = false;
        CancelExportButton.Visibility = Visibility.Visible;
        ExportProgress.Visibility = Visibility.Visible;
        ExportProgress.Value = 0;
        StatusText.Text = "편집 영상을 내보내는 중입니다.";
        try
        {
            foreach (var id in snapshot.Clips.Select(clip => clip.AssetId).Distinct())
            {
                leases.Add(_library.AcquireLease(id));
                if (!assets.ContainsKey(id)) throw new FileNotFoundException("출력에 필요한 원본을 찾을 수 없습니다.");
            }
            var progress = new Progress<FfmpegProgress>(value =>
            {
                if (!_closed) ExportProgress.Value = value.Percentage;
            });
            await _media.ExportAsync(snapshot, assets, outputPath, options, progress, cancellation.Token);
            if (!_closed) StatusText.Text = $"내보내기 완료: {outputPath}";
        }
        catch (OperationCanceledException) { if (!_closed) StatusText.Text = "내보내기를 취소했습니다. 원본과 편집 내용은 보존했습니다."; }
        catch (Exception ex) { ShowOperationError(ex); }
        finally
        {
            foreach (var lease in leases) lease.Dispose();
            _exportCancellation = null;
            if (!_closed)
            {
                CancelExportButton.Visibility = Visibility.Collapsed;
                ExportProgress.Visibility = Visibility.Collapsed;
                ExportButton.IsEnabled = _editor.Project.Clips.Count > 0;
            }
        }
    }

    // 출력 작업만 취소하고 라이브러리와 현재 편집본은 유지합니다.
    private void CancelExport_Click(object sender, RoutedEventArgs e) => _exportCancellation?.Cancel();
}
