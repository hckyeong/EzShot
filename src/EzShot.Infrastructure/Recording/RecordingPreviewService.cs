using EzShot.Core.Capture;
using EzShot.Core.Recording;

namespace EzShot.Infrastructure.Recording;

public sealed class RecordingPreviewService
{
    private readonly TempRecordingStore _recordingStore;
    private readonly IRecordingProcessRunner _processRunner;

    public RecordingPreviewService(TempRecordingStore recordingStore, IRecordingProcessRunner processRunner)
    {
        _recordingStore = recordingStore ?? throw new ArgumentNullException(nameof(recordingStore));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
    }

    public async Task<string> CreatePreviewAsync(
        string rawVideoPath,
        ScreenRect sourceRect,
        int sourceFrameRate,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rawVideoPath))
        {
            throw new ArgumentException("원본 녹화 파일 경로는 비어 있을 수 없습니다.", nameof(rawVideoPath));
        }

        if (sourceRect.Width <= 0 || sourceRect.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceRect), "녹화 영역 크기는 0보다 커야 합니다.");
        }

        if (sourceFrameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceFrameRate), "FPS는 0보다 커야 합니다.");
        }

        var previewPath = _recordingStore.CreatePreviewVideoPath();
        var arguments = FfmpegCommandBuilder.BuildPreviewMp4Args(
            rawVideoPath,
            previewPath,
            sourceRect,
            sourceFrameRate);

        try
        {
            await _processRunner.RunAsync(arguments, cancellationToken).ConfigureAwait(false);
            return previewPath;
        }
        catch
        {
            _recordingStore.DeleteIfExists(previewPath);
            throw;
        }
    }
}
