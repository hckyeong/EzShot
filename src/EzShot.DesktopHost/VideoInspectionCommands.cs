using System.Buffers.Binary;
using System.Text.Json;
using EzShot.App.Services;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.ImageEditing.ShareX.Rendering;
using EzShot.Infrastructure.VideoEditing;
using EzShot.Infrastructure.VideoLibrary;

namespace EzShot.DesktopHost;

internal sealed partial class DesktopVideoWorkspace
{
    private readonly SemaphoreSlim _inspectionGate = new(1, 1);
    private CancellationTokenSource? _inspectionCancellation;
    private VideoInteractionSourceCache? _inspectionSources;
    private TileSession? _tileSession;
    private TrimSession? _trimSession;
    private Guid _effectDraftId = Guid.NewGuid(), _effectDraftTrack = Guid.NewGuid();

    private sealed class TileSession(VideoInteractionRenderer renderer, VideoInteractionSources sources,
        IDisposable memory, double scaleX, double scaleY) : IDisposable
    {
        public VideoInteractionRenderer Renderer { get; } = renderer;
        public double ScaleX { get; } = scaleX;
        public double ScaleY { get; } = scaleY;
        public List<IDisposable> Reservations { get; } = [];
        public long Reserved { get; set; }

        // 원본 비트맵은 렌더러가 해제된 다음 공유 캐시로 반환합니다.
        public void Dispose()
        {
            Renderer.Dispose();
            sources.Dispose();
            foreach (var reservation in Reservations) reservation.Dispose();
            memory.Dispose();
        }
    }

    private sealed record TrimSession(Guid AssetId, NativeVideoFrameSource Source, VideoPreviewProfile Profile, IDisposable Lease, IDisposable Budget);

    // 포인터 수명에 맞춰 선행 요청을 보류하고 취소된 초안 자원을 기다립니다.
    private async Task SetInteractionAsync(bool active, JsonElement args)
    {
        if (_interacting == active) return;
        SetInteraction(active);
        if (active)
        {
            if (args.TryGetProperty("at", out var at) && at.ValueKind == JsonValueKind.Number)
                ApplyPlayhead(TimeSpan.FromSeconds(at.GetDouble()));
            _inspectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _effectDraftId = Guid.NewGuid();
            _effectDraftTrack = Guid.NewGuid();
        }
        else await ReleaseInspectionAsync();
    }

    // 편집기에서 현재 장면을 복제하고 실제 원본으로 변경된 타일을 합성합니다.
    private async Task<HostResponse> DraftTilesAsync(JsonElement args, CancellationToken token)
    {
        VideoTimelineProject basis, project;
        VideoEffect? effect;
        VideoPlacementSnapGuide? vertical = null, horizontal = null;
        IReadOnlyList<VideoPlacement> placements = [];
        CancellationTokenSource request;
        VideoPreviewRenderCoordinator? scheduler;
        IReadOnlyDictionary<Guid, VideoAsset> assets;
        (int Width, int Height) size;
        await _gate.WaitAsync(token);
        try
        {
            await InitializeAsync(token);
            if (_sourceMode || _inspectionCancellation is not { } gesture) throw new OperationCanceledException(token);
            basis = Editor.Project;
            var operation = String(args, "kind");
            var effects = basis.Effects;
            var tracks = basis.EffectTracks;
            var order = basis.LayerOrder;
            effect = operation switch
            {
                "effect" => TransformEffect(basis.Effects.First(item => item.Id == Id(args, "id")), args),
                "shape" => DraftEffect(args, _effectDraftId, _effectDraftTrack),
                "style" => StyleEffect(basis.Effects.First(item => item.Id == Id(args, "id")), args),
                _ => null
            };
            if (operation == "place") (placements, vertical, horizontal) = TransformPlacements(args);
            if (effect is not null)
            {
                effects = effects.Any(item => item.Id == effect.Id) ? effects.Select(item => item.Id == effect.Id ? effect : item).ToArray() : [.. effects, effect];
                if (!tracks.Any(track => track.Id == effect.TrackId)) { tracks = [.. tracks, new(effect.TrackId, "효과")]; order = [.. order, effect.TrackId]; }
            }
            var positions = basis.Placements.Select(item => placements.FirstOrDefault(next => next.Id == item.Id) ?? item).ToArray();
            project = new VideoTimelineProject(basis.ProjectId, basis.SchemaVersion, basis.Settings, basis.Clips,
                basis.Playhead, basis.PixelsPerSecond, basis.Tracks, positions, basis.CompositionView, effects,
                tracks, basis.BackgroundColor, basis.RetainedCanvasBounds, order);
            assets = VideoTimelineLayout.GetActiveClips(basis, basis.Playhead).Select(clip => clip.AssetId).Distinct().Select(FindAsset).ToDictionary(asset => asset.Id);
            size = VideoPreviewQuality.GetDimensions(Math.Max(1, basis.CanvasBounds.Width), Math.Max(1, basis.CanvasBounds.Height), _divisor);
            scheduler = _preview?.Scheduler;
            request = CancellationTokenSource.CreateLinkedTokenSource(token, gesture.Token);
        }
        finally { _gate.Release(); }

        using (request)
        {
            token = request.Token;
            await _inspectionGate.WaitAsync(token);
            try
            {
                if (_tileSession is null)
                {
                    if (scheduler is not null) await scheduler.WaitForInteractionPauseAsync(token);
                    var sx = size.Width / (double)Math.Max(1, basis.CanvasBounds.Width);
                    var sy = size.Height / (double)Math.Max(1, basis.CanvasBounds.Height);
                    _tileSession = await CreateTileSessionAsync(basis, project, assets, sx, sy, token);
                }
                var session = _tileSession;
                var required = VideoInteractionRenderer.EstimateRequiredBytes(project, session.ScaleX, session.ScaleY);
                if (required > session.Reserved)
                {
                    session.Reservations.Add(await _memory.Managed.ReserveAsync(required - session.Reserved, token));
                    session.Reserved = required;
                }
                var update = await Task.Run(() => session.Renderer.Update(project, token), token);
                return EncodeTiles(update, session, new { placements, vertical, horizontal, effect });
            }
            finally { _inspectionGate.Release(); }
        }
    }

    // 한 조작에서 동일 시각의 원본 픽셀과 네이티브 합성기를 공유합니다.
    private async Task<TileSession> CreateTileSessionAsync(VideoTimelineProject basis, VideoTimelineProject draft,
        IReadOnlyDictionary<Guid, VideoAsset> assets, double sx, double sy, CancellationToken token)
    {
        var leases = AcquireAssets(assets);
        VideoInteractionSources? sources = null;
        IDisposable? memory = null;
        try
        {
            var sizes = new Dictionary<Guid, (double Width, double Height)>();
            foreach (var asset in assets.Values)
            {
                var size = await DisplaySizeAsync(asset, token);
                sizes.Add(asset.Id, (size.Width, size.Height));
            }
            _inspectionSources ??= new VideoInteractionSourceCache(_memory);
            sources = await _inspectionSources.AcquireAsync(basis, assets, sizes, sx, sy, token);
            var required = VideoInteractionRenderer.EstimateRequiredBytes(draft, sx, sy);
            memory = await _memory.RegisterSessionAsync(1, false, token, scratchBytes: required);
            var displaySizes = VideoTimelineLayout.GetActiveClips(basis, basis.Playhead).GroupBy(clip => clip.PlacementId)
                .ToDictionary(group => group.Key, group =>
                {
                    var size = sizes[group.First().AssetId];
                    return (checked((int)size.Width), checked((int)size.Height));
                });
            var sourcePixels = sources.Sources;
            var renderer = await Task.Run(() => new VideoInteractionRenderer(basis, sourcePixels, sx, sy, displaySizes), token);
            var result = new TileSession(renderer, sources, memory, sx, sy);
            sources = null;
            memory = null;
            return result;
        }
        finally
        {
            sources?.Dispose(); memory?.Dispose();
            foreach (var lease in leases) lease.Dispose();
        }
    }

    // 픽셀은 원시 BGRA로 연결하고 변경된 타일의 좌표만 작은 메타데이터에 보관합니다.
    private static HostResponse EncodeTiles(VideoInteractionFrame frame, TileSession session, object draft)
    {
        var metadata = JsonSerializer.SerializeToUtf8Bytes(new
        {
            frame.CanvasBounds, scaleX = session.ScaleX, scaleY = session.ScaleY, removed = frame.RemovedTiles,
            tiles = frame.Tiles.Select(tile => new { tile.X, tile.Y, tile.Width, tile.Height }), draft
        }, HostProtocol.Json);
        var size = checked(4 + metadata.Length + frame.Tiles.Sum(tile => tile.Pixels.Length));
        if (size > HostProtocol.MaximumBinary) throw new InvalidDataException("편집 초안 타일이 전송 한도를 초과했습니다.");
        var bytes = new byte[size];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, metadata.Length);
        metadata.CopyTo(bytes, 4);
        var offset = 4 + metadata.Length;
        foreach (var tile in frame.Tiles) { tile.Pixels.CopyTo(bytes, offset); offset += tile.Pixels.Length; }
        return new HostResponse(null, bytes);
    }

    // 원본 트림 프레임은 조작이 끝날 때까지 같은 해독기를 사용합니다.
    private async Task<HostResponse> TrimFrameAsync(JsonElement args, CancellationToken token)
    {
        VideoAsset asset;
        CancellationTokenSource request;
        await _gate.WaitAsync(token);
        try
        {
            await InitializeAsync(token);
            if (_inspectionCancellation is not { } gesture) throw new OperationCanceledException(token);
            asset = FindAsset(Editor.Project.Clips.First(clip => clip.Id == Id(args, "id")).AssetId);
            request = CancellationTokenSource.CreateLinkedTokenSource(token, gesture.Token);
        }
        finally { _gate.Release(); }
        using (request)
        {
            token = request.Token;
            await _inspectionGate.WaitAsync(token);
            try
            {
                if (_trimSession is not { } trim || trim.AssetId != asset.Id)
                {
                    await ReleaseTrimAsync();
                    var lease = _library.AcquireLease(asset.Id);
                    IDisposable? budget = null;
                    try
                    {
                        var project = await CreateSourceProjectAsync(asset, token);
                        var size = VideoPreviewQuality.GetDimensions(project.CanvasBounds.Width, project.CanvasBounds.Height, _divisor);
                        var profile = new VideoPreviewProfile(size.Width, size.Height, asset.FrameRateNumerator, asset.FrameRateDenominator, _divisor);
                        budget = await _memory.RegisterSessionAsync(profile.FrameBytes, false, token);
                        var source = CreateFrameSource(project, new Dictionary<Guid, VideoAsset> { [asset.Id] = asset }, profile);
                        trim = _trimSession = new TrimSession(asset.Id, source, profile, lease, budget);
                    }
                    catch { budget?.Dispose(); lease.Dispose(); throw; }
                }
                var position = TrimPosition(asset, Time(args, "sourceTime"), Flag(args, "end"));
                using var pixels = await _memory.Managed.ReserveAsync(trim.Profile.FrameBytes, token);
                return PackFrame(trim.Profile, position, await trim.Source.RenderFrameAsync(position, token));
            }
            finally { _inspectionGate.Release(); }
        }
    }

    // 마지막 경계는 제외하고 원본의 정확한 프레임 격자에서 표시 시각을 고릅니다.
    private static TimeSpan TrimPosition(VideoAsset asset, TimeSpan requested, bool end)
    {
        var frameScale = (decimal)TimeSpan.TicksPerSecond * asset.FrameRateDenominator;
        var maximum = Math.Max(0, asset.Duration.Ticks - 1);
        var boundary = Math.Clamp(requested.Ticks, 0, maximum);
        var frame = boundary * (decimal)asset.FrameRateNumerator / frameScale;
        frame = end ? decimal.Ceiling(frame) - 1 : decimal.Floor(frame);
        var ticks = (long)Math.Clamp(decimal.Round(Math.Max(0, frame) * frameScale / asset.FrameRateNumerator), 0, maximum);
        return TimeSpan.FromTicks(ticks);
    }

    // 취소된 요청이 반환된 뒤에만 타일·원본 조작 자원을 정리합니다.
    private async Task ReleaseInspectionAsync()
    {
        var cancellation = _inspectionCancellation;
        _inspectionCancellation = null;
        CancelSafely(cancellation);
        await _inspectionGate.WaitAsync();
        try
        {
            _tileSession?.Dispose(); _tileSession = null;
            await ReleaseTrimAsync();
        }
        finally { cancellation?.Dispose(); _inspectionGate.Release(); }
    }

    // 트림 원본 디코더가 종료된 뒤 확보한 슬롯과 파일 임대를 반환합니다.
    private async Task ReleaseTrimAsync()
    {
        if (_trimSession is not { } trim) return;
        _trimSession = null;
        trim.Source.Dispose();
        try { await trim.Source.Completion; }
        finally { trim.Budget.Dispose(); trim.Lease.Dispose(); }
    }
}
