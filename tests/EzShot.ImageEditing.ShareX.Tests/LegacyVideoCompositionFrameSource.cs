// Rust 이전 직전 제품 공급기의 픽셀 비교 전용 기준본입니다. 제품 빌드에는 포함하지 않습니다.
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using EzShot.Core.VideoEditing;
using EzShot.Core.VideoLibrary;
using EzShot.Infrastructure.VideoEditing;
using EzShot.ImageEditing.ShareX.Rendering;

namespace EzShot.ImageEditing.ShareX.Tests;

// 현재 시간 구간만 디코딩하고 요청된 프레임을 하나씩 공통 재생 시계에 공급합니다.
internal sealed class LegacyVideoCompositionFrameSource : IDisposable
{
    private readonly string _ffmpeg;
    private readonly VideoTimelineProject _project;
    private readonly IReadOnlyDictionary<Guid, string> _paths;
    private readonly IReadOnlyDictionary<Guid, VideoAsset>? _assets;
    private readonly int _width, _height;
    private readonly long _totalFrames;
    private readonly bool _singleFrame;
    private readonly long[] _boundaries;
    private readonly VideoEffectResources _effects = new(ShareXSceneRenderer.WriteVideoEffectPng);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _processLock = new();
    private Process? _process;
    private NamedPipeServerStream? _pipe;
    private Task? _connection;
    private Task<string>? _errors;
    private long _nextFrame = -1, _segmentEnd;
    private bool _disposed;
    private Task _decoderStopped = Task.CompletedTask;
    private Task? _resourcesReleased;
    private byte[]? _preparedPixels;
    private long _preparedFrame = -1;
    public Task Completion { get { lock (_processLock) return _resourcesReleased ?? _decoderStopped; } }
    public int FrameBytes => checked(_width * _height * 4);

    // 기존 여섯 인자 생성자의 바이너리 계약을 보존하고 연속 공급 경로를 선택합니다.
    public LegacyVideoCompositionFrameSource(string ffmpeg, VideoTimelineProject project, IReadOnlyDictionary<Guid, string> paths, int width, int height,
        IReadOnlyDictionary<Guid, VideoAsset>? assets = null)
        : this(ffmpeg, project, paths, width, height, assets, false) { }

    // 저장된 스냅샷과 사용권이 고정된 원본 경로로 단일 또는 연속 디코더를 구성합니다.
    public LegacyVideoCompositionFrameSource(string ffmpeg, VideoTimelineProject project, IReadOnlyDictionary<Guid, string> paths, int width, int height,
        IReadOnlyDictionary<Guid, VideoAsset>? assets, bool singleFrame)
    {
        if (width <= 0 || height <= 0 || (long)width * height > VideoPreviewQuality.MaximumFrameBytes / 4)
            throw new ArgumentException("미리보기 프레임 크기가 허용 범위를 벗어납니다.");
        project = VideoPreviewCanonicalizer.Normalize(project);
        _ffmpeg = ffmpeg; _project = project; _paths = paths; _width = width; _height = height; _assets = assets;
        _singleFrame = singleFrame;
        _totalFrames = Math.Max(Math.Max(1, FrameIndex(VideoTimelineLayout.GetDuration(project))),
            project.Effects.Count == 0 ? 0 : project.Effects.Max(e => EffectFrameIndex(e.End)));
        _boundaries = project.Clips.SelectMany(c => new[] { FrameIndex(VideoTimelineLayout.GetClipStart(project, c)), FrameIndex(VideoTimelineLayout.GetClipEnd(project, c)) })
            .Concat(project.Effects.Where(e => e.IsVisible && e.Style.Opacity > 0 && project.EffectTracks.Any(t => t.Id == e.TrackId && t.IsVisible))
                .SelectMany(e => new[] { EffectFrameIndex(e.Start), EffectFrameIndex(e.End) }))
            .Append(0).Append(_totalFrames).Distinct().Order().ToArray();
    }

    // 동일 구간의 연속 프레임은 파이프를 재사용하고 탐색 또는 컷 경계에서만 다시 엽니다.
    public async Task<byte[]> RenderFrameAsync(TimeSpan position, CancellationToken token)
    {
        return (await RenderCoreAsync(position, null, token).ConfigureAwait(false))!;
    }

    // 호출자 소유 버퍼에 한 프레임을 직접 읽고 부분 읽기 실패 시 디코더 종료까지 기다립니다.
    internal async Task RenderIntoAsync(TimeSpan position, Memory<byte> destination, CancellationToken token)
    {
        await RenderCoreAsync(position, destination, token).ConfigureAwait(false);
    }

    // 준비 배열은 그대로 반환하고 필요한 경우에만 배열을 할당하여 두 경로의 프레임 순서와 수명을 공유합니다.
    private async Task<byte[]?> RenderCoreAsync(TimeSpan position, Memory<byte>? destination, CancellationToken token)
    {
        if (destination is { } supplied && supplied.Length != FrameBytes) throw new ArgumentException("프레임 버퍼 크기가 일치하지 않습니다.", nameof(destination));
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var frame = Math.Clamp(FrameIndex(position), 0, _totalFrames - 1);
            if (_preparedPixels is { } prepared && _preparedFrame == frame)
            {
                _preparedPixels = null; _preparedFrame = -1;
                if (destination is { } preparedDestination) prepared.AsMemory().CopyTo(preparedDestination);
                return prepared;
            }
            byte[]? pixels = null;
            var target = destination ?? (pixels = new byte[FrameBytes]).AsMemory();
            if (_process is null || frame != _nextFrame || frame >= _segmentEnd)
            {
                await StopDecoderAsync().ConfigureAwait(false);
                // 픽셀 비교 기준은 전역 앱 예산을 사용하지 않으며 디코더·그래프·탐색 로직은 이전 제품 그대로입니다.
                StartDecoder(frame);
            }
            NamedPipeServerStream pipe;
            Task connection, stopped;
            Task<string>? errors;
            lock (_processLock)
            {
                pipe = _pipe ?? throw new OperationCanceledException();
                connection = _connection ?? throw new OperationCanceledException();
                stopped = _decoderStopped;
                errors = _errors;
            }
            if (!connection.IsCompleted)
            {
                await Task.WhenAny(connection, stopped).WaitAsync(token).ConfigureAwait(false);
                if (!connection.IsCompleted)
                    throw new InvalidDataException($"미리보기 디코더가 파이프 연결 전에 종료됐습니다. {(errors is null ? "" : await errors.ConfigureAwait(false))}");
            }
            await connection.WaitAsync(token).ConfigureAwait(false);
            try { await pipe.ReadExactlyAsync(target, token).ConfigureAwait(false); }
            catch (EndOfStreamException)
            {
                await StopDecoderAsync().ConfigureAwait(false);
                var message = errors is null ? "" : await errors.ConfigureAwait(false);
                throw new InvalidDataException($"동시 영상 프레임을 읽지 못했습니다. {message}");
            }
            _nextFrame = frame + 1;
            return pixels;
        }
        catch { await StopDecoderAsync().ConfigureAwait(false); throw; }
        finally { _gate.Release(); }
    }

    // 첫 프레임을 실제 디코딩하여 준비 오류를 확인하고 재생기의 첫 요청에 같은 버퍼를 전달합니다.
    public async Task PrepareFrameAsync(TimeSpan position, CancellationToken token)
    {
        var pixels = await RenderFrameAsync(position, token).ConfigureAwait(false);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _preparedFrame = Math.Clamp(FrameIndex(position), 0, _totalFrames - 1);
            _preparedPixels = pixels;
        }
        finally { _gate.Release(); }
    }

    // 절대 원본 PTS를 공통 출력 격자에 맞춰 탐색과 연속 디코딩의 샘플링 위상을 유지합니다.
    private void StartDecoder(long frame)
    {
        var project = _project;
        _effects.BeginBatch();
        _segmentEnd = _boundaries.First(value => value > frame);
        if (_singleFrame) _segmentEnd = Math.Min(_segmentEnd, frame + 1);
        var active = project.Tracks.SelectMany(track => project.Clips.Where(c => c.TrackId == track.Id &&
            FrameIndex(VideoTimelineLayout.GetClipStart(project, c)) <= frame && frame < FrameIndex(VideoTimelineLayout.GetClipEnd(project, c)))).ToArray();
        var fps = $"{project.Settings.FrameRateNumerator}/{project.Settings.FrameRateDenominator}";
        var duration = (double)(_segmentEnd - frame) * project.Settings.FrameRateDenominator / project.Settings.FrameRateNumerator;
        var pipeName = "EzShot-preview-" + Guid.NewGuid().ToString("N");
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-nostdin", "-copyts", "-start_at_zero", "-filter_complex_threads", "1" };
        foreach (var clip in active)
        {
            var outputTime = TimeSpan.FromTicks((long)decimal.Round((decimal)frame * project.Settings.FrameRateDenominator * TimeSpan.TicksPerSecond / project.Settings.FrameRateNumerator, 0, MidpointRounding.AwayFromZero));
            var sourceStart = VideoTimelineLayout.GetSourceTime(project, clip, outputTime).TotalSeconds;
            var asset = _assets?.GetValueOrDefault(clip.AssetId);
            var preroll = asset is null ? 2d * project.Settings.FrameRateDenominator / project.Settings.FrameRateNumerator : 2d * asset.FrameRateDenominator / asset.FrameRateNumerator;
            var seek = Math.Max(0, sourceStart - preroll);
            // 컷을 인위적인 입력 EOF로 만들지 않고 이전 키프레임부터 읽어 VFR의 긴 표본 간격도 보존합니다.
            args.AddRange(["-threads", "1", "-ss", Number(seek), "-noaccurate_seek", "-i", _paths[clip.AssetId]]);
        }
        var filter = new StringBuilder($"color=c={VideoEffectFilter.Background(project.BackgroundColor)}:s={_width}x{_height}:r={fps}:d={Number(duration)},format=bgra[b0];");
        var bounds = project.CanvasBounds;
        var composed = "b0";
        var nextInput = active.Length;
        foreach (var layer in project.LayerOrder)
        {
            if (project.EffectTracks.Any(track => track.Id == layer))
            {
                composed = VideoEffectFilter.Append(filter, args, composed, project, frame, _segmentEnd - frame,
                    _width, _height, project.Settings.FrameRateNumerator, project.Settings.FrameRateDenominator, nextInput, _effects, effectTrackId: layer);
                nextInput = args.Count(value => value == "-i");
                continue;
            }
            foreach (var (clip, index) in active.Select((clip, index) => (clip, index)).Where(item => item.clip.TrackId == layer))
            {
                var placement = project.Placements.First(p => p.Id == clip.PlacementId);
                var x = Math.Round((placement.X - bounds.X) * _width / bounds.Width, MidpointRounding.AwayFromZero);
                var y = Math.Round((placement.Y - bounds.Y) * _height / bounds.Height, MidpointRounding.AwayFromZero);
                var w = Math.Max(1, (int)Math.Round(placement.Width * _width / bounds.Width, MidpointRounding.AwayFromZero));
                var h = Math.Max(1, (int)Math.Round(placement.Height * _height / bounds.Height, MidpointRounding.AwayFromZero));
                var sizing = placement.Stretch ? $"{w}:{h}" : $"w='max(1,round(min({w},{h}*dar)))':h='max(1,round(min({h},{w}/dar)))'";
                filter.Append('[').Append(index).Append(":v:0]settb=AVTB,setpts=(PTS-(").Append(Number((double)(VideoPreviewCanonicalizer.SourceOriginTicks(clip) / TimeSpan.TicksPerSecond))).Append(")/TB)/")
                    .Append(Number(VideoTimelineLayout.GetEffectiveSpeed(project, clip))).Append(",fps=").Append(fps)
                    .Append(":start_time=").Append(Number((double)frame * project.Settings.FrameRateDenominator / project.Settings.FrameRateNumerator))
                    .Append(":eof_action=pass,trim=end_frame=").Append(_segmentEnd - frame).Append(",setpts=PTS-STARTPTS")
                    .Append(EzShot.Infrastructure.VideoEditing.VideoCropFilter.Create(placement.Crop, preview: true))
                    .Append(",scale=").Append(sizing).Append(":flags=bilinear,setsar=1,format=bgra[v").Append(index).Append("];")
                    .Append('[').Append(composed).Append("][v").Append(index).Append("]overlay=x=").Append(Number(x));
                if (!placement.Stretch) filter.Append("+(").Append(w).Append("-overlay_w)/2");
                filter.Append(":y=").Append(Number(y));
                if (!placement.Stretch) filter.Append("+(").Append(h).Append("-overlay_h)/2");
                filter.Append(":format=rgb:eof_action=pass:repeatlast=0[b").Append(index + 1).Append("];");
                composed = "b" + (index + 1);
            }
        }
        filter.Append('[').Append(composed).Append("]format=bgra[out]");
        args.AddRange(["-filter_complex", filter.ToString(), "-map", "[out]", "-an", "-sn", "-frames:v", (_segmentEnd - frame).ToString(CultureInfo.InvariantCulture),
            "-threads", "1", "-pix_fmt", "bgra", "-f", "rawvideo", @"\\.\pipe\" + pipeName]);
        var start = new ProcessStartInfo(_ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var argument in args) start.ArgumentList.Add(argument);
        lock (_processLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pipe = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 1024 * 1024, 0);
            _connection = _pipe.WaitForConnectionAsync();
            _process = Process.Start(start) ?? throw new IOException("미리보기 디코더를 시작하지 못했습니다.");
            _errors = ReadErrorsAsync(_process.StandardError);
            _decoderStopped = DrainDecoderAsync(_process, _errors);
        }
        _nextFrame = frame;
    }

    // 시간 경계를 최종 출력과 같은 정수 프레임 기준으로 반올림합니다.
    private long FrameIndex(TimeSpan time) => checked((long)decimal.Round((decimal)time.Ticks * _project.Settings.FrameRateNumerator /
        _project.Settings.FrameRateDenominator / TimeSpan.TicksPerSecond, 0, MidpointRounding.AwayFromZero));
    // 효과의 실제 시작·끝보다 이른 프레임에 표시하지 않도록 경계를 올림합니다.
    private long EffectFrameIndex(TimeSpan time) => VideoEffectTiming.GetBoundaryFrame(time,
        _project.Settings.FrameRateNumerator, _project.Settings.FrameRateDenominator);
    // FFmpeg 수치는 운영체제 소수점 문화권에 영향받지 않게 기록합니다.
    private static string Number(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);
    // 이 기준 공급자의 디코더만 종료하며 종료 확인 직후 자연 종료된 프로세스의 경합만 허용합니다.
    private Task StopDecoderAsync()
    {
        lock (_processLock)
        {
            var process = _process; _process = null; _errors = null; _nextFrame = -1;
            _pipe?.Dispose();
            _pipe = null;
            var connection = _connection; _connection = null;
            if (connection is not null) _decoderStopped = ObserveConnectionStopAsync(_decoderStopped, connection);
            if (process is null) return _decoderStopped;
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Exception error) when ((error is AggregateException or System.ComponentModel.Win32Exception) && process.HasExited) { }
            return _decoderStopped;
        }
    }

    // 연결 중 종료된 파이프의 완료도 관찰하여 해제되지 않은 비동기 작업을 남기지 않습니다.
    private static async Task ObserveConnectionStopAsync(Task stopped, Task connection)
    {
        try { await connection.ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
        await stopped.ConfigureAwait(false);
    }

    // 종료·오류 파이프 반환 뒤 상태 조회와 같은 잠금에서 핸들을 해제합니다.
    private async Task DrainDecoderAsync(Process process, Task<string>? errors)
    {
        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            if (errors is not null) await errors.ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or ObjectDisposedException) { }
        finally { lock (_processLock) process.Dispose(); }
    }

    // 손상 파일의 반복 오류도 파이프를 계속 비우되 보관량은 8천 문자로 제한합니다.
    private static async Task<string> ReadErrorsAsync(StreamReader reader)
    {
        var text = new StringBuilder();
        var buffer = new char[2048];
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            var remaining = 8192 - text.Length;
            if (remaining > 0) text.Append(buffer, 0, Math.Min(read, remaining));
        }
        return text.ToString();
    }
    // 창 종료와 소스 교체가 대기 중인 파이프 읽기를 즉시 해제하게 합니다.
    public void Dispose()
    {
        lock (_processLock)
        {
            if (_disposed) return;
            _disposed = true;
            _resourcesReleased = ReleaseEffectsAsync(StopDecoderAsync());
        }
        _preparedPixels = null;
    }

    // 진행 중인 렌더 호출과 디코더 종료 뒤에만 도형 PNG 사용권을 반환합니다.
    private async Task ReleaseEffectsAsync(Task stopped)
    {
        await stopped.ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try { _effects.Dispose(); }
        finally { _gate.Release(); }
    }
}
