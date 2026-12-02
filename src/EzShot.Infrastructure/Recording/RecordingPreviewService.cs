using EzShot.Core.Capture;
using EzShot.Core.Recording;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Recording;

public sealed class RecordingPreviewService
{
    private readonly TempRecordingStore _recordingStore;
    // 미리보기 출력은 외부 실행 파일 없이 공통 Rust 변환기로 처리합니다.
    public RecordingPreviewService(TempRecordingStore recordingStore)
    {
        _recordingStore = recordingStore ?? throw new ArgumentNullException(nameof(recordingStore));
    }

    // 이전 생성자 호출은 허용하되 제거 대상 프로세스 실행기로 돌아가지 않습니다.
    public RecordingPreviewService(TempRecordingStore recordingStore, IRecordingProcessRunner processRunner) : this(recordingStore)
    { ArgumentNullException.ThrowIfNull(processRunner); }

    // 원래 미리보기의 720p·최대 15FPS·무음 조건을 보존하며 실패한 작업 파일만 정리합니다.
    public async Task<string> CreatePreviewAsync(
        string videoPath,
        ScreenRect sourceRect,
        int sourceFrameRate,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(videoPath))
        {
            throw new ArgumentException("녹화 파일 경로는 비어 있을 수 없습니다.", nameof(videoPath));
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
        try
        {
            var info = await NativeVideoReader.ReadMetadataAsync(videoPath, cancellationToken).ConfigureAwait(false);
            double scale = Math.Min(1, Math.Min(1280d / sourceRect.Width, 720d / sourceRect.Height));
            var settings = new NativeTranscodeSettings((uint)Math.Max(1, (int)Math.Round(sourceRect.Width * scale)),
                (uint)Math.Max(1, (int)Math.Round(sourceRect.Height * scale)), (uint)Math.Min(sourceFrameRate, 15), 1,
                2_000_000, 160_000, 0, 256, 0, info.DurationTicks, 1);
            await new NativeRecordingExporter().ExportAsync(new(videoPath, previewPath, settings), null, cancellationToken).ConfigureAwait(false);
            return previewPath;
        }
        catch
        {
            _recordingStore.DeleteIfExists(previewPath);
            throw;
        }
    }
}
