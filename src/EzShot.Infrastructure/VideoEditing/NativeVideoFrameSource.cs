using EzShot.Core.VideoEditing;
using EzShot.NativeBridge;

namespace EzShot.Infrastructure.VideoEditing;

public delegate byte[] VideoEffectPixelRenderer(VideoEffect effect, int width, int height, double scaleX, double scaleY, double offsetX, double offsetY);

// 원본 디코더를 재사용하며 준비 프레임·효과 마스크·취소·반환의 수명을 한 곳에서 관리합니다.
public sealed class NativeVideoFrameSource : IDisposable
{
    private readonly NativeVideoCompositionPlan _plan;
    private readonly VideoEffectPixelRenderer _rasterizer;
    private readonly Func<long, CancellationToken, Task<IDisposable>> _reserve;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _lifetimeLock = new();
    private readonly CancellationTokenSource _lifetime = new();
    private NativeVideoComposition? _composition;
    private NativeVideoCompositionPlan.Effect[] _activeEffects = [];
    private IDisposable? _effectMemory;
    private byte[]? _prepared;
    private long _preparedFrame = -1;
    private bool _disposed;
    private Task _completion = Task.CompletedTask;
    public int FrameBytes { get; }
    public Task Completion { get { lock (_lifetimeLock) return _completion; } }

    // 불변 프로젝트와 콜백만 보관하고 운영체제 디코더·래스터 준비는 첫 요청까지 미룹니다.
    public NativeVideoFrameSource(VideoTimelineProject project, IReadOnlyDictionary<Guid, string> paths, int width, int height,
        VideoEffectPixelRenderer rasterizer, Func<long, CancellationToken, Task<IDisposable>> reserve)
        : this(CreatePlan(project, paths, width, height), rasterizer, reserve) { }

    // 검증된 동일 합성 계획을 내보내기에서도 재사용해 시간·레이어 계산을 중복하지 않습니다.
    internal NativeVideoFrameSource(NativeVideoCompositionPlan plan, VideoEffectPixelRenderer rasterizer,
        Func<long, CancellationToken, Task<IDisposable>> reserve)
    {
        ArgumentNullException.ThrowIfNull(plan); ArgumentNullException.ThrowIfNull(rasterizer); ArgumentNullException.ThrowIfNull(reserve);
        FrameBytes = checked((int)((long)plan.Settings.Width * plan.Settings.Height * 4));
        _plan = plan; _rasterizer = rasterizer; _reserve = reserve;
    }

    // 공개 생성자의 크기·입력 검증을 유지한 채 불변 합성 계획을 준비합니다.
    private static NativeVideoCompositionPlan CreatePlan(VideoTimelineProject project, IReadOnlyDictionary<Guid, string> paths, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(project); ArgumentNullException.ThrowIfNull(paths);
        if (width <= 0 || height <= 0 || (long)width * height > VideoPreviewQuality.MaximumFrameBytes / 4)
            throw new ArgumentException("미리보기 프레임 크기가 허용 범위를 벗어납니다.");
        return new(VideoPreviewCanonicalizer.Normalize(project), paths, width, height);
    }

    // 준비된 픽셀 배열을 먼저 반환하고 필요할 때만 새 프레임 버퍼를 할당합니다.
    public async Task<byte[]> RenderFrameAsync(TimeSpan position, CancellationToken token) =>
        (await RenderCoreAsync(position, null, false, token).ConfigureAwait(false))!;

    // 캐시가 확보한 버퍼에 직접 렌더하여 출력 프레임의 중간 복사를 없앱니다.
    public async Task RenderIntoAsync(TimeSpan position, Memory<byte> destination, CancellationToken token) =>
        _ = await RenderCoreAsync(position, destination, false, token).ConfigureAwait(false);

    // 첫 프레임을 같은 잠금 안에서 보관하여 준비·다음 요청 사이의 순서 역전을 막습니다.
    public async Task PrepareFrameAsync(TimeSpan position, CancellationToken token) =>
        _ = await RenderCoreAsync(position, null, true, token).ConfigureAwait(false);

    // 수명 토큰과 요청 토큰을 함께 전달하고 픽셀·마스크 접근을 직렬화합니다.
    private async Task<byte[]?> RenderCoreAsync(TimeSpan position, Memory<byte>? destination, bool prepare, CancellationToken token)
    {
        if (destination is { } buffer && buffer.Length != FrameBytes) throw new ArgumentException("프레임 버퍼 크기가 일치하지 않습니다.", nameof(destination));
        CancellationTokenSource linked;
        lock (_lifetimeLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        }
        using (linked)
        {
            token = linked.Token;
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                long frame = Math.Clamp(_plan.Frame(position), 0, _plan.TotalFrames - 1);
                if (_prepared is { } ready && _preparedFrame == frame)
                {
                    if (!prepare) { _prepared = null; _preparedFrame = -1; }
                    if (destination is { } supplied) ready.AsMemory().CopyTo(supplied);
                    return ready;
                }
                _prepared = null; _preparedFrame = -1;
                _composition ??= await Task.Run(() => NativeVideoComposition.Create(_plan.Settings, _plan.Paths, _plan.Videos), token).ConfigureAwait(false);
                await UpdateEffectsAsync(frame, token).ConfigureAwait(false);
                byte[]? pixels = null;
                var target = destination ?? (pixels = new byte[FrameBytes]).AsMemory();
                await _composition.RenderFrameAsync(frame, target, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (prepare) { _prepared = pixels; _preparedFrame = frame; }
                return pixels;
            }
            finally { _gate.Release(); }
        }
    }

    // 현재 표시되는 효과만 준비하고 효과 경계가 바뀌지 않으면 기존 마스크·작업 공간을 재사용합니다.
    private async Task UpdateEffectsAsync(long frame, CancellationToken token)
    {
        var active = _plan.Effects.Where(e => e.Settings.StartFrame <= frame && frame < e.Settings.EndFrame).ToArray();
        if (_activeEffects.SequenceEqual(active)) return;
        await Task.Run(() => _composition!.SetEffects([]), token).ConfigureAwait(false);
        _activeEffects = []; _effectMemory?.Dispose(); _effectMemory = null;
        if (active.Length == 0) return;
        var (persistent, transient) = EffectBytes(active);
        IDisposable? memory = await _reserve(persistent, token).ConfigureAwait(false);
        try
        {
            using var scratch = await _reserve(transient, token).ConfigureAwait(false);
            await Task.Run(() =>
            {
                var masks = new List<NativeCompositionEffect>(active.Length);
                foreach (var effect in active)
                {
                    token.ThrowIfCancellationRequested();
                    var s = effect.Settings;
                    byte[] pixels = _rasterizer(effect.Source, (int)s.Width, (int)s.Height, effect.ScaleX, effect.ScaleY, effect.OffsetX, effect.OffsetY);
                    masks.Add(new(s, pixels));
                }
                token.ThrowIfCancellationRequested();
                _composition!.SetEffects(masks);
            }, token).ConfigureAwait(false);
            _activeEffects = active; _effectMemory = memory; memory = null;
        }
        finally { memory?.Dispose(); }
    }

    // 네이티브 마스크·공유 필터 작업 공간과 일시 래스터 복사본을 서로 구분해 예약합니다.
    private (long Persistent, long Transient) EffectBytes(NativeVideoCompositionPlan.Effect[] active)
    {
        long masks = 0, largest = 0, work = 0, mask = 0, plane = 0;
        foreach (var effect in active)
        {
            var s = effect.Settings;
            long bytes = checked((long)s.Stride * s.Height);
            masks = checked(masks + bytes); largest = Math.Max(largest, bytes);
            if (s.Kind == NativeCompositionEffectKind.Bitmap) continue;
            int px = s.Kind == NativeCompositionEffectKind.Blur ? (int)Math.Min(_plan.Settings.Width, Math.Ceiling(s.SigmaX * 3)) : 0;
            int py = s.Kind == NativeCompositionEffectKind.Blur ? (int)Math.Min(_plan.Settings.Height, Math.Ceiling(s.SigmaY * 3)) : 0;
            long width = Math.Min(_plan.Settings.Width, s.X + s.Width + px) - Math.Max(0, (long)s.X - px);
            long height = Math.Min(_plan.Settings.Height, s.Y + s.Height + py) - Math.Max(0, (long)s.Y - py);
            long area = checked(width * height * 4);
            work = Math.Max(work, area); mask = Math.Max(mask, bytes);
            if (s.Kind == NativeCompositionEffectKind.Blur) plane = Math.Max(plane, area);
        }
        if (masks > 256L * 1024 * 1024 || work + mask + plane > 512L * 1024 * 1024)
            throw new InvalidOperationException("현재 프레임의 효과 메모리가 허용 범위를 벗어납니다.");
        return (checked(masks + work + mask + plane), checked(masks + largest));
    }

    // 진행 중인 요청을 취소하고 UI 스레드 밖에서 디코더 종료·메모리 반환을 완료합니다.
    public void Dispose()
    {
        lock (_lifetimeLock)
        {
            if (_disposed) return;
            _disposed = true; _lifetime.Cancel();
            _completion = Task.Run(ReleaseAsync);
        }
    }

    // 네이티브 호출이 실제 반환한 뒤에만 핸들·예약·준비 프레임을 해제합니다.
    private async Task ReleaseAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _composition?.Dispose(); _composition = null;
            _effectMemory?.Dispose(); _effectMemory = null;
            _activeEffects = []; _prepared = null; _preparedFrame = -1;
            _lifetime.Dispose();
        }
        finally { _gate.Release(); }
    }
}
