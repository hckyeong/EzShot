namespace EzShot.Core.VideoLibrary;

public enum VideoAssetOwnership { Managed, External }
public enum VideoAudioKind { None, Embedded, Sidecar }

public sealed record VideoAsset
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string VideoPath { get; init; } = string.Empty;
    public TimeSpan Duration { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int FrameRateNumerator { get; init; }
    public int FrameRateDenominator { get; init; } = 1;
    public string Name { get; init; } = string.Empty;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public VideoAssetOwnership Ownership { get; init; }
    public VideoAudioKind AudioKind { get; init; }
    public string? AudioPath { get; init; }
    public TimeSpan AudioOffset { get; init; }

    // 원본 정보와 별도 오디오 경로의 일관성을 검사한다.
    public void Validate()
    {
        if (Id == Guid.Empty || Duration <= TimeSpan.Zero || Width <= 0 || Height <= 0 ||
            FrameRateNumerator <= 0 || FrameRateDenominator <= 0 || string.IsNullOrWhiteSpace(Name) ||
            string.IsNullOrWhiteSpace(VideoPath) || !Path.IsPathFullyQualified(VideoPath) ||
            !Enum.IsDefined(Ownership) || !Enum.IsDefined(AudioKind))
            throw new ArgumentException("영상 원본 정보가 올바르지 않습니다.");
        if (AudioKind == VideoAudioKind.Sidecar)
        {
            if (string.IsNullOrWhiteSpace(AudioPath) || !Path.IsPathFullyQualified(AudioPath) ||
                string.Equals(Path.GetFullPath(VideoPath), Path.GetFullPath(AudioPath), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("별도 오디오 파일 경로가 올바르지 않습니다.");
        }
        else if (AudioPath is not null || AudioOffset != TimeSpan.Zero)
            throw new ArgumentException("별도 오디오가 없는 영상에는 오디오 경로와 보정값을 지정할 수 없습니다.");
    }
}
