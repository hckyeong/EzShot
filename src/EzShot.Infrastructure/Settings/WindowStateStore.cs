using EzShot.Core.Windowing;

namespace EzShot.Infrastructure.Settings;

public sealed class WindowStateStore
{
    private readonly AtomicJsonStore<WindowStateSettings> _store;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WindowStateSettings _state = new();

    // 창 상태 전용 JSON 저장기를 구성한다.
    public WindowStateStore(string path) => _store = new(path, value => value with
    { Windows = (value.Windows ?? new()).Where(pair => pair.Value is { IsValid: true }).ToDictionary(pair => pair.Key, pair => pair.Value) });

    // 첫 창 생성 전에 마지막 정상 상태를 읽는다.
    public async Task LoadAsync() => _state = await _store.LoadAsync();

    // 이미 읽은 상태만 조회하여 창 표시에서 파일 읽기를 반복하지 않는다.
    public WindowState? Get(string key) => _state.Windows.GetValueOrDefault(key);

    // 여러 창의 변경분을 최신 사전에 병합하고 저장 성공 후에만 확정한다.
    public async Task UpdateAsync(string key, WindowState value)
    {
        if (!value.IsValid) return;
        await _gate.WaitAsync();
        try
        {
            if (Get(key) == value) return;
            var windows = new Dictionary<string, WindowState>(_state.Windows) { [key] = value };
            var next = _state with { Windows = windows };
            await _store.SaveAsync(next);
            _state = next;
        }
        finally { _gate.Release(); }
    }
}
