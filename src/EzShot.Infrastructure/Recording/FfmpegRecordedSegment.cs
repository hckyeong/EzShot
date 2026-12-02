using EzShot.Core.Capture;

namespace EzShot.Infrastructure.Recording;

// 저장·편집 연결에서 사용하던 녹화 결과의 공개 형식을 유지합니다.
public sealed record FfmpegRecordedSegment(string VideoPath, ScreenRect SourceRect, int FrameRate, TimeSpan Duration)
{
    public string RawVideoPath => VideoPath;
}
