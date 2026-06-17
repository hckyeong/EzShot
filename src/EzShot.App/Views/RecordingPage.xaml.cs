using EzShot.App.Services;
using EzShot.Core.Capture;
using EzShot.Core.Recording;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace EzShot.App.Views;

public sealed partial class RecordingPage : Page
{
    public RecordingPage()
    {
        InitializeComponent();
    }

    private async Task<PreparedRecordingSave?> PrepareRecordingSaveAsync(
        TimeSpan actualDuration,
        ScreenRect sourceRect,
        string rawVideoPath,
        bool includeSystemAudio)
    {
        if (string.IsNullOrWhiteSpace(rawVideoPath))
        {
            throw new ArgumentException("원본 녹화 파일 경로는 비어 있을 수 없습니다.", nameof(rawVideoPath));
        }

        var dialog = new RecordingSaveDialog(actualDuration, sourceRect, includeSystemAudio)
        {
            XamlRoot = XamlRoot
        };

        var dialogResult = await dialog.ShowAsync();
        if (dialogResult != ContentDialogResult.Primary)
        {
            RecordingStatusText.Text = "녹화 저장이 취소되었습니다.";
            return null;
        }

        var selection = dialog.CreateSelection();
        var outputPath = await PickSavePathAsync(selection);
        if (outputPath is null)
        {
            RecordingStatusText.Text = "녹화 저장 위치 선택이 취소되었습니다.";
            return null;
        }

        var ffmpegArguments = BuildFfmpegArguments(rawVideoPath, outputPath, sourceRect, selection);
        return new PreparedRecordingSave(outputPath, selection, ffmpegArguments);
    }

    private async Task<string?> PickSavePathAsync(RecordingSaveSelection selection)
    {
        if (AppServices.MainWindow is not { } window)
        {
            RecordingStatusText.Text = "저장 대화상자를 열 수 없습니다.";
            return null;
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.VideosLibrary,
            SuggestedFileName = $"EzShot_{DateTimeOffset.Now:yyyyMMdd_HHmmss}"
        };
        picker.FileTypeChoices.Add(selection.FileTypeDescription, new List<string> { selection.FileExtension });

        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(window));
        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }

    private static string BuildFfmpegArguments(
        string rawVideoPath,
        string outputPath,
        ScreenRect sourceRect,
        RecordingSaveSelection selection)
    {
        return selection.Format == RecordingSaveFormat.Gif
            ? FfmpegCommandBuilder.BuildGifArgs(rawVideoPath, outputPath, sourceRect, selection.GifQuality)
            : FfmpegCommandBuilder.BuildMp4Args(rawVideoPath, outputPath, sourceRect, selection.Mp4Quality);
    }
}

internal sealed record PreparedRecordingSave(
    string OutputPath,
    RecordingSaveSelection Selection,
    string FfmpegArguments);
