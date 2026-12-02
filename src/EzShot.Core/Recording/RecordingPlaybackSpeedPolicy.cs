using System.Globalization;
using EzShot.NativeBridge;

namespace EzShot.Core.Recording;

public static class RecordingPlaybackSpeedPolicy
{
    // 문화권에 관계없이 소수점으로 입력한 양의 유한 배속을 읽습니다.
    public static double Parse(string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed))
        {
            throw new ArgumentException("배속은 소수점(.)을 사용하는 양수로 입력해 주세요.", nameof(text));
        }

        Validate(speed);
        return speed;
    }

    // 범위를 임의로 제한하지 않는 기존 배속 검증을 Rust에 요청합니다.
    public static void Validate(double playbackSpeed) => NativeRecordingPolicy.ValidateSpeed(playbackSpeed);

    // Rust에서 계산·검증한 출력 길이를 기존 시간 형식으로 전달합니다.
    public static TimeSpan CalculateOutputDuration(TimeSpan sourceDuration, double playbackSpeed, int outputFrameRate) =>
        TimeSpan.FromTicks(NativeRecordingPolicy.OutputDuration(sourceDuration.Ticks, playbackSpeed, outputFrameRate));

    // 저장과 화면 표시에서 배속의 왕복 변환 정밀도를 보존합니다.
    public static string Format(double playbackSpeed)
    {
        Validate(playbackSpeed);
        return playbackSpeed.ToString("R", CultureInfo.InvariantCulture);
    }
}
