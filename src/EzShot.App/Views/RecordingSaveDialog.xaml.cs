using EzShot.Core.Capture;
using EzShot.Core.Recording;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using Windows.Media.Core;
using Windows.Storage;

namespace EzShot.App.Views;

public sealed partial class RecordingSaveDialog : ContentDialog
{
    private readonly TimeSpan _duration;
    private readonly ScreenRect _sourceRect;
    private readonly bool _includeSystemAudio;
    private readonly Func<CancellationToken, Task<string>> _createPreviewAsync;
    private readonly string? _lastRecordingSaveDirectory;
    private readonly CancellationTokenSource _previewCancellation = new();

    private string? _previewPath;
    private bool _isClosed;

    public RecordingSaveDialog(TimeSpan duration, ScreenRect sourceRect, bool includeSystemAudio)
        : this(
            duration,
            sourceRect,
            includeSystemAudio,
            _ => Task.FromException<string>(
                new InvalidOperationException("미리보기 생성 함수가 연결되지 않았습니다.")),
            null)
    {
    }

    public RecordingSaveDialog(
        TimeSpan duration,
        ScreenRect sourceRect,
        bool includeSystemAudio,
        Func<CancellationToken, Task<string>> createPreviewAsync,
        string? lastRecordingSaveDirectory)
    {
        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceRect), "녹화 영역 크기는 0보다 커야 합니다.");
        }

        InitializeComponent();

        _duration = duration > TimeSpan.Zero ? duration : TimeSpan.Zero;
        _sourceRect = sourceRect;
        _includeSystemAudio = includeSystemAudio;
        _createPreviewAsync = createPreviewAsync ?? throw new ArgumentNullException(nameof(createPreviewAsync));
        _lastRecordingSaveDirectory = lastRecordingSaveDirectory;

        DurationText.Text = $"녹화 시간: {FormatDuration(_duration)}";
        FormatComboBox.SelectionChanged += SaveOption_SelectionChanged;
        PresetComboBox.SelectionChanged += SaveOption_SelectionChanged;
        Loaded += RecordingSaveDialog_Loaded;
        Closed += RecordingSaveDialog_Closed;
        OpenLastFolderButton.IsEnabled = CanOpenFolder(_lastRecordingSaveDirectory);
        UpdateEstimate();
    }

    public RecordingSaveFormat SelectedFormat => FormatComboBox.SelectedIndex == 1
        ? RecordingSaveFormat.Gif
        : RecordingSaveFormat.Mp4;

    public RecordingPreset SelectedPreset => PresetComboBox.SelectedIndex switch
    {
        0 => RecordingPreset.SmallSize,
        2 => RecordingPreset.HighQuality,
        _ => RecordingPreset.Balanced
    };

    public string? PreviewPath => _previewPath;

    public RecordingSaveSelection CreateSelection()
    {
        var preset = SelectedPreset;
        return SelectedFormat == RecordingSaveFormat.Gif
            ? RecordingSaveSelection.ForGif(preset, CreateGifQuality(_sourceRect, preset))
            : RecordingSaveSelection.ForMp4(preset, CreateMp4Quality(_sourceRect, preset, _includeSystemAudio));
    }

    private void RecordingSaveDialog_Loaded(object sender, RoutedEventArgs e)
    {
        _ = LoadPreviewAsync();
    }

    private void RecordingSaveDialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        _isClosed = true;
        _previewCancellation.Cancel();
        PreviewPlayer.Source = null;
        _previewCancellation.Dispose();
    }

    private async Task LoadPreviewAsync()
    {
        var cancellationToken = _previewCancellation.Token;
        PreviewPlayer.Visibility = Visibility.Collapsed;
        PreviewStatusText.Visibility = Visibility.Visible;
        PreviewStatusText.Text = "미리보기 생성 중...";

        try
        {
            _previewPath = await _createPreviewAsync(cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            if (_isClosed)
            {
                return;
            }

            var file = await StorageFile.GetFileFromPathAsync(_previewPath);
            cancellationToken.ThrowIfCancellationRequested();
            if (_isClosed)
            {
                return;
            }

            PreviewPlayer.Source = MediaSource.CreateFromStorageFile(file);
            PreviewPlayer.Visibility = Visibility.Visible;
            PreviewStatusText.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            PreviewPlayer.Visibility = Visibility.Collapsed;
            PreviewStatusText.Visibility = Visibility.Visible;
            PreviewStatusText.Text = $"미리보기를 생성할 수 없습니다. 저장은 계속 진행할 수 있습니다.{Environment.NewLine}{ex.Message}";
        }
    }

    private void SaveOption_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateEstimate();
    }

    private void OpenLastFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanOpenFolder(_lastRecordingSaveDirectory))
        {
            FolderStatusText.Text = "최근 저장 폴더가 없습니다.";
            OpenLastFolderButton.IsEnabled = false;
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _lastRecordingSaveDirectory!,
                UseShellExecute = true
            });
            FolderStatusText.Text = string.Empty;
        }
        catch (Exception ex)
        {
            FolderStatusText.Text = $"저장 폴더를 열 수 없습니다. {ex.Message}";
        }
    }

    private void UpdateEstimate()
    {
        var selection = CreateSelection();
        if (selection.Format == RecordingSaveFormat.Mp4)
        {
            var bytes = RecordingSizeEstimator.EstimateMp4Bytes(selection.Mp4Quality, _duration);
            QualitySummaryText.Text = FormatMp4Summary(selection.Mp4Quality);
            EstimatedSizeText.Text = $"예상 용량: {FormatBytes(bytes)}";
            AudioPolicyText.Text = selection.Mp4Quality.IncludeSystemAudio
                ? "MP4 예상 용량은 시스템 소리 비트레이트를 포함합니다."
                : "MP4 예상 용량은 현재 영상 스트림 기준입니다.";
            return;
        }

        var range = RecordingSizeEstimator.EstimateGifBytesRange(selection.GifQuality, _duration);
        QualitySummaryText.Text = FormatGifSummary(selection.GifQuality);
        EstimatedSizeText.Text = $"예상 용량: {FormatBytes(range.MinBytes)} - {FormatBytes(range.MaxBytes)}";
        AudioPolicyText.Text = "GIF 저장은 오디오를 포함하지 않습니다.";
    }

    private static bool CanOpenFolder(string? folderPath)
    {
        return !string.IsNullOrWhiteSpace(folderPath) && Directory.Exists(folderPath);
    }

    private static Mp4Quality CreateMp4Quality(ScreenRect sourceRect, RecordingPreset preset, bool includeSystemAudio)
    {
        var (maxWidth, maxHeight, fps, videoBitrate, audioBitrate) = preset switch
        {
            RecordingPreset.SmallSize => (1280, 720, 24, 2_500_000, 128_000),
            RecordingPreset.HighQuality => (2560, 1440, 60, 12_000_000, 192_000),
            _ => (1920, 1080, 30, 6_000_000, 160_000)
        };
        var (width, height) = FitWithin(sourceRect.Width, sourceRect.Height, maxWidth, maxHeight);
        (width, height) = EnsureEvenDimensions(width, height);

        return new Mp4Quality(
            width,
            height,
            fps,
            videoBitrate,
            audioBitrate,
            includeSystemAudio);
    }

    private static GifQuality CreateGifQuality(ScreenRect sourceRect, RecordingPreset preset)
    {
        var (maxWidth, maxHeight, fps, paletteQuality) = preset switch
        {
            RecordingPreset.SmallSize => (960, 540, 8, GifPaletteQuality.SmallSize),
            RecordingPreset.HighQuality => (1920, 1080, 15, GifPaletteQuality.HighQuality),
            _ => (1280, 720, 12, GifPaletteQuality.Balanced)
        };
        var (width, height) = FitWithin(sourceRect.Width, sourceRect.Height, maxWidth, maxHeight);

        return new GifQuality(width, height, fps, paletteQuality);
    }

    private static (int Width, int Height) FitWithin(int sourceWidth, int sourceHeight, int maxWidth, int maxHeight)
    {
        if (sourceWidth <= maxWidth && sourceHeight <= maxHeight)
        {
            return (sourceWidth, sourceHeight);
        }

        var scale = Math.Min((double)maxWidth / sourceWidth, (double)maxHeight / sourceHeight);
        return (Math.Max(1, (int)Math.Round(sourceWidth * scale)), Math.Max(1, (int)Math.Round(sourceHeight * scale)));
    }

    private static (int Width, int Height) EnsureEvenDimensions(int width, int height)
    {
        return (MakeEven(width), MakeEven(height));
    }

    private static int MakeEven(int value)
    {
        if (value <= 2)
        {
            return 2;
        }

        return value % 2 == 0 ? value : value - 1;
    }

    private static string FormatMp4Summary(Mp4Quality quality)
    {
        return $"{quality.Width}x{quality.Height}, {quality.Fps} FPS, 영상 {quality.VideoBitrateBitsPerSecond / 1_000_000d:F1} Mbps";
    }

    private static string FormatGifSummary(GifQuality quality)
    {
        var palette = quality.PaletteQuality switch
        {
            GifPaletteQuality.SmallSize => "작은 용량 팔레트",
            GifPaletteQuality.HighQuality => "고화질 팔레트",
            _ => "균형 팔레트"
        };

        return $"{quality.Width}x{quality.Height}, {quality.Fps} FPS, {palette}";
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
        {
            return $"{(int)duration.TotalHours}시간 {duration.Minutes}분 {duration.Seconds}초";
        }

        if (duration.TotalMinutes >= 1)
        {
            return $"{duration.Minutes}분 {duration.Seconds}초";
        }

        return $"{duration.Seconds}초";
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 MB";
        }

        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var unitIndex = 0;
        var value = (double)bytes;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return value >= 10 ? $"{value:F0} {units[unitIndex]}" : $"{value:F1} {units[unitIndex]}";
    }
}

public enum RecordingSaveFormat
{
    Mp4,
    Gif
}

public sealed record RecordingSaveSelection(
    RecordingSaveFormat Format,
    RecordingPreset Preset,
    Mp4Quality Mp4Quality,
    GifQuality GifQuality)
{
    public string FileExtension => Format == RecordingSaveFormat.Gif ? ".gif" : ".mp4";

    public string FileTypeDescription => Format == RecordingSaveFormat.Gif
        ? "GIF 이미지"
        : "MP4 동영상";

    public static RecordingSaveSelection ForMp4(RecordingPreset preset, Mp4Quality quality)
    {
        return new RecordingSaveSelection(
            RecordingSaveFormat.Mp4,
            preset,
            quality,
            default);
    }

    public static RecordingSaveSelection ForGif(RecordingPreset preset, GifQuality quality)
    {
        return new RecordingSaveSelection(
            RecordingSaveFormat.Gif,
            preset,
            default,
            quality);
    }
}
