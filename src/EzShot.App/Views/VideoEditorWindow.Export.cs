using EzShot.Core.VideoLibrary;
using EzShot.Core.VideoEditing;
using EzShot.App.Services;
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

    // 직접 입력 FPS와 현재 미리보기 프록시 프리셋을 선택하여 편집본을 출력합니다.
    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _closed || _closing || _workspaceBusy || _exportCancellation is not null || !_editor.Project.HasContent || _dialogOpen) return;
        try
        {
            var divisor = _previewQualityDivisor;
            var previewLimit = _previewFrameRateLimit;
            var settings = _editor.Project.Settings;
            var preferences = _rememberPreferences ? AppServices.Preferences : new EzShot.Core.Settings.EditorPreferences();
            var previewSettings = VideoPreviewFrameRate.CreateProject(_editor.Project, previewLimit).Settings;
            var dimensions = GetPreviewDimensions(settings.Width, settings.Height);
            var preset = new ComboBox { Header = "출력 프리셋", HorizontalAlignment = HorizontalAlignment.Stretch };
            preset.Items.Add("일반 내보내기"); preset.Items.Add("프록시 · 현재 미리보기"); preset.SelectedIndex = 0;
            var format = new ComboBox { Header = "파일 형식", HorizontalAlignment = HorizontalAlignment.Stretch };
            format.Items.Add("MP4 동영상"); format.Items.Add("GIF 이미지"); format.SelectedIndex = preferences.ExportFormat;
            var scale = new ComboBox { Header = "해상도 배율", HorizontalAlignment = HorizontalAlignment.Stretch };
            scale.Items.Add("100%"); scale.Items.Add("75%"); scale.Items.Add("50%"); scale.SelectedIndex = preferences.ExportScale;
            var fps = new NumberBox { Header = "저장 FPS", Minimum = 1, Maximum = 240, SmallChange = 1,
                Value = preferences.ExportFps > 0 ? preferences.ExportFps : (double)settings.FrameRateNumerator / settings.FrameRateDenominator,
                ValidationMode = NumberBoxValidationMode.Disabled, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
            var bitrate = new NumberBox { Header = "MP4 비트레이트 (Mbps)", Minimum = .1, Maximum = 200, Value = preferences.ExportMbps,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
            var palette = new ComboBox { Header = "GIF 팔레트 색 수", HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
            foreach (var value in new[] { 256, 128, 64, 32 }) palette.Items.Add(value.ToString());
            palette.SelectedIndex = preferences.ExportPalette;
            bitrate.Visibility = format.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            palette.Visibility = format.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            format.SelectionChanged += (_, _) => { bitrate.Visibility = format.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
                palette.Visibility = format.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed; };
            var proxyNotice = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 360, Visibility = Visibility.Collapsed,
                Text = $"미리보기 {dimensions.Width} × {dimensions.Height} · {(double)previewSettings.FrameRateNumerator / previewSettings.FrameRateDenominator:0.###} FPS의 MP4로 저장합니다. RAM 캐시를 재사용하고 없는 프레임만 렌더합니다." };
            var normalFps = fps.Value;
            preset.SelectionChanged += (_, _) =>
            {
                var proxy = preset.SelectedIndex == 1;
                if (proxy) { normalFps = fps.Value; format.SelectedIndex = 0; }
                format.IsEnabled = scale.IsEnabled = fps.IsEnabled = !proxy;
                scale.Visibility = proxy ? Visibility.Collapsed : Visibility.Visible;
                fps.Value = proxy ? (double)previewSettings.FrameRateNumerator / previewSettings.FrameRateDenominator : normalFps;
                proxyNotice.Visibility = proxy ? Visibility.Visible : Visibility.Collapsed;
            };
            preset.SelectedIndex = preferences.ExportPreset;
            var panel = new StackPanel { Spacing = 12, MinWidth = 310 };
            NumberBoxDragBehavior.Attach(bitrate);
            NumberBoxDragBehavior.Attach(fps);
            ToolTipService.SetToolTip(fps, "1~240 FPS · 소수점 세 자리까지 직접 입력");
            foreach (var control in new Control[] { preset, format, scale, fps, bitrate, palette }) panel.Children.Add(control);
            panel.Children.Add(proxyNotice);
            if (await ShowDialogAsync("편집 영상 내보내기", panel, "저장 위치 선택") != ContentDialogResult.Primary || _closed) return;
            var gif = format.SelectedIndex == 1;
            var proxy = preset.SelectedIndex == 1;
            var rate = proxy ? new VideoExportFrameRate(previewSettings.FrameRateNumerator, previewSettings.FrameRateDenominator)
                : VideoExportFrameRate.FromInput(fps.Value, settings.FrameRateNumerator, settings.FrameRateDenominator);
            var options = new VideoTimelineExportOptions
            {
                Format = gif ? VideoTimelineExportFormat.Gif : VideoTimelineExportFormat.Mp4,
                Scale = proxy ? 1d / divisor : new[] { 1d, .75, .5 }[scale.SelectedIndex],
                FrameRate = rate.Numerator,
                FrameRateDenominator = rate.Denominator,
                VideoBitrate = checked((int)(bitrate.Value * 1_000_000)),
                PaletteSize = new[] { 256, 128, 64, 32 }[palette.SelectedIndex]
            };
            var picker = new FileSavePicker(AppWindow.Id) { SuggestedStartLocation = PickerLocationId.VideosLibrary,
                SuggestedFileName = $"EzShot_{(proxy ? "Proxy" : "Edit")}_{DateTime.Now:yyyyMMdd_HHmmss}" };
            picker.FileTypeChoices.Add(gif ? "GIF 이미지" : "MP4 동영상", new List<string> { gif ? ".gif" : ".mp4" });
            if (preferences.ExportDirectory is { } folder && Directory.Exists(folder)) picker.SuggestedFolder = folder;
            var file = await picker.PickSaveFileAsync();
            if (file is null || _closed) return;
            if (_rememberPreferences) await AppServices.UpdatePreferencesAsync(p => p with
            {
                ExportPreset = preset.SelectedIndex, ExportFormat = format.SelectedIndex, ExportScale = scale.SelectedIndex,
                ExportFps = proxy ? normalFps : fps.Value, ExportMbps = bitrate.Value, ExportPalette = palette.SelectedIndex,
                ExportDirectory = Path.GetDirectoryName(file.Path)
            });
            _exportTask = proxy ? ExportProxySnapshotAsync(file.Path, options, divisor, previewLimit) : ExportSnapshotAsync(file.Path, options);
            await _exportTask;
        }
        catch (Exception ex) { ShowOperationError(ex); }
    }

    // 일반 출력은 기존 옵션과 호출 계약을 유지합니다.
    private Task ExportSnapshotAsync(string outputPath, VideoTimelineExportOptions options) => ExportSnapshotCoreAsync(outputPath, options, null, 0);

    // 프록시 출력은 선택 당시의 미리보기 설정을 고정합니다.
    private Task ExportProxySnapshotAsync(string outputPath, VideoTimelineExportOptions options, int divisor, int frameRateLimit) =>
        ExportSnapshotCoreAsync(outputPath, options, divisor, frameRateLimit);

    // 출력 시작 시의 프로젝트와 원본 사용권을 고정하여 편집·삭제와 분리합니다.
    private async Task ExportSnapshotCoreAsync(string outputPath, VideoTimelineExportOptions options, int? proxyDivisor, int frameRateLimit)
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
            var detail = "";
            if (proxyDivisor is { } divisor)
                detail = await ExportCachedPreviewAsync(snapshot, assets, outputPath, options, divisor, frameRateLimit, progress, cancellation.Token);
            else await _media.ExportAsync(snapshot, assets, outputPath, options, progress, cancellation.Token);
            if (!_closed) StatusText.Text = $"내보내기 완료{detail}: {outputPath}";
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
                ExportButton.IsEnabled = _editor.Project.HasContent;
            }
        }
    }

    // 동일한 합성 계획의 캐시만 재사용하며 출력 전용 누락 렌더러를 종료까지 소유합니다.
    private async Task<string> ExportCachedPreviewAsync(VideoTimelineProject snapshot, IReadOnlyDictionary<Guid, VideoAsset> assets,
        string outputPath, VideoTimelineExportOptions options, int divisor, int frameRateLimit,
        IProgress<FfmpegProgress> progress, CancellationToken token)
    {
        var preview = VideoPreviewFrameRate.CreateProject(snapshot, frameRateLimit);
        var (width, height) = VideoPreviewQuality.GetDimensions(snapshot.CanvasBounds.Width, snapshot.CanvasBounds.Height, divisor);
        var paths = snapshot.Clips.Select(c => c.AssetId).Distinct().ToDictionary(id => id, id => assets[id].VideoPath);
        var plan = CreatePreviewRenderPlan(preview, paths, assets, width, height, divisor);
        var frames = new VideoCompositionFrameSource(preview, paths, width, height, assets);
        try
        {
            using var session = await _previewMemoryController.RegisterSessionAsync(plan.Profile.FrameBytes, false, token,
                scratchBytes: snapshot.Effects.Count == 0 ? 0 : plan.Profile.FrameBytes * 4);
            var source = new VideoCachedExportFrames(plan, _previewFrameCache, frames.RenderIntoAsync);
            await Task.Run(() => _media.ExportPreviewAsync(snapshot, assets, outputPath, options, plan.Profile, plan.TotalFrames,
                source.WriteFrameAsync, progress, token), token);
            return $" · 캐시 {source.ReusedFrames}프레임 재사용 · {source.RenderedFrames}프레임 추가 렌더";
        }
        finally { frames.Dispose(); await frames.Completion; }
    }

    // 출력 작업만 취소하고 라이브러리와 현재 편집본은 유지합니다.
    private void CancelExport_Click(object sender, RoutedEventArgs e) => _exportCancellation?.Cancel();
}
