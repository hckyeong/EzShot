using System.Runtime.InteropServices.WindowsRuntime;
using EzShot.App.Services;
using EzShot.Core.VideoEditing;
using EzShot.ImageEditing.ShareX.Rendering;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private VideoInteractionSourceCache? _interactionSources;
    private CanvasInteraction? _canvasInteraction;
    private Task _interactionReleaseTask = Task.CompletedTask;
    private VideoTimelineProject? _interactionPresentedProject;
    private readonly Dictionary<VideoInteractionTileKey, (Image Image, WriteableBitmap Bitmap)> _interactionTiles = [];
    private readonly CompositeTransform _interactionTransform = new();
    private bool HasActiveCanvasInteraction => _canvasInteraction is { Committed: false };

    private sealed class CanvasInteraction
    {
        public required VideoTimelineProject Basis;
        public required CancellationTokenSource Cancellation;
        public required double ScaleX, ScaleY;
        public readonly List<IDisposable> Pauses = [];
        public readonly List<IDisposable> Reservations = [];
        public readonly List<Task> Drains = [];
        public VideoInteractionSources? Sources;
        public VideoInteractionRenderer? Renderer;
        public IDisposable? MemorySession;
        public long ReservedBytes;
        public bool Committing, Committed, PanOnly;
        public Task Work = Task.CompletedTask;

        // 중지 임대는 한 번 반환하며 메모리 압박에 따른 별도 중지는 건드리지 않습니다.
        public void ResumeSupply()
        {
            foreach (var pause in Pauses) pause.Dispose();
            Pauses.Clear();
        }

        // 작업자가 픽셀을 놓은 뒤 원본 임대와 표시 공간을 함께 반환합니다.
        public void ReleasePixels()
        {
            Renderer?.Dispose(); Renderer = null;
            Sources?.Dispose(); Sources = null;
            foreach (var reservation in Reservations) reservation.Dispose();
            Reservations.Clear(); ReservedBytes = 0;
            MemorySession?.Dispose(); MemorySession = null;
        }
    }

    // 예약 재생을 취소하고 현재 시각에서 조작용 프레임과 독립 공급 보류를 고정합니다.
    private CanvasInteraction BeginCanvasInteraction(bool panOnly = false)
    {
        if (_canvasInteraction is { Committed: false, Committing: false } current) return current;
        ClearEffectDraft();
        var wasPlaying = _player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing;
        var position = wasPlaying ? _player.PlaybackSession.Position : _editor.Project.Playhead;
        CancelPlaybackStart();
        CancelStillRequest();
        _pendingSeek = position;
        _player.Pause(); PlayButton.Content = "재생";
        HoldStoppedPlayback();
        if (wasPlaying) _editor.SetViewState(position, _editor.Project.PixelsPerSecond);
        Timeline.SetPlayhead(_editor.Project.Playhead);
        var bounds = _editor.Project.CanvasBounds;
        var size = GetPreviewDimensions(Math.Max(1, bounds.Width), Math.Max(1, bounds.Height));
        var session = new CanvasInteraction { Basis = _editor.Project, PanOnly = panOnly,
            Cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token),
            ScaleX = size.Width / (double)Math.Max(1, bounds.Width), ScaleY = size.Height / (double)Math.Max(1, bounds.Height) };
        _canvasInteraction = session;
        if (_playbackSource is { } playback)
        {
            session.Pauses.Add(playback.AcquireInteractionPause());
            session.Drains.Add(playback.WaitForInteractionPauseAsync(session.Cancellation.Token));
        }
        if (_frameCoordinator is { } coordinator)
        {
            session.Pauses.Add(coordinator.AcquireInteractionPause());
            session.Drains.Add(coordinator.WaitForInteractionPauseAsync(session.Cancellation.Token));
        }
        InteractionSurface.RenderTransform = _interactionTransform;
        RefreshInteractionTransform();
        return session;
    }

    // 조작 보류를 상속하며 초기 보류 해제는 현재 프레임 표시 완료 쪽에서 수행합니다.
    private void AttachInteractionCoordinator(VideoPreviewRenderCoordinator coordinator)
    {
        if (_canvasInteraction is { Committed: false } session) session.Pauses.Add(coordinator.AcquireInteractionPause());
    }

    // 원본은 조작당 한 번 준비하고 같은 픽셀을 사용하는 합성기를 작업자에서 구성합니다.
    private async Task PrepareInteractionAsync(CanvasInteraction session, VideoTimelineProject project)
    {
        var token = session.Cancellation.Token;
        await Task.WhenAll(session.Drains);
        var assets = VideoTimelineLayout.GetActiveClips(session.Basis, session.Basis.Playhead).Select(c => c.AssetId).Distinct()
            .ToDictionary(id => id, id => FindAsset(id) ?? throw new FileNotFoundException("조작할 원본 영상을 찾을 수 없습니다."));
        var leases = new List<IDisposable>();
        try
        {
            foreach (var asset in assets.Values)
            {
                leases.Add(_library.AcquireLease(asset.Id));
                await GetDisplaySizeAsync(asset); token.ThrowIfCancellationRequested();
            }
            _interactionSources ??= new(AppServices.FfmpegPath!, _previewMemoryController);
            session.Sources = await _interactionSources.AcquireAsync(session.Basis, assets,
                new Dictionary<Guid, (double Width, double Height)>(_displaySizes), session.ScaleX, session.ScaleY, token);
            await ReserveInteractionAsync(session, project);
            var sizes = VideoTimelineLayout.GetActiveClips(session.Basis, session.Basis.Playhead).ToDictionary(c => c.PlacementId,
                c => ((int)Math.Round(_displaySizes[c.AssetId].Width), (int)Math.Round(_displaySizes[c.AssetId].Height)));
            session.Renderer = await Task.Run(() => new VideoInteractionRenderer(session.Basis, session.Sources.Sources,
                session.ScaleX, session.ScaleY, sizes), token);
        }
        finally { foreach (var lease in leases) lease.Dispose(); }
    }

    // 조작 공간은 한 번 등록하고 캔버스가 커지는 만큼만 공통 예산에서 추가 예약합니다.
    private async Task ReserveInteractionAsync(CanvasInteraction session, VideoTimelineProject project)
    {
        var required = VideoInteractionRenderer.EstimateRequiredBytes(project, session.ScaleX, session.ScaleY);
        var token = session.Cancellation.Token;
        if (session.MemorySession is null)
            session.MemorySession = await _previewMemoryController.RegisterSessionAsync(1, false, token, scratchBytes: required);
        if (required > session.ReservedBytes)
        {
            session.Reservations.Add(await _previewMemoryController.Managed.ReserveAsync(required - session.ReservedBytes, token));
            session.ReservedBytes = required;
        }
    }

    // 세션마다 실제 진행 중 작업을 추적하여 다음 조작의 완료를 기다리지 않고 이전 자원을 반환합니다.
    private async Task<VideoInteractionFrame> RenderInteractionFrameAsync(CanvasInteraction session, VideoTimelineProject project)
    {
        if (session.Renderer is null) await PrepareInteractionAsync(session, project);
        await ReserveInteractionAsync(session, project);
        var token = session.Cancellation.Token;
        return await Task.Run(() => session.Renderer!.Update(project, token), token);
    }

    // 타일 요소는 재사용하고 세계 좌표의 공통 부모 변환만으로 확대와 화면 이동을 처리합니다.
    private void PresentInteractionFrame(CanvasInteraction session, VideoInteractionFrame frame)
    {
        foreach (var key in frame.RemovedTiles)
            if (_interactionTiles.Remove(key, out var old)) InteractionTiles.Children.Remove(old.Image);
        foreach (var tile in frame.Tiles)
        {
            var key = new VideoInteractionTileKey(tile.X, tile.Y);
            if (!_interactionTiles.TryGetValue(key, out var visual))
            {
                var bitmap = new WriteableBitmap(tile.Width, tile.Height);
                var image = new Image { Source = bitmap, Stretch = Stretch.Fill, IsHitTestVisible = false,
                    Width = tile.Width / session.ScaleX, Height = tile.Height / session.ScaleY };
                Canvas.SetLeft(image, tile.X * VideoInteractionRenderer.TileSize / session.ScaleX);
                Canvas.SetTop(image, tile.Y * VideoInteractionRenderer.TileSize / session.ScaleY);
                visual = (image, bitmap); _interactionTiles.Add(key, visual); InteractionTiles.Children.Add(image);
            }
            using (var stream = visual.Bitmap.PixelBuffer.AsStream()) stream.Write(tile.Pixels);
            visual.Bitmap.Invalidate();
        }
        _effectDraftBounds = frame.CanvasBounds;
        InteractionSurface.Clip = new RectangleGeometry { Rect = new(frame.CanvasBounds.X, frame.CanvasBounds.Y,
            frame.CanvasBounds.Width, frame.CanvasBounds.Height) };
        InteractionSurface.Visibility = Visibility.Visible;
        EffectDraftImage.Visibility = Visibility.Collapsed;
        PlayerElement.Visibility = CompositionFrozen.Visibility = CompositionFrozenBackdrop.Visibility = Visibility.Collapsed;
        RefreshInteractionTransform();
    }

    // 콘텐츠를 다시 합성하지 않고 표시 부모의 배율과 위치만 갱신합니다.
    private void RefreshInteractionTransform()
    {
        var view = _editor.Project.CompositionView;
        _interactionTransform.ScaleX = _interactionTransform.ScaleY = view.Zoom;
        _interactionTransform.TranslateX = view.OffsetX; _interactionTransform.TranslateY = view.OffsetY;
    }

    // 화면 이동은 확정 캐시의 현재 프레임 한 장만 읽고 이후 입력에 재합성을 요청하지 않습니다.
    private async Task PreparePanFrameAsync(CanvasInteraction session)
    {
        try
        {
            await Task.WhenAll(session.Drains);
            if (_frameCoordinator is not { } coordinator) return;
            using var frame = await coordinator.GetFrameAsync(session.Basis.Playhead, session.Cancellation.Token);
            var bounds = session.Basis.CanvasBounds;
            var size = GetPreviewDimensions(bounds.Width, bounds.Height);
            await PresentInteractionSnapshotAsync(session, frame.Pixels, bounds, size.Width, size.Height);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (ReferenceEquals(session, _canvasInteraction)) ShowOperationError(error); }
    }

    // 확정 프레임은 새 재생기 표시가 준비될 때까지 메모리 이미지로 유지합니다.
    private async Task PresentInteractionSnapshotAsync(CanvasInteraction session, ReadOnlyMemory<byte> pixels,
        VideoCanvasBounds bounds, int width, int height, bool releasePreviousPixels = false)
    {
        if (!ReferenceEquals(session, _canvasInteraction)) return;
        var token = session.Cancellation.Token;
        var reservation = await _previewMemoryController.Managed.ReserveAsync(checked((long)width * height * 12), token);
        if (!ReferenceEquals(session, _canvasInteraction) || token.IsCancellationRequested) { reservation.Dispose(); return; }
        try
        {
            var bitmap = new WriteableBitmap(width, height);
            using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels.Span);
            bitmap.Invalidate();
            InteractionTiles.Children.Clear(); _interactionTiles.Clear();
            EffectDraftImage.Source = bitmap; EffectDraftImage.Width = bounds.Width; EffectDraftImage.Height = bounds.Height;
            Canvas.SetLeft(EffectDraftImage, bounds.X); Canvas.SetTop(EffectDraftImage, bounds.Y);
            EffectDraftImage.Visibility = Visibility.Visible; InteractionSurface.Visibility = Visibility.Visible;
            InteractionSurface.Clip = new RectangleGeometry { Rect = new(bounds.X, bounds.Y, bounds.Width, bounds.Height) };
            _effectDraftBounds = bounds; PlayerElement.Visibility = Visibility.Collapsed; RefreshInteractionTransform();
            // 새 표시 공간을 먼저 확보한 다음 이전 타일과 합성기 예약을 반환합니다.
            if (releasePreviousPixels) session.ReleasePixels();
            session.Reservations.Add(reservation); reservation = null;
        }
        finally { reservation?.Dispose(); }
    }

    // 마지막 입력의 합성을 마친 뒤 편집을 한 번 확정하고 현재 프레임부터 재생 경로로 넘깁니다.
    private async Task CommitCanvasInteractionAsync(Func<Task> commit)
    {
        var session = _canvasInteraction;
        if (session is null) { await commit(); return; }
        session.Committing = true;
        try
        {
            var rendering = _effectDraftTask;
            // 다음 조작이 시작되어도 마우스를 놓은 변경은 이미 편집 이력에 남아 있어야 합니다.
            var committing = commit();
            await rendering;
            await committing;
            if (!ReferenceEquals(session, _canvasInteraction) || _closed) return;
            if (_frameCoordinator is { } coordinator)
            {
                using var frame = await coordinator.GetFrameAsync(_editor.Project.Playhead, session.Cancellation.Token);
                if (!ReferenceEquals(session, _canvasInteraction) || _closed) return;
                var bounds = _editor.Project.CanvasBounds; var size = GetPreviewDimensions(bounds.Width, bounds.Height);
                await PresentInteractionSnapshotAsync(session, frame.Pixels, bounds, size.Width, size.Height, releasePreviousPixels: true);
                if (!ReferenceEquals(session, _canvasInteraction)) return;
                _interactionPresentedProject = _editor.Project;
            }
            session.Committed = true;
            RefreshComposition();
        }
        finally
        {
            session.Committing = false; session.ResumeSupply();
            if (!session.Committed && ReferenceEquals(session, _canvasInteraction)) ClearEffectDraft();
        }
    }

    // 취소된 작업의 완료 뒤에만 렌더 자원을 반환하여 늦은 결과가 해제된 픽셀을 참조하지 않게 합니다.
    private async Task ReleaseInteractionAsync(CanvasInteraction session)
    {
        try { await session.Work; }
        catch (OperationCanceledException) { }
        catch (Exception) { /* 작업 오류는 렌더 표시 경로에서 한 번만 알립니다. */ }
        finally { session.ReleasePixels(); session.ResumeSupply(); session.Cancellation.Dispose(); }
    }
}
