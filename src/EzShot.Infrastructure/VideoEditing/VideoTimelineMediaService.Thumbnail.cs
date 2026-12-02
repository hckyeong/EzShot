using EzShot.Core.VideoLibrary;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.VideoEditing;

public sealed partial class VideoTimelineMediaService
{
    // 기존 대표 이미지의 회전·160×90 맞춤·검은 여백을 Rust 합성기와 PNG 기록기로 만듭니다.
    private static async Task RenderNativeThumbnailAsync(VideoAsset asset, string path, CancellationToken token)
    {
        var info = await NativeVideoReader.ProbeAsync(asset.VideoPath, token).ConfigureAwait(false);
        double sourceWidth = info.Width, sourceHeight = info.Height;
        if (info.Rotation is 90 or 270) (sourceWidth, sourceHeight) = (sourceHeight, sourceWidth);
        // 기존 썸네일은 마지막에 정사각 픽셀로 저장하므로 원본 픽셀 종횡비를 추가 적용하지 않습니다.
        var width = Math.Min(160, (int)Math.Round(90 * sourceWidth / sourceHeight, MidpointRounding.AwayFromZero));
        var height = Math.Min(90, (int)Math.Round(160 * sourceHeight / sourceWidth, MidpointRounding.AwayFromZero));
        width = Math.Max(1, width); height = Math.Max(1, height);
        var settings = new NativeCompositionSettings { Width = 160, Height = 90, Stride = 640,
            BoundsWidth = 160, BoundsHeight = 90, BackgroundArgb = 0xff000000,
            FrameRateNumerator = info.FrameRateNumerator, FrameRateDenominator = info.FrameRateDenominator };
        // 기존 영상 패딩의 4:2:0 좌표 정렬을 보존합니다.
        var layer = new NativeCompositionVideoLayer { Source = 0, Stretch = 1, StartFrame = 0, EndFrame = 1, Speed = 1,
            Width = width, Height = height, X = ((160 - width) / 2) & ~1, Y = ((90 - height) / 2) & ~1, Right = 1, Bottom = 1 };
        using var composition = NativeVideoComposition.Create(settings, [asset.VideoPath], [layer]);
        var pixels = new byte[composition.FrameByteCount];
        await composition.RenderFrameAsync(0, pixels, token).ConfigureAwait(false);
        await NativePng.WriteAsync(path, 160, 90, pixels, token).ConfigureAwait(false);
        await Task.Run(() => NativePng.Read(path, 160, 90, token), token).ConfigureAwait(false);
    }
}
