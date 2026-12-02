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
    public bool RemovedFromLibrary { get; init; }
    public bool SourceDeleted { get; init; }
    public long? ImportedFileLength { get; init; }
    public DateTime? ImportedLastWriteUtc { get; init; }

    // 원본 정보·별도 오디오와 영구 삭제 상태의 불변식을 Rust에서 검사합니다.
    public void Validate() => EzShot.NativeBridge.NativeLibraryValidation.ValidateAsset(Id, Duration.Ticks, Width, Height,
        FrameRateNumerator, FrameRateDenominator, Name, VideoPath, (int)Ownership, (int)AudioKind, AudioPath,
        AudioOffset.Ticks, RemovedFromLibrary, SourceDeleted);
}
