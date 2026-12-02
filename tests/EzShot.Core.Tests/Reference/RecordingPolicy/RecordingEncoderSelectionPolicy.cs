// Rust 이전 전 계산을 보존한 비교 전용 기준이며 제품에는 포함하지 않습니다.
using EzShot.Core.Recording;
namespace EzShot.Core.Tests.Reference.RecordingPolicy;

public static class RecordingEncoderSelectionPolicy
{
    private static readonly RealtimeRecordingEncoderKind[] Order =
    [
        RealtimeRecordingEncoderKind.NvidiaH264,
        RealtimeRecordingEncoderKind.AmdH264,
        RealtimeRecordingEncoderKind.IntelQuickSyncH264,
        RealtimeRecordingEncoderKind.MediaFoundationH264
    ];

    // 성공한 후보를 먼저 배치하고 제외 후보를 제거한 고정 순서를 반환합니다.
    public static IReadOnlyList<RealtimeRecordingEncoderKind> GetCandidates(
        RealtimeRecordingEncoderKind? preferred = null,
        IReadOnlySet<RealtimeRecordingEncoderKind>? excluded = null)
    {
        var candidates = Order.Where(value => excluded?.Contains(value) != true).ToList();
        if (preferred.HasValue && candidates.Remove(preferred.Value))
            candidates.Insert(0, preferred.Value);
        return candidates.AsReadOnly();
    }
}
