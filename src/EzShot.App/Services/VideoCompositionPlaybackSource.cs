using System.Buffers.Binary;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace EzShot.App.Services;

public sealed class VideoCompositionPlaybackSource : IDisposable
{
    private const int AudioRate = 48_000, AudioBlockAlign = 4, AudioBlockFrames = 960;
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _videoGate = new(1, 1), _audioGate = new(1, 1);
    private readonly Func<TimeSpan, CancellationToken, Task<byte[]>> _renderFrame;
    private readonly Func<TimeSpan, CancellationToken, Task<VideoPreviewFrameLease>>? _renderLease;
    private readonly Dictionary<MediaStreamSample, IDisposable> _nativeSamples = [];
    private readonly TimeSpan _duration;
    private readonly int _frameBytes, _fpsNumerator, _fpsDenominator;
    private readonly VideoStreamDescriptor _video;
    private readonly AudioStreamDescriptor? _audio;
    private readonly FileStream? _wave;
    private readonly long _waveDataOffset, _waveDataLength;
    private CancellationTokenSource _generation = new();
    private long _version, _videoIndex, _audioIndex;
    private TimeSpan _startPosition;
    private bool _disposed, _failed;
    private int _activeRequests;
    private int _interactionPauses;
    private InteractionGeneration _interactionGeneration = new();
    private TaskCompletionSource? _interactionResumed;
    private TaskCompletionSource? _seekStarted;
    private long _seekFrame;
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public MediaStreamSource Source { get; }
    public Task Completion => _drained.Task;
    public event EventHandler<Exception>? Failed;

    // 연결 전 시작 인덱스를 정해 재생기 초기화가 불필요한 0초 프레임을 요구하지 않게 합니다.
    internal void SetInitialPosition(TimeSpan position)
    {
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_activeRequests != 0 || _version != 0) throw new InvalidOperationException("연결 전에만 시작 위치를 지정할 수 있습니다.");
            var ticks = Math.Clamp(position.Ticks, 0, _duration.Ticks);
            _videoIndex = (long)decimal.Round((decimal)ticks * _fpsNumerator /
                ((decimal)TimeSpan.TicksPerSecond * _fpsDenominator), 0, MidpointRounding.AwayFromZero);
            if (VideoTime(_videoIndex) > _duration) _videoIndex = Math.Max(0, _videoIndex - 1);
            _startPosition = VideoTime(_videoIndex);
            _audioIndex = (long)decimal.Floor((decimal)_startPosition.Ticks * AudioRate / TimeSpan.TicksPerSecond);
        }
    }

    // 정지 재생기의 최종 탐색을 등록하고 샘플 공급 재개 후 새 세대 또는 탐색 완료를 확인합니다.
    internal async Task SeekWhilePausedAsync(TimeSpan position, Action requestSeek, Task nativeSeekCompleted, CancellationToken token)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_interactionPauses == 0) throw new InvalidOperationException("탐색 전환에는 공급 보류가 필요합니다.");
            _seekStarted?.TrySetCanceled();
            _seekStarted = completion;
            _seekFrame = (long)decimal.Round((decimal)Math.Clamp(position.Ticks, 0, _duration.Ticks) * _fpsNumerator /
                ((decimal)TimeSpan.TicksPerSecond * _fpsDenominator), 0, MidpointRounding.AwayFromZero);
        }
        try
        {
            token.ThrowIfCancellationRequested();
            requestSeek();
            var completed = await Task.WhenAny(completion.Task, nativeSeekCompleted).WaitAsync(token).ConfigureAwait(false);
            await completed.ConfigureAwait(false);
        }
        finally
        {
            lock (_stateLock)
                if (ReferenceEquals(_seekStarted, completion)) _seekStarted = null;
        }
    }

    // 조작 중 진행 중인 공급만 취소하고 요청 지연 객체는 재개 때까지 유지합니다.
    public IDisposable AcquireInteractionPause()
    {
        InteractionGeneration? generation = null;
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_interactionPauses++ == 0)
            {
                _interactionResumed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                generation = _interactionGeneration;
                generation.References++;
            }
        }
        if (generation is not null)
        {
            try { generation.Cancellation.Cancel(); }
            finally { ReleaseInteractionGeneration(generation); }
        }
        return new InteractionPause(this);
    }

    // 보류 임대 확보 후 진행 중 영상과 오디오 공급이 자원을 반환했는지 기다립니다.
    public async Task WaitForInteractionPauseAsync(CancellationToken token = default)
    {
        await _videoGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await _audioGate.WaitAsync(token).ConfigureAwait(false);
            _audioGate.Release();
        }
        finally { _videoGate.Release(); }
    }

    // 마지막 조작 임대가 반환되면 같은 미디어 요청을 새 공급 세대로 재개합니다.
    private void ReleaseInteractionPause()
    {
        TaskCompletionSource? resumed = null;
        InteractionGeneration previous;
        lock (_stateLock)
        {
            if (_interactionPauses == 0 || --_interactionPauses != 0 || _disposed) return;
            previous = _interactionGeneration;
            _interactionGeneration = new();
            resumed = _interactionResumed;
            _interactionResumed = null;
        }
        ReleaseInteractionGeneration(previous);
        resumed?.TrySetResult();
    }

    // 공급 시도와 취소 호출 및 현재 소유권이 모두 끝난 세대만 해제합니다.
    private void ReleaseInteractionGeneration(InteractionGeneration generation)
    {
        bool release;
        lock (_stateLock) release = --generation.References == 0;
        if (release) generation.Cancellation.Dispose();
    }

    private sealed class InteractionGeneration
    {
        public readonly CancellationTokenSource Cancellation = new();
        public int References = 1;
    }

    private sealed class InteractionPause(VideoCompositionPlaybackSource owner) : IDisposable
    {
        private VideoCompositionPlaybackSource? _owner = owner;
        // 중복 반환으로 다른 조작의 보류가 풀리지 않도록 한 번만 반환합니다.
        public void Dispose() => Interlocked.Exchange(ref _owner, null)?.ReleaseInteractionPause();
    }

    // 캐시 프레임의 임대를 복사가 끝나는 즉시 반환하는 내부 재생 경로를 구성합니다.
    internal VideoCompositionPlaybackSource(TimeSpan duration, int width, int height, int fpsNumerator,
        int fpsDenominator, string? pcmWavePath, Func<TimeSpan, CancellationToken, Task<VideoPreviewFrameLease>> renderFrame)
        : this(duration, width, height, fpsNumerator, fpsDenominator, pcmWavePath,
            renderFrame is null ? throw new ArgumentNullException(nameof(renderFrame)) :
                (Func<TimeSpan, CancellationToken, Task<byte[]>>)RenderUnavailableAsync)
    {
        _renderLease = renderFrame;
    }

    // 임대 경로에서 배열 콜백이 잘못 호출되면 숨겨진 복사를 만들지 않고 오류로 알립니다.
    private static Task<byte[]> RenderUnavailableAsync(TimeSpan position, CancellationToken token) =>
        throw new InvalidOperationException("이 영상 공급자는 프레임 임대 경로를 사용합니다.");

    // 비압축 영상과 선택적인 PCM 오디오를 공통 시계로 공급하는 미디어 소스를 구성합니다.
    public VideoCompositionPlaybackSource(TimeSpan duration, int width, int height, int fpsNumerator,
        int fpsDenominator, string? pcmWavePath, Func<TimeSpan, CancellationToken, Task<byte[]>> renderFrame)
    {
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (fpsNumerator <= 0 || fpsDenominator <= 0 || (decimal)fpsNumerator > (decimal)TimeSpan.TicksPerSecond * fpsDenominator)
            throw new ArgumentOutOfRangeException(nameof(fpsNumerator));
        _renderFrame = renderFrame ?? throw new ArgumentNullException(nameof(renderFrame));
        _duration = duration;
        _frameBytes = checked(width * height * 4);
        _fpsNumerator = fpsNumerator;
        _fpsDenominator = fpsDenominator;
        var properties = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)width, (uint)height);
        properties.FrameRate.Numerator = (uint)fpsNumerator;
        properties.FrameRate.Denominator = (uint)fpsDenominator;
        properties.PixelAspectRatio.Numerator = properties.PixelAspectRatio.Denominator = 1;
        _video = new VideoStreamDescriptor(properties);
        try
        {
            if (pcmWavePath is not null)
            {
                _wave = new FileStream(pcmWavePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    4096, FileOptions.Asynchronous | FileOptions.RandomAccess);
                (_waveDataOffset, _waveDataLength) = ReadWaveLayout(_wave);
                _audio = new AudioStreamDescriptor(AudioEncodingProperties.CreatePcm(AudioRate, 2, 16));
            }
            Source = _audio is null ? new MediaStreamSource(_video) : new MediaStreamSource(_video, _audio);
            Source.CanSeek = true;
            Source.Duration = duration;
            var availableFrames = VideoPreviewMemoryBudget.Native.LimitBytes / _frameBytes;
            Source.BufferTime = TimeSpan.FromSeconds(Math.Min(.25, Math.Max(0, availableFrames - 5) * (double)fpsDenominator / fpsNumerator));
            Source.Starting += SourceStarting;
            Source.SampleRequested += SourceSampleRequested;
            Source.Closed += SourceClosed;
        }
        catch
        {
            _wave?.Dispose();
            _generation.Dispose();
            _interactionGeneration.Cancellation.Dispose();
            throw;
        }
    }

    // 탐색 요청마다 이전 세대의 처리를 취소하고 영상과 오디오 인덱스를 같은 시각으로 맞춥니다.
    private void SourceStarting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args)
    {
        CancellationTokenSource? previous = null;
        try
        {
            lock (_stateLock)
            {
                if (_disposed || _failed) return;
                if (args.Request.StartPosition is null)
                {
                    args.Request.SetActualStartPosition(VideoTime(_videoIndex));
                    return;
                }
                var requested = args.Request.StartPosition.Value;
                var ticks = Math.Clamp(requested.Ticks, 0, _duration.Ticks);
                _videoIndex = (long)decimal.Round((decimal)ticks * _fpsNumerator /
                    ((decimal)TimeSpan.TicksPerSecond * _fpsDenominator), 0, MidpointRounding.AwayFromZero);
                if (VideoTime(_videoIndex) > _duration) _videoIndex = Math.Max(0, _videoIndex - 1);
                _startPosition = VideoTime(_videoIndex);
                _audioIndex = (long)decimal.Floor((decimal)_startPosition.Ticks * AudioRate / TimeSpan.TicksPerSecond);
                previous = _generation;
                _generation = new CancellationTokenSource();
                _version++;
                args.Request.SetActualStartPosition(_startPosition);
                if (_videoIndex == _seekFrame) _seekStarted?.TrySetResult();
            }
        }
        catch (Exception error) { ReportFailure(error); }
        finally
        {
            previous?.Cancel();
            previous?.Dispose();
        }
    }

    // 요청의 지연 객체와 세대를 먼저 확보한 뒤 프레임 생성을 백그라운드 작업으로 넘깁니다.
    private void SourceSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        var deferral = args.Request.GetDeferral();
        long version;
        CancellationToken token;
        lock (_stateLock)
        {
            if (_disposed || _failed) { deferral.Complete(); return; }
            version = _version;
            token = _generation.Token;
            _activeRequests++;
        }
        _ = Task.Run(async () =>
        {
            using var progressCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            var progress = ReportProgressAsync(args.Request, version, progressCancellation.Token);
            try { await SupplySampleAsync(args.Request, version, token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (IsCurrent(version)) ReportFailure(error);
            }
            finally
            {
                progressCancellation.Cancel();
                await progress.ConfigureAwait(false);
                try { deferral.Complete(); }
                catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ObjectDisposedException)
                {
                    if (IsCurrent(version)) ReportFailure(error);
                }
                finally
                {
                    lock (_stateLock)
                    {
                        _activeRequests--;
                        CompleteDrainLocked();
                    }
                }
            }
        });
    }

    // 디코더 준비가 오래 걸려도 미디어 파이프라인에 요청 처리 중임을 주기적으로 알립니다.
    private async Task ReportProgressAsync(MediaStreamSourceSampleRequest request, long version, CancellationToken token)
    {
        try
        {
            while (true)
            {
                await Task.Delay(500, token).ConfigureAwait(false);
                if (!IsCurrent(version)) return;
                request.ReportSampleProgress(0);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (IsCurrent(version)) ReportFailure(error);
        }
    }

    // 조작 취소는 종료 샘플로 완료하지 않고 동일 요청을 비동기로 보류한 뒤 재시도합니다.
    private async Task SupplySampleAsync(MediaStreamSourceSampleRequest request, long version, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task? resumed;
            CancellationToken interactionToken;
            InteractionGeneration? generation = null;
            lock (_stateLock)
            {
                if (!IsCurrentLocked(version)) return;
                resumed = _interactionResumed?.Task;
                interactionToken = default;
                if (resumed is null)
                {
                    generation = _interactionGeneration;
                    generation.References++;
                    interactionToken = generation.Cancellation.Token;
                }
            }
            if (resumed is not null)
            {
                await resumed.WaitAsync(token).ConfigureAwait(false);
                continue;
            }
            try
            {
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token, interactionToken);
                await SupplySampleAttemptAsync(request, version, attempt.Token).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && interactionToken.IsCancellationRequested) { }
            catch (InteractionPausedException) { }
            finally { ReleaseInteractionGeneration(generation!); }
        }
    }

    private sealed class InteractionPausedException : Exception { }

    // 모든 관리·네이티브 복사본을 예약하고 중단 시 임대를 반환하여 같은 인덱스를 다시 공급합니다.
    private async Task SupplySampleAttemptAsync(MediaStreamSourceSampleRequest request, long version, CancellationToken token)
    {
        var video = request.StreamDescriptor is VideoStreamDescriptor;
        var gate = video ? _videoGate : _audioGate;
        await gate.WaitAsync(token).ConfigureAwait(false);
        IDisposable? nativeReservation = null;
        IDisposable? managedReservation = null;
        VideoPreviewFrameLease? frameLease = null;
        try
        {
            long index;
            lock (_stateLock)
            {
                if (!IsCurrentLocked(version)) return;
                if (_interactionPauses > 0) throw new InteractionPausedException();
                index = video ? _videoIndex : _audioIndex;
            }
            var timestamp = video ? VideoTime(index) : AudioTime(index);
            if (timestamp >= _duration) return;
            byte[] bytes;
            TimeSpan end;
            long nextIndex;
            if (video)
            {
                nativeReservation = await VideoPreviewMemoryBudget.Native.ReserveAsync(_frameBytes, token).ConfigureAwait(false);
                if (_renderLease is null)
                {
                    managedReservation = await VideoPreviewMemoryBudget.Managed.ReserveAsync(_frameBytes, token).ConfigureAwait(false);
                    bytes = await _renderFrame(timestamp, token).ConfigureAwait(false);
                }
                else
                {
                    frameLease = await _renderLease(timestamp, token).ConfigureAwait(false);
                    bytes = frameLease.Buffer;
                }
                if (bytes.Length != _frameBytes) throw new InvalidDataException("합성 영상 프레임의 바이트 수가 출력 크기와 다릅니다.");
                nextIndex = checked(index + 1);
                end = VideoTime(nextIndex);
            }
            else
            {
                if (_wave is null || _audio is null) throw new InvalidOperationException("요청한 오디오 스트림이 없습니다.");
                var totalFrames = (long)decimal.Ceiling((decimal)_duration.Ticks * AudioRate / TimeSpan.TicksPerSecond);
                var frames = (int)Math.Min(AudioBlockFrames, totalFrames - index);
                nativeReservation = await VideoPreviewMemoryBudget.NativeAudio.ReserveAsync(checked(frames * AudioBlockAlign), token).ConfigureAwait(false);
                managedReservation = await VideoPreviewMemoryBudget.Managed.ReserveAsync(checked(frames * AudioBlockAlign), token).ConfigureAwait(false);
                bytes = new byte[checked(frames * AudioBlockAlign)];
                var dataPosition = checked(index * AudioBlockAlign);
                var available = (int)Math.Min(bytes.Length, Math.Max(0, _waveDataLength - dataPosition));
                var read = 0;
                while (read < available)
                {
                    var amount = await RandomAccess.ReadAsync(_wave.SafeFileHandle, bytes.AsMemory(read, available - read),
                        checked(_waveDataOffset + dataPosition + read), token).ConfigureAwait(false);
                    if (amount == 0) throw new EndOfStreamException("PCM 오디오 파일이 재생 중 예상보다 일찍 끝났습니다.");
                    read += amount;
                }
                nextIndex = checked(index + frames);
                end = AudioTime(nextIndex);
            }
            token.ThrowIfCancellationRequested();
            using var writer = new DataWriter();
            writer.WriteBytes(bytes);
            frameLease?.Dispose(); frameLease = null;
            bytes = null!;
            managedReservation?.Dispose(); managedReservation = null;
            var sample = MediaStreamSample.CreateFromBuffer(writer.DetachBuffer(), timestamp);
            sample.Duration = (end > _duration ? _duration : end) - timestamp;
            sample.KeyFrame = true;
            lock (_stateLock)
            {
                if (!IsCurrentLocked(version)) return;
                if (_interactionPauses > 0) throw new InteractionPausedException();
                token.ThrowIfCancellationRequested();
                if (nativeReservation is not null)
                {
                    sample.Processed += SampleProcessed;
                    _nativeSamples.Add(sample, nativeReservation);
                    nativeReservation = null;
                }
                try { request.Sample = sample; }
                catch { ReleaseSampleLocked(sample); throw; }
                if (video) _videoIndex = nextIndex;
                else _audioIndex = nextIndex;
            }
        }
        finally { frameLease?.Dispose(); managedReservation?.Dispose(); nativeReservation?.Dispose(); gate.Release(); }
    }

    // 파이프라인이 처리 완료를 알린 샘플만 네이티브 예산을 반환합니다.
    private void SampleProcessed(MediaStreamSample sample, object args)
    {
        lock (_stateLock) ReleaseSampleLocked(sample);
    }

    // 샘플 소유권을 한 번만 제거하고 처리 완료 구독 및 예약량을 함께 반환합니다.
    private void ReleaseSampleLocked(MediaStreamSample sample)
    {
        if (!_nativeSamples.Remove(sample, out var reservation)) return;
        sample.Processed -= SampleProcessed;
        reservation.Dispose();
        CompleteDrainLocked();
    }

    // 진행 요청과 실제 미처리 샘플이 모두 사라진 뒤 재생 소스의 종료를 알립니다.
    private void CompleteDrainLocked()
    {
        if (_disposed && _activeRequests == 0 && _nativeSamples.Count == 0) _drained.TrySetResult();
    }

    // 정수 프레임 인덱스에서 직접 시간을 계산하여 장시간 재생의 누적 오차를 피합니다.
    private TimeSpan VideoTime(long index) => TimeSpan.FromTicks(checked((long)decimal.Floor(
        (decimal)index * TimeSpan.TicksPerSecond * _fpsDenominator / _fpsNumerator)));

    // PCM 샘플 인덱스를 동일한 100나노초 시간축으로 변환합니다.
    private static TimeSpan AudioTime(long index) => TimeSpan.FromTicks(checked((long)decimal.Floor(
        (decimal)index * TimeSpan.TicksPerSecond / AudioRate)));

    // 비동기 완료 시 현재 탐색 세대인지 잠금 아래에서 확인합니다.
    private bool IsCurrent(long version)
    {
        lock (_stateLock) return IsCurrentLocked(version);
    }

    // 이미 잠근 상태에서 종료·실패·탐색 여부를 함께 검사합니다.
    private bool IsCurrentLocked(long version) => !_disposed && !_failed && version == _version;

    // 첫 오류를 미디어 파이프라인과 편집기에 한 번만 전달합니다.
    private void ReportFailure(Exception error)
    {
        EventHandler<Exception>? handler;
        CancellationTokenSource generation;
        lock (_stateLock)
        {
            if (_disposed || _failed) return;
            _failed = true;
            _seekStarted?.TrySetException(error);
            generation = _generation;
            handler = Failed;
        }
        try { generation.Cancel(); }
        catch (ObjectDisposedException) { }
        try { Source.NotifyError(MediaStreamSourceErrorStatus.Other); }
        catch (Exception failure) when (failure is System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
        handler?.Invoke(this, error);
    }

    // 네이티브 파이프라인이 닫히면 대기 요청과 파일 핸들을 함께 해제합니다.
    private void SourceClosed(MediaStreamSource sender, MediaStreamSourceClosedEventArgs args)
    {
        Dispose();
        lock (_stateLock)
        {
            foreach (var sample in _nativeSamples.Keys.ToArray()) ReleaseSampleLocked(sample);
            CompleteDrainLocked();
        }
        Source.Closed -= SourceClosed;
    }

    // 재생 종료 시 이벤트 연결과 세대 토큰을 해제하며 진행 중 읽기는 취소합니다.
    public void Dispose()
    {
        CancellationTokenSource generation;
        InteractionGeneration interaction;
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            _seekStarted?.TrySetCanceled(); _seekStarted = null;
            _version++;
            generation = _generation;
            interaction = _interactionGeneration;
        }
        Source.Starting -= SourceStarting;
        Source.SampleRequested -= SourceSampleRequested;
        generation.Cancel();
        _wave?.Dispose();
        generation.Dispose();
        ReleaseInteractionGeneration(interaction);
        Failed = null;
        lock (_stateLock)
            CompleteDrainLocked();
        // 실행 중 작업이 잠금 객체를 반환할 수 있도록 세마포어는 관리 메모리와 함께 회수합니다.
    }

    // RIFF 청크 경계를 검증하고 지원하는 PCM 데이터 구간만 보관합니다.
    private static (long Offset, long Length) ReadWaveLayout(FileStream stream)
    {
        Span<byte> header = stackalloc byte[12];
        stream.ReadExactly(header);
        if (!header[..4].SequenceEqual("RIFF"u8) || !header[8..].SequenceEqual("WAVE"u8))
            throw new InvalidDataException("오디오 캐시가 RIFF WAV 형식이 아닙니다.");
        var riffEnd = 8L + BinaryPrimitives.ReadUInt32LittleEndian(header[4..8]);
        if (riffEnd > stream.Length || riffEnd < 12) throw new InvalidDataException("WAV 파일의 RIFF 길이가 유효하지 않습니다.");
        var validFormat = false;
        long dataOffset = -1, dataLength = 0;
        Span<byte> chunk = stackalloc byte[8];
        Span<byte> format = stackalloc byte[40];
        while (stream.Position + 8 <= riffEnd)
        {
            stream.ReadExactly(chunk);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            var start = stream.Position;
            var next = checked(start + size + (size & 1));
            if (next > riffEnd) throw new InvalidDataException("WAV 청크가 파일 범위를 벗어났습니다.");
            if (chunk[..4].SequenceEqual("fmt "u8))
            {
                if (validFormat || size < 16) throw new InvalidDataException("WAV 형식 청크가 유효하지 않습니다.");
                var count = (int)Math.Min(size, 40);
                stream.ReadExactly(format[..count]);
                var tag = BinaryPrimitives.ReadUInt16LittleEndian(format);
                var pcm = tag == 1 || (tag == 0xfffe && size >= 40 &&
                    BinaryPrimitives.ReadUInt16LittleEndian(format[16..]) >= 22 &&
                    BinaryPrimitives.ReadUInt16LittleEndian(format[18..]) == 16 &&
                    new Guid(format[24..40]) == new Guid("00000001-0000-0010-8000-00aa00389b71"));
                if (!pcm || BinaryPrimitives.ReadUInt16LittleEndian(format[2..]) != 2 ||
                    BinaryPrimitives.ReadUInt32LittleEndian(format[4..]) != AudioRate ||
                    BinaryPrimitives.ReadUInt32LittleEndian(format[8..]) != AudioRate * AudioBlockAlign ||
                    BinaryPrimitives.ReadUInt16LittleEndian(format[12..]) != AudioBlockAlign ||
                    BinaryPrimitives.ReadUInt16LittleEndian(format[14..]) != 16)
                    throw new InvalidDataException("오디오 캐시는 48kHz 스테레오 16비트 PCM이어야 합니다.");
                validFormat = true;
            }
            else if (chunk[..4].SequenceEqual("data"u8))
            {
                if (dataOffset >= 0 || size % AudioBlockAlign != 0) throw new InvalidDataException("WAV 데이터 청크가 유효하지 않습니다.");
                dataOffset = start;
                dataLength = size;
            }
            stream.Position = next;
        }
        if (!validFormat || dataOffset < 0 || stream.Position != riffEnd)
            throw new InvalidDataException("WAV의 형식 또는 데이터 청크가 없습니다.");
        return (dataOffset, dataLength);
    }
}
