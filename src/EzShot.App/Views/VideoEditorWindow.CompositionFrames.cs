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
    // 선택 자르기는 원본 전체 프레임을 준비하고 나머지는 자른 영역을 합성해 표시 순서를 보존합니다.
    private async Task PreparePlacementFramesAsync(PlacementGesture gesture)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _placementCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            var project = _editor.Project;
            var bounds = project.CanvasBounds;
            var (width, height) = GetPreviewDimensions(bounds.Width, bounds.Height);
            var ratioX = width / (double)bounds.Width; var ratioY = height / (double)bounds.Height;
            var selectedIds = gesture.Originals.Select(p => p.Id).ToHashSet();
            var active = VideoTimelineLayout.GetActiveClips(project, project.Playhead).ToArray();
            var planned = new List<(VideoPlacement Placement, bool Selected)>();
            var full = new VideoPlacement(Guid.Empty, bounds.X, bounds.Y, bounds.Width, bounds.Height);
            var inRun = false;
            foreach (var clip in active)
            {
                var p = project.Placements.First(p => p.Id == clip.PlacementId);
                if (selectedIds.Contains(p.Id)) { planned.Add((gesture.IsCropping ? VideoPlacementCrop.GetFullBounds(gesture.Original) : p, true)); inRun = false; }
                else if (!inRun) { planned.Add((full, false)); inRun = true; }
            }
            long retainedBytes = 0;
            foreach (var layer in planned)
            {
                var dimensions = GetPreviewDimensions(layer.Placement.Width, layer.Placement.Height);
                retainedBytes = checked(retainedBytes + (long)dimensions.Width * dimensions.Height * 4);
            }
            // UI 복사본과 디코딩·PNG 준비 버퍼를 포함한 상한을 할당 전에 확인합니다.
            if (retainedBytes * 3 + (long)width * height * 12 > 512L * 1024 * 1024)
                throw new InvalidOperationException("선택 영상의 미리보기 메모리가 너무 큽니다. 미리보기 품질을 낮춘 뒤 다시 조절하세요.");
            var layers = new List<(BitmapImage Image, VideoPlacement Bounds, bool Selected)>();
            using var paint = new SKPaint { IsAntialias = true };
            SKBitmap? run = null;
            try
            {
                foreach (var clip in active)
                {
                    token.ThrowIfCancellationRequested();
                    var placement = project.Placements.First(p => p.Id == clip.PlacementId);
                    var selected = selectedIds.Contains(placement.Id);
                    if (selected && gesture.IsCropping) placement = VideoPlacementCrop.GetFullBounds(gesture.Original);
                    if (selected && run is not null)
                    {
                        layers.Add((await ToBitmapImageAsync(run, token), full, false));
                        run.Dispose(); run = null;
                    }
                    var asset = FindAsset(clip.AssetId) ?? throw new FileNotFoundException("원본 영상을 찾을 수 없습니다.");
                    using var assetLease = _library.AcquireLease(asset.Id);
                    var size = await GetDisplaySizeAsync(asset);
                    var content = VideoTimelineLayout.GetContentBounds(selected && gesture.Handle >= 0 ? placement with { Stretch = true } : placement, Math.Max(1, (int)Math.Round(size.Width)), Math.Max(1, (int)Math.Round(size.Height)));
                    var (frameWidth, frameHeight) = GetPreviewDimensions(content.Width, content.Height);
                    if (retainedBytes * 3 + (long)frameWidth * frameHeight * 12 + (long)width * height * 8 > 512L * 1024 * 1024)
                        throw new InvalidOperationException("원본 프레임의 미리보기 메모리가 너무 큽니다. 미리보기 품질을 낮춰 주세요.");
                    var single = new VideoTimelineProject(project.ProjectId, project.SchemaVersion, project.Settings, [clip], project.Playhead,
                        project.PixelsPerSecond, [project.Tracks.First(t => t.Id == clip.TrackId)],
                        [new VideoPlacement(clip.PlacementId, 0, 0, frameWidth, frameHeight, Crop: placement.Crop)]);
                    using var frameSource = new VideoCompositionFrameSource(AppServices.FfmpegPath!, single,
                        new Dictionary<Guid, string> { [asset.Id] = asset.VideoPath }, frameWidth, frameHeight,
                        new Dictionary<Guid, EzShot.Core.VideoLibrary.VideoAsset> { [asset.Id] = asset });
                    var bytes = await frameSource.RenderFrameAsync(project.Playhead, token);
                    frameSource.Dispose();
                    await frameSource.Completion;
                    token.ThrowIfCancellationRequested();
                    using var frame = new SKBitmap(frameWidth, frameHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
                    Marshal.Copy(bytes, 0, frame.GetPixels(), bytes.Length);
                    if (selected)
                    {
                        var (localWidth, localHeight) = GetPreviewDimensions(placement.Width, placement.Height);
                        using var selectedFrame = new SKBitmap(localWidth, localHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
                        using var canvas = new SKCanvas(selectedFrame);
                        canvas.Clear(SKColors.Transparent);
                        var sx = localWidth / placement.Width; var sy = localHeight / placement.Height;
                        canvas.DrawBitmap(frame, new SKRect((float)((content.X - placement.X) * sx), (float)((content.Y - placement.Y) * sy),
                            (float)((content.X + content.Width - placement.X) * sx), (float)((content.Y + content.Height - placement.Y) * sy)), paint);
                        layers.Add((await ToBitmapImageAsync(selectedFrame, token), placement, true));
                    }
                    else
                    {
                        if (run is null)
                        {
                            run = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
                            using var clear = new SKCanvas(run); clear.Clear(SKColors.Transparent);
                        }
                        using var canvas = new SKCanvas(run);
                        canvas.DrawBitmap(frame, new SKRect((float)((content.X - bounds.X) * ratioX), (float)((content.Y - bounds.Y) * ratioY),
                            (float)((content.X + content.Width - bounds.X) * ratioX), (float)((content.Y + content.Height - bounds.Y) * ratioY)), paint);
                    }
                }
                if (run is not null) layers.Add((await ToBitmapImageAsync(run, token), full, false));
            }
            finally { run?.Dispose(); }
            token.ThrowIfCancellationRequested();
            if (_placementGesture != gesture || _closed) return;
            _frozenLayers.Clear(); CompositionFrozen.Children.Clear();
            foreach (var layer in layers) AddFrozenLayer(layer.Image, layer.Bounds, layer.Selected);
        }
        finally { if (ReferenceEquals(_placementCancellation, cancellation)) _placementCancellation = null; }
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
