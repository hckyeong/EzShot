using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json;
using EzShot.App.Services;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.ImageEditing.ShareX.Rendering;
using EzShot.Infrastructure.Recording;
using EzShot.Infrastructure.VideoEditing;
using EzShot.Infrastructure.VideoLibrary;
using EzShot.NativeBridge;

namespace EzShot.DesktopHost;

internal sealed partial class DesktopVideoWorkspace
{
    private readonly SemaphoreSlim _audioGate = new(1, 1);
    private readonly object _frameRequestGate = new();
    private CancellationTokenSource? _frameRequest;
    private PreviewSession? _preview;
    private IDisposable? _pause;
    private NativeAudioReader? _audioReader;
    private IDisposable? _audioLease;
    private VideoTimelineProject? _audioProject;
    private CancellationTokenSource? _exportCancellation;
    private TaskCompletionSource? _exportDone;
    private double _exportProgress;

    private sealed record PreviewSession(VideoTimelineProject Project, int Divisor, int Fps, VideoPreviewRenderPlan Plan,
        NativeVideoFrameSource Source, VideoPreviewRenderCoordinator Scheduler, IDisposable Budget, IDisposable[] Assets);

    // 가장 최신 탐색만 유지하고 기존 렌더 조정자의 현재 프레임 우선 순위를 사용합니다.
    private async Task<HostResponse> FrameAsync(JsonElement args, CancellationToken token)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (_frameRequestGate)
        {
            CancelSafely(_frameRequest);
            _frameRequest = request;
        }
        try
        {
            token = request.Token;
            PreviewSession preview;
            TimeSpan position;
            await _gate.WaitAsync(token);
            try
            {
                await InitializeAsync(token);
                var project = DisplayProject;
                if (!project.HasContent) return new HostResponse(null, []);
                position = Time(args, "at", _sourceMode ? _sourceTime : project.Playhead);
                preview = await GetPreviewAsync(project, token);
            }
            finally { _gate.Release(); }
            var scheduler = preview.Scheduler;
            using var frame = Flag(args, "playing") ? await scheduler.GetFrameAsync(position, token) : await scheduler.GetCurrentFrameAsync(position, token);
            token.ThrowIfCancellationRequested();
            var profile = preview.Plan.Profile;
            long index = Math.Clamp(preview.Plan.FrameIndex(position), 0, preview.Plan.TotalFrames - 1);
            return PackFrame(profile, preview.Plan.PositionAt(index), frame.Pixels);
        }
        finally
        {
            lock (_frameRequestGate)
                if (ReferenceEquals(_frameRequest, request)) _frameRequest = null;
        }
    }

    // 원본 트림과 편집본은 같은 크기·시각 헤더 및 BGRA 응답을 사용합니다.
    private static HostResponse PackFrame(VideoPreviewProfile profile, TimeSpan position, ReadOnlyMemory<byte> pixels)
    {
        var bytes = new byte[checked(pixels.Length + 24)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, profile.Width);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), profile.Height);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), profile.Width * 4);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), pixels.Length);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(16), position.Ticks);
        pixels.CopyTo(bytes.AsMemory(24));
        return new HostResponse(null, bytes);
    }

    // 변경된 계획만 교체하여 수정 전후와 재생 위치 변경 사이에 RAM 프레임을 재사용합니다.
    private async Task<PreviewSession> GetPreviewAsync(VideoTimelineProject project, CancellationToken token)
    {
        if (_preview is { } previous && previous.Divisor == _divisor && previous.Fps == _fps &&
            previous.Project.ProjectId == project.ProjectId && SamePixels(previous.Project, project))
            return previous;
        await ReleasePreviewAsync();
        var assets = AssetsFor(project);
        var formatted = VideoPreviewFrameRate.CreateProject(project, _fps);
        var size = VideoPreviewQuality.GetDimensions(formatted.CanvasBounds.Width, formatted.CanvasBounds.Height, _divisor);
        var plan = CreatePreviewPlan(formatted, assets, size.Width, size.Height, _divisor);
        var leases = AcquireAssets(assets);
        IDisposable? budget = null;
        NativeVideoFrameSource? source = null;
        try
        {
            budget = await _memory.RegisterSessionAsync(plan.Profile.FrameBytes, assets.Values.Any(asset => asset.AudioKind != VideoAudioKind.None), token);
            source = CreateFrameSource(formatted, assets, plan.Profile);
            var scheduler = new VideoPreviewRenderCoordinator(plan, _cache, source.RenderIntoAsync, startPaused: _interacting);
            _preview = new(project, _divisor, _fps, plan, source, scheduler, budget, leases);
            if (_interacting)
            {
                _pause = scheduler.AcquireInteractionPause();
                scheduler.ReleaseInitialInteractionPause();
            }
            return _preview;
        }
        catch
        {
            if (source is not null) { source.Dispose(); await source.Completion; }
            budget?.Dispose();
            foreach (var lease in leases) lease.Dispose();
            throw;
        }
    }

    // 화면 스크롤·재생 위치 변경에 한해 기존 렌더 세션을 유지합니다.
    private static bool SamePixels(VideoTimelineProject left, VideoTimelineProject right) =>
        left.Settings == right.Settings && left.BackgroundColor == right.BackgroundColor &&
        left.RetainedCanvasBounds == right.RetainedCanvasBounds && left.Clips.SequenceEqual(right.Clips) &&
        left.Placements.SequenceEqual(right.Placements) && left.Effects.SequenceEqual(right.Effects) &&
        left.LayerOrder.SequenceEqual(right.LayerOrder) && left.EffectTracks.SequenceEqual(right.EffectTracks);

    // 새 파일 버전과 프로젝트의 기존 캐시 키를 연결합니다.
    private static VideoPreviewRenderPlan CreatePreviewPlan(VideoTimelineProject project,
        IReadOnlyDictionary<Guid, VideoAsset> assets, int width, int height, int divisor) =>
        new(project, width, height, divisor, assets.ToDictionary(pair => pair.Key, pair =>
        {
            var file = new FileInfo(pair.Value.VideoPath);
            return $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
        }));

    // 네이티브 영상 합성과 예산 예약에 기존 효과 렌더러를 사용합니다.
    private NativeVideoFrameSource CreateFrameSource(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets, VideoPreviewProfile profile) =>
        new(project, assets.ToDictionary(pair => pair.Key, pair => pair.Value.VideoPath), profile.Width, profile.Height,
            ShareXSceneRenderer.RenderVideoEffectPixels, _memory.Managed.ReserveAsync);

    // 편집 프로젝트의 원본만 검증하고 각 작업이 소비할 목록을 고정합니다.
    private IReadOnlyDictionary<Guid, VideoAsset> AssetsFor(VideoTimelineProject project) =>
        project.Clips.Select(clip => clip.AssetId).Distinct().Select(FindAsset).ToDictionary(asset => asset.Id);

    // 원본 요청과 사용권의 수명을 동일하게 두고 중간 실패분을 반환합니다.
    private IDisposable[] AcquireAssets(IReadOnlyDictionary<Guid, VideoAsset> assets)
    {
        var leases = new List<IDisposable>(assets.Count);
        try
        {
            foreach (var asset in assets.Values) leases.Add(_library.AcquireLease(asset.Id));
            return leases.ToArray();
        }
        catch
        {
            foreach (var lease in leases) lease.Dispose();
            throw;
        }
    }

    // 포인터 조작 중 선행 렌더를 보류하며 사용자 요청은 계속 처리합니다.
    private void SetInteraction(bool active)
    {
        if (_interacting == active) return;
        _interacting = active;
        if (active) _pause = _preview?.Scheduler.AcquireInteractionPause();
        else
        {
            _pause?.Dispose();
            _pause = null;
            EndPlacementDrag();
        }
    }

    // 재생 범위와 메모리 현황은 기존 캐시 상태를 그대로 읽습니다.
    private HostResponse CacheSnapshot(JsonElement args)
    {
        var snapshot = _cache.GetSnapshot((long)Number(args, "revision", -1));
        return new HostResponse(snapshot is null ? null : new
        {
            snapshot.Revision, ranges = snapshot.Ranges.Select(range => new { start = range.Start.TotalSeconds, end = range.End.TotalSeconds }),
            bytes = _cache.AllocatedBytes
        });
    }

    // 썸네일 파일을 영상 목록의 원본 임대 안에서 바이트로 제공합니다.
    private async Task<HostResponse> ThumbnailAsync(Guid id, CancellationToken token)
    {
        using var lease = _library.AcquireLease(id);
        var path = await _media.EnsureThumbnailAsync(FindAsset(id), token);
        return new HostResponse(null, await File.ReadAllBytesAsync(path, token));
    }

    // 타임라인 요청 범위의 원본 파형을 Rust 타일 집계에 전달합니다.
    private async Task<HostResponse> WaveformAsync(JsonElement args, CancellationToken token)
    {
        var id = Id(args, "assetId");
        using var lease = _library.AcquireLease(id);
        var asset = FindAsset(id);
        var request = new VideoWaveformRequest(id, Number(args, "start"), Number(args, "end", asset.Duration.TotalSeconds),
            Math.Clamp(checked((int)Number(args, "columns", 128)), 1, 2048), Flag(args, "detailed"));
        return new HostResponse(await _media.GetWaveformSliceAsync(asset, request, token));
    }

    // 전체 믹스와 콘텐츠 사용권을 준비한 뒤 동일하게 열린 파일을 재생 동안 유지합니다.
    private async Task<HostResponse> PrepareAudioAsync(CancellationToken token)
    {
        var (project, assets, leases) = await CaptureMediaAsync(display: true, token);
        try
        {
            await _audioGate.WaitAsync(token);
            try
            {
                if (_audioProject is { } previous && previous.ProjectId == project.ProjectId && SamePixels(previous, project) &&
                    previous.Tracks.SequenceEqual(project.Tracks)) return new HostResponse(new { ready = _audioReader is not null });
                ClearAudio();
                var path = await _media.EnsurePlaybackAudioAsync(project, assets, token);
                _audioProject = project;
                if (path is null) return new HostResponse(new { ready = false });
                _audioLease = _media.AcquirePreviewLease(path);
                try { _audioReader = await NativeAudioReader.OpenAsync(path, token); }
                catch { ClearAudio(); throw; }
                return new HostResponse(new { ready = true, rate = _audioReader.Info.SampleRate, channels = _audioReader.Info.Channels });
            }
            finally { _audioGate.Release(); }
        }
        finally { foreach (var lease in leases) lease.Dispose(); }
    }

    // 스테레오 PCM의 제한된 구간을 이진 응답으로 전송합니다.
    private async Task<HostResponse> ReadAudioAsync(JsonElement args, CancellationToken token)
    {
        await _audioGate.WaitAsync(token);
        try
        {
            if (_audioReader is not { } reader) return new HostResponse(null, []);
            var frames = Math.Clamp(checked((int)Number(args, "frames", 24000)), 1, 48000);
            var channels = checked((int)reader.Info.Channels);
            var start = checked((long)Math.Round(Number(args, "at") * reader.Info.SampleRate));
            var samples = new float[checked(frames * channels)];
            var block = await reader.ReadAsync(samples, start, token);
            var length = checked(block.FrameCount * channels);
            var bytes = new byte[24 + length * 4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, reader.Info.SampleRate);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), channels);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), block.FrameCount);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(16), block.StartFrame);
            Buffer.BlockCopy(samples, 0, bytes, 24, length * 4);
            return new HostResponse(null, bytes);
        }
        finally { _audioGate.Release(); }
    }

    // 장시간 미디어 작업 전에 편집 모델과 원본 사용권을 짧게 잠가 확보합니다.
    private async Task<(VideoTimelineProject Project, IReadOnlyDictionary<Guid, VideoAsset> Assets, IDisposable[] Leases)>
        CaptureMediaAsync(bool display, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            await InitializeAsync(token);
            var project = display ? DisplayProject : Editor.Project;
            var assets = AssetsFor(project);
            return (project, assets, AcquireAssets(assets));
        }
        finally { _gate.Release(); }
    }

    // 인코딩 진행 상태를 별도 조회로 제공하며 한 번에 하나의 출력만 실행합니다.
    private async Task<HostResponse> ExportAsync(JsonElement args, CancellationToken token)
    {
        using var exporting = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (Interlocked.CompareExchange(ref _exportCancellation, exporting, null) is not null)
            throw new InvalidOperationException("다른 내보내기가 진행 중입니다.");
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _exportDone = done;
        Volatile.Write(ref _exportProgress, 0);
        try
        {
            var path = Path.GetFullPath(String(args, "path"));
            var format = Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase) ? VideoTimelineExportFormat.Gif : VideoTimelineExportFormat.Mp4;
            var options = new VideoTimelineExportOptions
            {
                Format = format, Scale = Number(args, "scale", 1),
                FrameRate = NullableNumber(args, "fps") is { } fps ? checked((int)fps) : null,
                VideoBitrate = checked((int)Number(args, "bitrate", 8_000_000))
            };
            var (project, assets, leases) = await CaptureMediaAsync(display: false, exporting.Token);
            try
            {
                var progress = new ExportProgress(percent => Volatile.Write(ref _exportProgress, percent));
                if (Flag(args, "proxy"))
                    await ExportProxyAsync(project, assets, path, options, progress, exporting.Token);
                else
                    await _media.ExportAsync(project, assets, path, options, progress, exporting.Token);
                return new HostResponse(new { path });
            }
            finally { foreach (var lease in leases) lease.Dispose(); }
        }
        finally
        {
            done.TrySetResult();
            Interlocked.CompareExchange(ref _exportCancellation, null, exporting);
        }
    }

    // 프록시는 기존 미리보기 품질과 일치하는 RAM 프레임을 우선 사용합니다.
    private async Task ExportProxyAsync(VideoTimelineProject project, IReadOnlyDictionary<Guid, VideoAsset> assets,
        string path, VideoTimelineExportOptions options, IProgress<FfmpegProgress> progress, CancellationToken token)
    {
        var divisor = Volatile.Read(ref _divisor);
        project = VideoPreviewFrameRate.CreateProject(project, Volatile.Read(ref _fps));
        var size = VideoPreviewQuality.GetDimensions(project.CanvasBounds.Width, project.CanvasBounds.Height, divisor);
        var plan = CreatePreviewPlan(project, assets, size.Width, size.Height, divisor);
        using var budget = await _memory.RegisterSessionAsync(plan.Profile.FrameBytes, project.Clips.Any(), token);
        var source = CreateFrameSource(project, assets, plan.Profile);
        try
        {
            var frame = new byte[checked((int)plan.Profile.FrameBytes)];
            using var scratch = await _memory.Managed.ReserveAsync(frame.Length, token);
            await _media.ExportPreviewAsync(project, assets, path, options, plan.Profile, plan.TotalFrames, async (index, destination, request) =>
            {
                using var cached = _cache.TryAcquire(plan.GetKey(index), recordAccess: false);
                if (cached is not null) { await destination.WriteAsync(cached.Pixels, request); return; }
                await source.RenderIntoAsync(plan.PositionAt(index), frame, request);
                await destination.WriteAsync(frame, request);
            }, progress, token);
        }
        finally { source.Dispose(); await source.Completion; }
    }

    // 출력기의 진행 통지를 같은 비동기 요청에서 받아 둡니다.
    private sealed class ExportProgress(Action<double> report) : IProgress<FfmpegProgress>
    {
        // 진행값을 폴링 응답에 게시합니다.
        public void Report(FfmpegProgress value) => report(value.Percentage);
    }

    // 출력 취소는 명령에 연결된 토큰으로 전달합니다.
    private HostResponse CancelExport()
    {
        CancelSafely(Volatile.Read(ref _exportCancellation));
        return new HostResponse(null);
    }

    // 이미 끝난 요청에서 취소를 경쟁적으로 받는 경우에도 반환을 완료합니다.
    private static void CancelSafely(CancellationTokenSource? request)
    {
        try { request?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    // 진행 중 프레임 작업을 중단한 뒤 합성기와 각 원본 사용권을 반환합니다.
    private async Task ReleasePreviewAsync()
    {
        if (_preview is not { } preview) return;
        _preview = null;
        _pause?.Dispose();
        _pause = null;
        preview.Scheduler.Dispose();
        preview.Source.Dispose();
        await Task.WhenAll(preview.Scheduler.Completion, preview.Source.Completion);
        preview.Budget.Dispose();
        foreach (var lease in preview.Assets) lease.Dispose();
    }

    // 혼합 원본과 캐시 파일 사용권을 해제합니다.
    private void ClearAudio()
    {
        _audioReader?.Dispose();
        _audioReader = null;
        _audioLease?.Dispose();
        _audioLease = null;
        _audioProject = null;
    }

    // 원본을 삭제하기 전 영상·오디오 작업자가 사용한 핸들의 반환을 기다립니다.
    private async Task ReleaseMediaAsync()
    {
        SetInteraction(false);
        await ReleaseInspectionAsync();
        _inspectionSources?.Dispose();
        _inspectionSources = null;
        await ReleasePreviewAsync();
        await _audioGate.WaitAsync();
        try { ClearAudio(); }
        finally { _audioGate.Release(); }
    }

    // 창 종료 시 마지막 편집을 저장하고 스케줄러·출력 버퍼를 반환합니다.
    internal async Task CloseAsync()
    {
        if (_closing) return;
        _closing = true;
        _lifetime.Cancel();
        await _gate.WaitAsync();
        try
        {
            await ReleaseMediaAsync();
            if (_dirty && _editor is not null) await _store.SaveAsync(_editor.Project, CancellationToken.None);
        }
        finally
        {
            _editor?.Dispose();
            EndPlacementDrag();
            _cache.Dispose();
            _memoryWindow.Dispose();
            _gate.Release();
        }
        if (_exportDone is { } export) await export.Task;
        await _cache.Completion;
        _lifetime.Dispose();
    }
}
