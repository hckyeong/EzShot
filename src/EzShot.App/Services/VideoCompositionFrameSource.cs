using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.ImageEditing.ShareX.Rendering;
using EzShot.Infrastructure.VideoEditing;

namespace EzShot.App.Services;

// 기존 편집창 계약을 유지하면서 영상 픽셀 공급과 디코더 수명을 Rust 합성기에 연결합니다.
internal sealed class VideoCompositionFrameSource : IDisposable
{
    private readonly NativeVideoFrameSource _source;
    public Task Completion => _source.Completion;
    public int FrameBytes => _source.FrameBytes;

    // 실행 파일 경로 없이 Rust 합성기의 입력과 공유 메모리 예산을 연결합니다.
    public VideoCompositionFrameSource(VideoTimelineProject project, IReadOnlyDictionary<Guid, string> paths, int width, int height,
        IReadOnlyDictionary<Guid, VideoAsset>? assets = null, bool singleFrame = false)
    {
        _source = new NativeVideoFrameSource(project, paths, width, height,
            ShareXSceneRenderer.RenderVideoEffectPixels, VideoPreviewMemoryBudget.Managed.ReserveAsync);
    }

    // 기존 여섯 인자 생성자의 바이너리 계약을 유지합니다.
    public VideoCompositionFrameSource(string ffmpeg, VideoTimelineProject project, IReadOnlyDictionary<Guid, string> paths, int width, int height,
        IReadOnlyDictionary<Guid, VideoAsset>? assets = null)
        : this(ffmpeg, project, paths, width, height, assets, false) { }

    // 이전 호출자 생성자는 경로를 실행하지 않고 같은 Rust 합성기에 연결합니다.
    public VideoCompositionFrameSource(string ffmpeg, VideoTimelineProject project, IReadOnlyDictionary<Guid, string> paths, int width, int height,
        IReadOnlyDictionary<Guid, VideoAsset>? assets, bool singleFrame)
        : this(project, paths, width, height, assets, singleFrame) { }

    // 준비한 프레임이 있으면 재사용하고 새 픽셀은 Rust가 직접 생성합니다.
    public Task<byte[]> RenderFrameAsync(TimeSpan position, CancellationToken token) => _source.RenderFrameAsync(position, token);

    // 호출자 소유 캐시 버퍼에 직접 합성하여 중간 프레임 복사를 없앱니다.
    internal Task RenderIntoAsync(TimeSpan position, Memory<byte> destination, CancellationToken token) => _source.RenderIntoAsync(position, destination, token);

    // 첫 프레임 준비 결과를 다음 화면 제출 요청까지 보관합니다.
    public Task PrepareFrameAsync(TimeSpan position, CancellationToken token) => _source.PrepareFrameAsync(position, token);

    // 취소를 즉시 전달하고 실제 자원 반환은 Completion으로 관찰하도록 합니다.
    public void Dispose() => _source.Dispose();
}
