using System.Globalization;
using EzShot.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private static readonly SemaphoreSlim MemorySettingsGate = new(1, 1);
    private static long _latestMemoryRequest;
    private bool _persistMemoryBudget, _updatingMemoryBudget, _editingMemoryBudget, _memoryBudgetDisposed;
    private bool _memoryPointerDown, _memoryPointerChanged;
    private int? _pendingMemoryPercent;
    private long _memoryRequest;

    // 공유 예산을 복원하고 검사 창에서는 사용자 설정 파일을 변경하지 않습니다.
    private void InitializeMemoryBudget(bool persist)
    {
        _persistMemoryBudget = persist;
        _previewMemoryController.InitializePercent(persist ? AppServices.CurrentSettings.VideoPreviewRamPercent : 20);
        _previewMemoryController.Changed += MemoryBudget_Changed;
        NumberBoxDragBehavior.Attach(MemoryBudgetInput);
        MemoryBudgetInput.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(MemoryBudget_PointerPressed), true);
        MemoryBudgetInput.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(MemoryBudget_PointerReleased), true);
        MemoryBudgetInput.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(MemoryBudget_PointerCanceled), true);
        RefreshMemoryBudgetUi();
    }

    // 백그라운드 예산 알림은 창의 UI 스레드에서만 반영합니다.
    private void MemoryBudget_Changed(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_memoryBudgetDisposed) RefreshMemoryBudgetUi();
    });

    // 직접 입력 중인 텍스트를 보존하면서 공유 상한과 축소 상태를 표시합니다.
    private void RefreshMemoryBudgetUi()
    {
        var state = _previewMemoryController.State;
        _updatingMemoryBudget = true;
        try
        {
            if (!_editingMemoryBudget)
            {
                MemoryBudgetInput.Value = state.Percent;
                MemoryBudgetInput.Text = state.Percent.ToString(CultureInfo.InvariantCulture);
            }
            MemoryBudgetInput.IsEnabled = state.Available;
            MemoryBudgetLimitText.Text = !state.Available ? "메모리 정보를 확인할 수 없습니다"
                : $"상한 {state.LimitBytes / (1024d * 1024 * 1024):0.0} GiB" + (state.IsReducing ? " · 줄이는 중" : state.UnderPressure ? " · 여유 메모리 부족" : "");
        }
        finally { _updatingMemoryBudget = false; }
    }

    // 편집 중에는 다른 창의 공유 상태 알림이 입력 문자열을 덮어쓰지 않습니다.
    private void MemoryBudgetInput_GotFocus(object sender, RoutedEventArgs args) => _editingMemoryBudget = true;

    // 포커스를 떠날 때 직접 입력한 비율만 한 번 확정합니다.
    private async void MemoryBudgetInput_LostFocus(object sender, RoutedEventArgs args)
    {
        if (_memoryPointerDown) return;
        await ApplyMemoryBudgetAsync();
    }

    // 드래그 중 값 변경은 표시만 하고 실제 예산 적용은 놓을 때까지 미룹니다.
    private void MemoryBudgetInput_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (!_updatingMemoryBudget && _memoryPointerDown) _memoryPointerChanged = true;
    }

    // Enter는 확정하고 Esc는 입력만 취소하여 창 닫기로 전달하지 않습니다.
    private async void MemoryBudgetInput_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape) { args.Handled = true; CancelMemoryBudgetInput(); }
        else if (args.Key == VirtualKey.Enter) { args.Handled = true; await ApplyMemoryBudgetAsync(); }
    }

    // 숫자 드래그의 시작과 최종 변경 여부를 추적합니다.
    private void MemoryBudget_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!args.GetCurrentPoint(MemoryBudgetInput).Properties.IsLeftButtonPressed) return;
        _memoryPointerDown = true;
        _memoryPointerChanged = false;
    }

    // 숫자 드래그가 끝날 때 최종 비율만 적용합니다.
    private async void MemoryBudget_PointerReleased(object sender, PointerRoutedEventArgs args)
    {
        var changed = _memoryPointerDown && _memoryPointerChanged;
        _memoryPointerDown = _memoryPointerChanged = false;
        if (changed) await ApplyMemoryBudgetAsync();
    }

    // 포인터가 취소되면 미확정 입력을 현재 공유 값으로 복원합니다.
    private void MemoryBudget_PointerCanceled(object sender, PointerRoutedEventArgs args) => CancelMemoryBudgetInput();

    // 입력 취소는 캐시나 편집 이력에 영향을 주지 않습니다.
    private void CancelMemoryBudgetInput()
    {
        _editingMemoryBudget = _memoryPointerDown = _memoryPointerChanged = false;
        MemoryBudgetErrorText.Visibility = Visibility.Collapsed;
        RefreshMemoryBudgetUi();
    }

    // 잘못된 입력이나 저장 실패를 해당 입력 바로 아래에 안내합니다.
    private void ShowMemoryBudgetError(string message)
    {
        MemoryBudgetErrorText.Text = message;
        MemoryBudgetErrorText.Visibility = Visibility.Visible;
    }

    // 정수 비율만 적용하고 최신 요청의 저장 실패에 한해 이전 정상 설정으로 복구합니다.
    private async Task ApplyMemoryBudgetAsync()
    {
        if (_updatingMemoryBudget || _memoryBudgetDisposed) return;
        var focused = FocusManager.GetFocusedElement(EditorRoot.XamlRoot) as DependencyObject;
        var text = focused is TextBox input && IsInside(focused, MemoryBudgetInput) ? input.Text : MemoryBudgetInput.Text;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var percent) || percent is < 1 or > 100)
        {
            ShowMemoryBudgetError("1부터 100까지의 정수를 입력하세요.");
            return;
        }
        _editingMemoryBudget = false;
        MemoryBudgetErrorText.Visibility = Visibility.Collapsed;
        if (_pendingMemoryPercent == percent) return;
        if (_pendingMemoryPercent is null && percent == _previewMemoryController.State.Percent) { RefreshMemoryBudgetUi(); return; }
        var request = Interlocked.Increment(ref _latestMemoryRequest);
        _memoryRequest = request;
        var previous = _persistMemoryBudget ? AppServices.CurrentSettings.VideoPreviewRamPercent : _previewMemoryController.State.Percent;
        _pendingMemoryPercent = percent;
        try
        {
            await _previewMemoryController.SetPercentAsync(percent, _lifetime.Token);
            if (_memoryBudgetDisposed || request != Volatile.Read(ref _latestMemoryRequest)) return;
            if (_persistMemoryBudget)
            {
                await MemorySettingsGate.WaitAsync(_lifetime.Token);
                try
                {
                    if (_memoryBudgetDisposed || request != Volatile.Read(ref _latestMemoryRequest)) return;
                    await AppServices.SaveSettingsAsync(AppServices.CurrentSettings with { VideoPreviewRamPercent = percent });
                }
                finally { MemorySettingsGate.Release(); }
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (_memoryBudgetDisposed || request != Volatile.Read(ref _latestMemoryRequest)) return;
            try { await _previewMemoryController.SetPercentAsync(previous, _lifetime.Token); }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
            catch (Exception rollbackError)
            {
                if (!_memoryBudgetDisposed && request == Volatile.Read(ref _latestMemoryRequest))
                    ShowMemoryBudgetError($"설정을 복구하지 못했습니다: {rollbackError.Message}");
                return;
            }
            if (!_memoryBudgetDisposed && request == Volatile.Read(ref _latestMemoryRequest))
                ShowMemoryBudgetError($"설정을 적용하지 못했습니다: {error.Message}");
        }
        finally
        {
            if (_memoryRequest == request) _pendingMemoryPercent = null;
            if (!_memoryBudgetDisposed && request == Volatile.Read(ref _latestMemoryRequest)) RefreshMemoryBudgetUi();
        }
    }

    // 창 종료 시 공유 알림 구독을 해제하고 늦게 도착한 UI 갱신을 막습니다.
    private void DisposeMemoryBudgetUi()
    {
        _memoryBudgetDisposed = true;
        _previewMemoryController.Changed -= MemoryBudget_Changed;
    }
}
