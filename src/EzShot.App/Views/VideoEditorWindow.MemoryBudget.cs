using System.Globalization;
using EzShot.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    private static readonly SemaphoreSlim MemorySettingsGate = new(1, 1);
    private static long _latestMemoryRequest;
    private bool _persistMemoryBudget, _updatingMemoryBudget, _editingMemoryBudget, _memoryBudgetDisposed;
    private bool _memoryPointerDown, _memoryPointerChanged, _memoryBudgetHasFocus;
    private Task _memoryApplyTask = Task.CompletedTask;
    private int? _pendingMemoryPercent;
    private long _memoryRequest;
    private readonly NumberBox MemoryBudgetInput = new() { Value = 20, Width = 96, SmallChange = 1,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden, ValidationMode = NumberBoxValidationMode.Disabled };
    private readonly TextBlock MemoryBudgetLimitText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock MemoryBudgetErrorText = new() { FontSize = 12, Visibility = Visibility.Collapsed,
        TextWrapping = TextWrapping.Wrap, MaxWidth = 350, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 153, 153)) };
    private StackPanel _memorySettingsPanel = null!;

    // 공유 예산을 복원하고 검사 창에서는 사용자 설정 파일을 변경하지 않습니다.
    private void InitializeMemoryBudget(bool persist)
    {
        _persistMemoryBudget = persist;
        _previewMemoryController.InitializePercent(persist ? AppServices.CurrentSettings.VideoPreviewRamPercent : 20);
        _previewMemoryController.Changed += MemoryBudget_Changed;
        MemoryBudgetInput.GotFocus += MemoryBudgetInput_GotFocus;
        MemoryBudgetInput.LostFocus += MemoryBudgetInput_LostFocus;
        MemoryBudgetInput.ValueChanged += MemoryBudgetInput_ValueChanged;
        MemoryBudgetInput.PreviewKeyDown += MemoryBudgetInput_PreviewKeyDown;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MemoryBudgetInput, "RAM 캐시 비율");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(new TextBlock { Text = "RAM 캐시 (%)", VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(MemoryBudgetInput);
        _memorySettingsPanel = new StackPanel { Spacing = 12, MaxWidth = 380 };
        _memorySettingsPanel.Children.Add(row);
        _memorySettingsPanel.Children.Add(MemoryBudgetLimitText);
        _memorySettingsPanel.Children.Add(MemoryBudgetErrorText);
        _memorySettingsPanel.Children.Add(new TextBlock { Text = "1~100% · Enter 또는 입력을 마치면 적용됩니다. 편집창을 닫으면 프레임 캐시를 해제합니다.", TextWrapping = TextWrapping.Wrap });
        NumberBoxDragBehavior.Attach(MemoryBudgetInput);
        MemoryBudgetInput.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(MemoryBudget_PointerPressed), true);
        MemoryBudgetInput.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(MemoryBudget_PointerReleased), true);
        MemoryBudgetInput.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(MemoryBudget_PointerCanceled), true);
        RefreshMemoryBudgetUi();
    }

    // 상단 설정에서 기존 RAM 입력과 공유 예산을 재사용하고 닫힌 대화상자의 부모 연결을 해제합니다.
    private async void MemoryBudgetSettings_Click(object sender, RoutedEventArgs args)
    {
        if (!_ready || _closed || _closing || _dialogOpen || _workspaceBusy) return;
        _dialogOpen = true;
        var dialog = new ContentDialog { XamlRoot = EditorRoot.XamlRoot, RequestedTheme = ElementTheme.Dark,
            Title = "미리보기 RAM 캐시", Content = _memorySettingsPanel, CloseButtonText = "확인" };
        dialog.Closing += MemoryBudgetDialog_Closing;
        try
        {
            RefreshMemoryBudgetUi();
            await dialog.ShowAsync();
        }
        catch (Exception error) { ShowOperationError(error); }
        finally
        {
            dialog.Closing -= MemoryBudgetDialog_Closing; dialog.Content = null;
            _memoryBudgetHasFocus = _editingMemoryBudget = false; _dialogOpen = false;
        }
    }

    // 설정 창을 닫기 전에 마지막 입력을 반영하고 오류가 있으면 창 안에서 바로 수정하게 합니다.
    private async void MemoryBudgetDialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        var deferral = args.GetDeferral();
        try { args.Cancel = !await CanCloseMemoryBudgetAsync(); }
        finally { deferral.Complete(); }
    }

    // 동일 값의 진행 중인 저장까지 끝난 뒤 오류 안내를 기준으로 닫기 허용 여부를 정한다.
    private async Task<bool> CanCloseMemoryBudgetAsync()
    {
        await ApplyMemoryBudgetAsync();
        return MemoryBudgetErrorText.Visibility != Visibility.Visible;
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
            if (!_editingMemoryBudget && !_memoryBudgetHasFocus && _pendingMemoryPercent is null)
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
    private void MemoryBudgetInput_GotFocus(object sender, RoutedEventArgs args) => _memoryBudgetHasFocus = _editingMemoryBudget = true;

    // 포커스를 떠날 때 직접 입력한 비율만 한 번 확정합니다.
    private async void MemoryBudgetInput_LostFocus(object sender, RoutedEventArgs args)
    {
        _memoryBudgetHasFocus = IsInside(FocusManager.GetFocusedElement(EditorRoot.XamlRoot) as DependencyObject, MemoryBudgetInput);
        if (_memoryBudgetHasFocus || _memoryPointerDown) return;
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
        SetMemoryBudgetInputValue(_previewMemoryController.State.Percent);
        RefreshMemoryBudgetUi();
    }

    // 포커스를 유지한 확정과 취소에서도 숫자와 표시 문자열만 명시적으로 동기화한다.
    private void SetMemoryBudgetInputValue(int percent)
    {
        var updating = _updatingMemoryBudget;
        _updatingMemoryBudget = true;
        try
        {
            MemoryBudgetInput.Value = percent;
            MemoryBudgetInput.Text = percent.ToString(CultureInfo.InvariantCulture);
        }
        finally { _updatingMemoryBudget = updating; }
    }

    // 잘못된 입력이나 저장 실패를 해당 입력 바로 아래에 안내합니다.
    private void ShowMemoryBudgetError(string message)
    {
        MemoryBudgetErrorText.Text = message;
        MemoryBudgetErrorText.Visibility = Visibility.Visible;
    }

    // 정수 입력을 검증하고 같은 비율의 진행 중인 적용 작업은 함께 기다린다.
    private Task ApplyMemoryBudgetAsync()
    {
        if (_updatingMemoryBudget || _memoryBudgetDisposed) return Task.CompletedTask;
        var focused = FocusManager.GetFocusedElement(EditorRoot.XamlRoot) as DependencyObject;
        var text = focused is TextBox input && IsInside(focused, MemoryBudgetInput) ? input.Text : MemoryBudgetInput.Text;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var percent) || percent is < 1 or > 100)
        {
            ShowMemoryBudgetError("1부터 100까지의 정수를 입력하세요.");
            return Task.CompletedTask;
        }
        _editingMemoryBudget = false;
        if (_pendingMemoryPercent == percent) return _memoryApplyTask;
        MemoryBudgetErrorText.Visibility = Visibility.Collapsed;
        SetMemoryBudgetInputValue(percent);
        if (_pendingMemoryPercent is null && percent == _previewMemoryController.State.Percent)
        { RefreshMemoryBudgetUi(); return Task.CompletedTask; }
        var request = Interlocked.Increment(ref _latestMemoryRequest);
        _memoryRequest = request;
        var previous = _persistMemoryBudget ? AppServices.CurrentSettings.VideoPreviewRamPercent : _previewMemoryController.State.Percent;
        _pendingMemoryPercent = percent;
        return _memoryApplyTask = ApplyMemoryBudgetRequestAsync(percent, previous, request);
    }

    // 공유 예산과 영구 설정을 적용하고 최신 요청의 실패만 이전 정상 비율로 복구한다.
    private async Task ApplyMemoryBudgetRequestAsync(int percent, int previous, long request)
    {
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

    // 창 종료 시 공유 알림과 숫자 드래그 구독을 해제하고 늦게 도착한 UI 갱신을 막습니다.
    private void DisposeMemoryBudgetUi()
    {
        _memoryBudgetDisposed = true;
        _memoryBudgetHasFocus = false;
        _previewMemoryController.Changed -= MemoryBudget_Changed;
        NumberBoxDragBehavior.Detach(MemoryBudgetInput);
    }
}
