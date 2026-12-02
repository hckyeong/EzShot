using System.Runtime.InteropServices;
using EzShot.Core.Capture;
using EzShot.Core.Recording;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Recording;

public sealed class NativeRecordingEncoderProbe
{
    // 등록된 MFT 제조사 목록을 조회하되 실제 저장 성공 여부와 구분합니다.
    public async Task<IReadOnlySet<RealtimeRecordingEncoderKind>> ReadAvailableEncodersAsync(CancellationToken cancellationToken)
    {
        uint mask = await NativeRecordingWriter.GetAvailableEncodersAsync(cancellationToken).ConfigureAwait(false);
        return RecordingEncoderSelectionPolicy.GetCandidates().Where(value => (mask & (1u << (int)value)) != 0).ToHashSet();
    }

    // 실제 크기와 사용자 설정으로 합성 영상을 저장하고 Rust 디코더로 시작·끝 출력을 확인합니다.
    public async Task<RecordingEncoderProbeResult> ValidateAsync(ScreenRect rect, RealtimeRecordingEncodingOptions options,
        CancellationToken cancellationToken)
    {
        string? file = null;
        string stage = "환경";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        try
        {
            var settings = NativeScreenRecorder.ConvertOptions(rect, options);
            token.ThrowIfCancellationRequested();
            var directory = Path.Combine(Path.GetTempPath(), "EzShot", "EncoderProbes");
            Directory.CreateDirectory(directory);
            file = Path.Combine(directory, $"native-{Guid.NewGuid():N}.mkv");
            stage = "인코딩";
            byte[] pixels = new byte[checked((int)((ulong)settings.Width * settings.Height * 4))];
            using (var writer = await NativeRecordingWriter.OpenAsync(file, settings, token).ConfigureAwait(false))
            {
                for (int frame = 0; frame < 30; frame++)
                    await writer.WriteFrameAsync(pixels, token).ConfigureAwait(false);
                if (await writer.FinishAsync(token).ConfigureAwait(false) != 30)
                    return new(false, RecordingEncoderProbeFailureKind.InvalidOutput, null, "기록된 프레임 수가 다릅니다.", stage);
            }
            stage = "디코딩";
            using var reader = await NativeVideoReader.OpenAsync(file, token).ConfigureAwait(false);
            var first = await reader.ReadFrameAsync(pixels, 0, token).ConfigureAwait(false);
            var last = await reader.ReadFrameAsync(pixels, 29L * TimeSpan.TicksPerSecond / settings.FrameRate, token).ConfigureAwait(false);
            bool valid = reader.Info.Width == settings.Width && reader.Info.Height == settings.Height && first is not null && last is not null
                && first.Value.TimestampTicks == 0 && last.Value.TimestampTicks > 0;
            return new(valid, valid ? RecordingEncoderProbeFailureKind.None : RecordingEncoderProbeFailureKind.InvalidOutput,
                null, valid ? "" : "녹화 출력의 크기 또는 시작·끝 프레임을 확인하지 못했습니다.", stage);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { return new(false, RecordingEncoderProbeFailureKind.Timeout, null, "인코더 저장 검사 제한 시간을 초과했습니다.", stage); }
        catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            bool storage = error is IOException or UnauthorizedAccessException || error.HResult is unchecked((int)0x80070005)
                or unchecked((int)0x80070070) or unchecked((int)0x80070003) or unchecked((int)0x80070002);
            return new(false, storage ? RecordingEncoderProbeFailureKind.CommonEnvironment : stage == "인코딩"
                ? RecordingEncoderProbeFailureKind.EncoderUnavailable : RecordingEncoderProbeFailureKind.InvalidOutput,
                error.HResult, error.Message, stage);
        }
        finally
        {
            if (file is not null)
            {
                try { File.Delete(file); }
                catch (IOException) { /* 현재 호출 소유의 검사 파일만 정리하며 실패 시 다른 파일은 건드리지 않습니다. */ }
                catch (UnauthorizedAccessException) { /* 녹화 성공 여부는 이미 확인한 결과로 판단합니다. */ }
            }
        }
    }
}
