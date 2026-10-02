using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using SkiaSharp;

namespace EzShot.App.Services;

// 현재 시각의 자르기 전 소스를 공통 RAM 예산 안에서 임대하고 재사용합니다.
internal sealed class VideoInteractionSourceCache : IDisposable
{
    private readonly string _ffmpeg;
    private readonly VideoPreviewMemoryBudget _budget;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<SourceKey, Entry> _entries = [];
    private readonly IDisposable _reclaimer;
    private int _operations;
    private bool _disposed, _cancelFinished;
    private long Capacity => Math.Min(64L * 1024 * 1024, _budget.LimitBytes / 16);

    // 창이 사용하는 공통 예산에 선택적 소스 캐시 회수자를 연결합니다.
    public VideoInteractionSourceCache(string ffmpegPath, VideoPreviewMemoryController controller)
    {
        _ffmpeg = ffmpegPath; _budget = controller.Managed;
        _reclaimer = _budget.RegisterReclaimer(GetCandidate, Reclaim);
    }

    // 파일 조회와 디코딩 및 픽셀 복사를 화면 스레드 밖에서 수행합니다.
    public Task<VideoInteractionSources> AcquireAsync(VideoTimelineProject project,
        IReadOnlyDictionary<Guid, VideoAsset> assets,
        IReadOnlyDictionary<Guid, (double Width, double Height)> displaySizes,
        double scaleX, double scaleY, CancellationToken token)
    {
        CancellationTokenSource linked;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
            _operations++;
        }
        return Task.Run(async () =>
        {
            try { return await AcquireCoreAsync(project, assets, displaySizes, scaleX, scaleY, linked.Token).ConfigureAwait(false); }
            finally
            {
                linked.Dispose();
                lock (_sync) { _operations--; if (_disposed && _cancelFinished && _operations == 0) _lifetime.Dispose(); }
            }
        });
    }

    // 획득을 직렬화하여 같은 소스 키의 중복 디코딩을 없애고 실패 시 부분 임대를 반환합니다.
    private async Task<VideoInteractionSources> AcquireCoreAsync(VideoTimelineProject project,
        IReadOnlyDictionary<Guid, VideoAsset> assets,
        IReadOnlyDictionary<Guid, (double Width, double Height)> displaySizes,
        double scaleX, double scaleY, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        var held = new List<Entry>();
        try
        {
            var result = new Dictionary<Guid, SKBitmap>();
            foreach (var clip in VideoTimelineLayout.GetActiveClips(project, project.Playhead))
            {
                token.ThrowIfCancellationRequested();
                if (!assets.TryGetValue(clip.AssetId, out var asset) || !displaySizes.TryGetValue(clip.AssetId, out var size))
                    throw new InvalidOperationException("조작용 영상 원본 또는 표시 크기를 찾지 못했습니다.");
                var width = PixelSize(size.Width, scaleX); var height = PixelSize(size.Height, scaleY);
                var file = new FileInfo(asset.VideoPath);
                var time = VideoTimelineLayout.GetSourceTime(project, clip, project.Playhead);
                var key = new SourceKey(file.FullName.ToUpperInvariant(), file.Length, file.LastWriteTimeUtc.Ticks,
                    time.Ticks, width, height, project.Settings.FrameRateNumerator, project.Settings.FrameRateDenominator);
                Entry? entry;
                lock (_sync)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    if (_entries.TryGetValue(key, out entry)) { entry.Leases++; entry.Sequence = _budget.NextUseSequence(); }
                }
                if (entry is null)
                {
                    entry = await DecodeAsync(key, asset, project.Settings, token).ConfigureAwait(false);
                    lock (_sync)
                    {
                        if (_disposed || token.IsCancellationRequested) { entry.Dispose(); token.ThrowIfCancellationRequested(); throw new ObjectDisposedException(nameof(VideoInteractionSourceCache)); }
                        _entries.Add(key, entry); entry.Leases++;
                    }
                }
                held.Add(entry); result[clip.PlacementId] = entry.Bitmap;
            }
            token.ThrowIfCancellationRequested();
            return new VideoInteractionSources(new ReadOnlyDictionary<Guid, SKBitmap>(result), () => Release(held));
        }
        catch { Release(held); throw; }
        finally { _gate.Release(); }
    }

    // 표시 크기와 화질 배율을 검증하여 픽셀 크기를 올림합니다.
    private static int PixelSize(double size, double scale)
    {
        var pixels = Math.Ceiling(size * scale);
        if (!double.IsFinite(size) || !double.IsFinite(scale) || size <= 0 || scale <= 0 || pixels > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(size));
        return Math.Max(1, (int)pixels);
    }

    // 비트맵과 일시적 BGRA 배열을 각각 선예약하고 한 프레임 디코더 종료까지 배열 예약을 유지합니다.
    private async Task<Entry> DecodeAsync(SourceKey key, VideoAsset asset, VideoProjectSettings settings, CancellationToken token)
    {
        var bytes = checked((long)key.Width * key.Height * 4);
        // 활성 원본은 필수 작업 공간이며 작은 캐시 상한은 반환된 원본에만 적용합니다.
        _budget.Reclaim(checked(bytes * 2));
        var bitmapReservation = await _budget.ReserveAsync(bytes, token).ConfigureAwait(false);
        SKBitmap? bitmap = null;
        try
        {
            var scratch = await _budget.ReserveAsync(bytes, token).ConfigureAwait(false);
            using (scratch)
            {
                var track = Guid.NewGuid(); var placement = Guid.NewGuid();
                var time = TimeSpan.FromTicks(key.SourceTicks);
                var sourceClip = new VideoTimelineClip(Guid.NewGuid(), asset.Id, time, asset.Duration, TrackId: track, PlacementId: placement);
                var canvasWidth = key.Width + key.Width % 2; var canvasHeight = key.Height + key.Height % 2;
                var snapshot = new VideoTimelineProject(Guid.NewGuid(), VideoTimelineProject.CurrentSchemaVersion,
                    settings with { Width = canvasWidth, Height = canvasHeight, PlaybackSpeed = 1 }, [sourceClip], TimeSpan.Zero, 80,
                    [new(track, "원본")], [new(placement, 0, 0, canvasWidth, canvasHeight, Stretch: true, Crop: null)]);
                var source = new VideoCompositionFrameSource(_ffmpeg, snapshot,
                    new Dictionary<Guid, string> { [asset.Id] = asset.VideoPath }, key.Width, key.Height,
                    new Dictionary<Guid, VideoAsset> { [asset.Id] = asset }, singleFrame: true);
                try
                {
                    var pixels = await source.RenderFrameAsync(TimeSpan.Zero, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    bitmap = new SKBitmap(key.Width, key.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                    if (bitmap.GetPixels() == IntPtr.Zero) throw new OutOfMemoryException("조작용 비트맵 할당에 실패했습니다.");
                    Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
                    bitmap.SetImmutable();
                }
                finally { source.Dispose(); await source.Completion.ConfigureAwait(false); }
            }
            return new Entry(key, bitmap!, bytes, bitmapReservation!, _budget.NextUseSequence());
        }
        catch { bitmap?.Dispose(); bitmapReservation?.Dispose(); throw; }
    }

    // 사용 중이 아닌 가장 오래된 소스만 회수 대상으로 선택합니다.
    private Entry? Oldest() => _entries.Values.Where(e => e.Leases == 0).MinBy(e => e.Sequence);

    // 전역 회수자에게 사용권이 없는 캐시의 실제 사용 순서를 제공합니다.
    private (long Sequence, bool Protected)? GetCandidate()
    {
        lock (_sync) return Oldest() is { } entry ? (entry.Sequence, false) : null;
    }

    // 후보 순서를 재확인하여 획득과 경합한 비트맵을 폐기하지 않습니다.
    private bool Reclaim(long sequence)
    {
        lock (_sync) { var entry = Oldest(); if (entry is null || entry.Sequence != sequence) return false; Remove(entry); return true; }
    }

    // 캐시 소유권과 실제 픽셀 및 RAM 예약을 함께 제거합니다.
    private void Remove(Entry entry) { _entries.Remove(entry.Key); entry.Dispose(); }

    // 마지막 임대 반환 후 종료된 캐시와 줄어든 예산의 잉여를 정리합니다.
    private void Release(List<Entry> entries)
    {
        lock (_sync)
        {
            foreach (var entry in entries) entry.Leases--;
            while ((_disposed || IdleBytes() > Capacity || _budget.OptionalAllocationsPaused) && Oldest() is { } old) Remove(old);
        }
        _budget.NotifyReclaimable();
    }

    // 활성 임대 공간과 분리하여 반환된 비트맵의 보존량만 집계합니다.
    private long IdleBytes() => _entries.Values.Where(entry => entry.Leases == 0).Sum(entry => entry.Bytes);

    // 진행 중 획득을 취소하고 사용 중인 비트맵은 마지막 임대 반환까지 보존합니다.
    public void Dispose()
    {
        lock (_sync) { if (_disposed) return; _disposed = true; }
        _lifetime.Cancel(); _reclaimer.Dispose();
        lock (_sync)
        {
            _cancelFinished = true;
            while (Oldest() is { } old) Remove(old);
            if (_operations == 0) _lifetime.Dispose();
        }
    }

    private sealed record SourceKey(string Path, long Length, long ModifiedTicks, long SourceTicks, int Width, int Height, int FpsNumerator, int FpsDenominator);
    private sealed class Entry(SourceKey key, SKBitmap bitmap, long bytes, IDisposable reservation, long sequence) : IDisposable
    {
        public SourceKey Key { get; } = key;
        public SKBitmap Bitmap { get; } = bitmap;
        public long Bytes { get; } = bytes;
        public long Sequence { get; set; } = sequence;
        public int Leases { get; set; }
        // 캐시 내부의 단일 소유권에서 픽셀과 예약을 반환합니다.
        public void Dispose() { Bitmap.Dispose(); reservation.Dispose(); }
    }
}

// 비트맵을 직접 폐기하지 않고 공유 캐시에 읽기 사용권을 반환합니다.
internal sealed class VideoInteractionSources : IDisposable
{
    private Action? _release;
    public IReadOnlyDictionary<Guid, SKBitmap> Sources { get; }
    // 읽기 전용 배치별 소스와 한 번만 실행할 반환 동작을 저장합니다.
    internal VideoInteractionSources(IReadOnlyDictionary<Guid, SKBitmap> sources, Action release) { Sources = sources; _release = release; }
    // 중복 종료와 늦게 끝난 획득에서도 임대를 한 번만 반환합니다.
    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}
