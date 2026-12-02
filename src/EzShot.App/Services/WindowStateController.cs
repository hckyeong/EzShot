using System.Runtime.InteropServices;
using EzShot.Core.Windowing;
using EzShot.Infrastructure.Settings;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace EzShot.App.Services;

public sealed class WindowStateController
{
    private static readonly HashSet<WindowStateController> Active = new();
    private readonly Window _window;
    private readonly string _key;
    private readonly WindowStateStore _store;
    private readonly DispatcherQueueTimer _timer;
    private WindowState? _pending;
    private bool _closed;
    public bool Restored { get; }

    // 최초 표시 전에 일반 크기와 최대화 상태를 복원하고 이후 실제 변경만 관측한다.
    public WindowStateController(Window window, string key, WindowStateStore? store = null)
    {
        _window = window; _key = key; _store = store ?? AppServices.WindowStates;
        _timer = window.DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(250); _timer.IsRepeating = false;
        _timer.Tick += Timer_Tick;
        if (_store.Get(key) is { IsValid: true } state)
        {
            var work = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            var size = state.ToPixels(GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(window)), new(work.Width, work.Height));
            var position = window.AppWindow.Position;
            window.AppWindow.MoveAndResize(new RectInt32(Math.Clamp(position.X, work.X, work.X + work.Width - size.Width),
                Math.Clamp(position.Y, work.Y, work.Y + work.Height - size.Height), size.Width, size.Height));
            if (state.Maximized && window.AppWindow.Presenter is OverlappedPresenter presenter) presenter.Maximize();
            Restored = true;
        }
        window.AppWindow.Changed += Window_Changed;
        window.AppWindow.Closing += Window_Closing;
        window.Closed += Window_Closed;
        Active.Add(this);
    }

    // 최소화와 숨김은 건너뛰고 일반 복원 크기를 DPI 독립 단위로 수집한다.
    private void Capture()
    {
        if (_closed || _window.AppWindow.Presenter is not OverlappedPresenter presenter || presenter.State == OverlappedPresenterState.Minimized) return;
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(_window);
        var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(handle, ref placement)) return;
        var dpi = GetDpiForWindow(handle);
        if (dpi == 0) return;
        _pending = new((placement.Normal.Right - placement.Normal.Left) * 96d / dpi,
            (placement.Normal.Bottom - placement.Normal.Top) * 96d / dpi, dpi, presenter.State == OverlappedPresenterState.Maximized);
    }

    // 연속 크기 변경은 마지막 값으로 병합한다.
    private void Window_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidSizeChange && !args.DidPresenterChange) return;
        Capture(); _timer.Stop(); _timer.Start();
    }
    // 예약한 창 상태를 비동기로 저장한다.
    private async void Timer_Tick(DispatcherQueueTimer sender, object args) => await FlushAsync();
    // 트레이 숨김을 포함한 닫기 요청에서 마지막 상태 저장을 시작한다.
    private async void Window_Closing(AppWindow sender, AppWindowClosingEventArgs args) { Capture(); await FlushAsync(); }
    // 창 수명이 끝나면 연결을 해제하고 남은 저장을 완료한다.
    private async void Window_Closed(object sender, WindowEventArgs args)
    {
        _closed = true; _timer.Stop(); _timer.Tick -= Timer_Tick;
        Active.Remove(this);
        _window.AppWindow.Changed -= Window_Changed; _window.AppWindow.Closing -= Window_Closing; _window.Closed -= Window_Closed;
        await FlushAsync();
    }
    // UI를 막지 않고 마지막 스냅샷을 저장하며 실패 시 정상 값을 유지한다.
    public async Task FlushAsync()
    {
        _timer.Stop();
        if (_pending is not { } state) return;
        _pending = null;
        try { await _store.UpdateAsync(_key, state); }
        catch (Exception error) { AppServices.ReportSettingsError(error); }
    }

    // 정상 앱 종료 전에 열린 모든 창의 마지막 변경을 완료한다.
    public static async Task FlushAllAsync()
    {
        var controllers = Active.ToArray();
        foreach (var controller in controllers) controller.Capture();
        await Task.WhenAll(controllers.Select(controller => controller.FlushAsync()));
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Placement { public int Length, Flags, Show; public Point Min, Max; public Rect Normal; }
    // Windows가 보관한 일반 창 크기를 읽는다.
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowPlacement(nint window, ref Placement placement);
    // 현재 창 모니터의 DPI를 조회한다.
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
}
