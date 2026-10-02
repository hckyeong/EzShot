using EzShot.Core.VideoEditing;
using EzShot.App.Services;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using Windows.Media.Editing;
using Windows.Storage;
using Windows.Storage.Streams;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    // 원본 프레임 준비와 메모리 타일 합성을 공통 조작 세션에서 한 번 실행합니다.
    private async Task PreparePlacementFramesAsync(PlacementGesture gesture)
    {
        BeginCanvasInteraction();
        QueueEffectDraft(CreateEffectPreviewProject(placements: _editor.Project.Placements.Select(p =>
            gesture.Currents.FirstOrDefault(c => c.Id == p.Id) ?? p).ToArray()));
        await _effectDraftTask;
    }
    // 합성한 정지 버퍼를 UI 이미지로 옮기고 인코딩 임시 메모리를 해제합니다.
    private static async Task<BitmapImage> ToBitmapImageAsync(SKBitmap bitmap, CancellationToken token)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(data.ToArray());
            await writer.StoreAsync().AsTask(token);
            writer.DetachStream();
        }
        stream.Seek(0);
        var source = new BitmapImage();
        await source.SetSourceAsync(stream).AsTask(token);
        return source;
    }

    // 정지 레이어를 합성 순서대로 등록하고 다음 이동에 재사용합니다.
    private void AddFrozenLayer(BitmapImage bitmap, VideoPlacement placement, bool selected)
    {
        var image = new Image { Source = bitmap, Stretch = Stretch.Fill };
        CompositionFrozen.Children.Add(image);
        _frozenLayers.Add((image, placement, selected));
    }
}
