using System.Runtime.InteropServices;
using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

public sealed partial class VideoInteractionRenderer
{
    private byte[] _filterInput = [];
    private float[] _filterPlane = [];

    // 기존 Skia 입력·마스크와 재사용 작업 평면을 Rust 필터에 전달하여 같은 알파 결과를 받습니다.
    private void ApplyFilter(SKBitmap below, SKBitmap mask, int ox, int oy, VideoEffect effect, CancellationToken token)
    {
        var width = below.Width; var height = below.Height;
        var length = checked(width * height * 4);
        if (_filterInput.Length < length) _filterInput = new byte[length];
        Marshal.Copy(below.GetPixels(), _filterInput, 0, length);
        bool mosaic = effect.Kind == VideoEffectKind.Mosaic;
        if (!mosaic && _filterPlane.Length < width * height) _filterPlane = new float[width * height];
        NativeBackend.VideoFilter(_filterInput.AsSpan(0, length), width, height, mask.GetPixelSpan(), mask.Width, mask.Height,
            mask.RowBytes, ox, oy, mosaic, Math.Clamp((int)Math.Round(effect.Style.Strength * _sx), 1, 1024),
            Math.Clamp((int)Math.Round(effect.Style.Strength * _sy), 1, 1024), Math.Clamp(effect.Style.Strength * _sx, .01, 1024),
            Math.Clamp(effect.Style.Strength * _sy, .01, 1024), _filterPlane, token);
    }
}