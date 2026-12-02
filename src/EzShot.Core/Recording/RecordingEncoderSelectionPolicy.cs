using EzShot.NativeBridge;

namespace EzShot.Core.Recording;

public static class RecordingEncoderSelectionPolicy
{
    // Rust가 정렬한 성공 후보 우선·제외 후보 적용 결과를 읽기 전용으로 반환합니다.
    public static IReadOnlyList<RealtimeRecordingEncoderKind> GetCandidates(
        RealtimeRecordingEncoderKind? preferred = null, IReadOnlySet<RealtimeRecordingEncoderKind>? excluded = null) =>
        Array.AsReadOnly(Array.ConvertAll(
            NativeRecordingPolicy.Candidates((int?)preferred, excluded is null ? [] :
                Enum.GetValues<RealtimeRecordingEncoderKind>().Where(excluded.Contains).Select(value => (int)value).ToArray()),
            value => (RealtimeRecordingEncoderKind)value));
}
