namespace EzShot.Core.VideoEditing;

// 메모리에 보관된 연속 프레임의 시작과 끝을 나타내며 끝 시각은 포함하지 않습니다.
public readonly record struct VideoPreviewCachedRange(TimeSpan Start, TimeSpan End);
