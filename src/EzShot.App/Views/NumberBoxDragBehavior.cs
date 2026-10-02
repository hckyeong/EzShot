using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace EzShot.App.Views;

// 기존 NumberBox의 직접 입력·자동화를 유지하며 증감 버튼 없이 마우스 드래그를 제공합니다.
internal sealed class NumberBoxDragBehavior
{
    private static readonly ConditionalWeakTable<NumberBox, NumberBoxDragBehavior> Behaviors = new();
    private readonly NumberBox _input;
    private readonly NumberBoxDragState _state = new();
    private Pointer? _pointer;
    private TextBox? _textBox;
    private UIElement? _coordinateRoot;
    private Point _pressed;
    private bool _capturing;

    // 모든 숫자 입력의 증감 버튼을 숨기고 드래그 이벤트는 한 번만 등록합니다.
    internal static void Attach(NumberBox input)
    {
        input.SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden;
        Behaviors.GetValue(input, static control => new NumberBoxDragBehavior(control));
    }

    // 동적으로 만든 속성 입력을 제거할 때 캡처와 모든 이벤트 참조를 해제합니다.
    internal static void Detach(NumberBox input)
    {
        if (!Behaviors.TryGetValue(input, out var behavior)) return;
        behavior.Stop();
        input.RemoveHandler(UIElement.PointerPressedEvent, new PointerEventHandler(behavior.OnPressed));
        input.RemoveHandler(UIElement.PointerMovedEvent, new PointerEventHandler(behavior.OnMoved));
        input.RemoveHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(behavior.OnReleased));
        input.RemoveHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(behavior.OnCanceled));
        input.RemoveHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(behavior.OnCaptureLost));
        input.PreviewKeyDown -= behavior.OnPreviewKeyDown;
        input.Unloaded -= behavior.OnUnloaded;
        input.IsEnabledChanged -= behavior.OnEnabledChanged;
        Behaviors.Remove(input);
    }

    // 입력칸 수명 안에서만 포인터·취소·비활성화 이벤트를 연결합니다.
    private NumberBoxDragBehavior(NumberBox input)
    {
        _input = input;
        input.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPressed), true);
        input.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnMoved), true);
        input.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnReleased), true);
        input.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnCanceled), true);
        input.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnCaptureLost), true);
        input.PreviewKeyDown += OnPreviewKeyDown;
        input.Unloaded += OnUnloaded;
        input.IsEnabledChanged += OnEnabledChanged;
        ToolTipService.SetToolTip(input, "드래그: 오른쪽·위로 증가, 왼쪽·아래로 감소\n클릭: 숫자 직접 입력 · Esc: 드래그 취소");
    }

    // 왼쪽 마우스 입력만 대기 상태로 보관하고 일반 클릭과 내부 버튼 동작은 그대로 전달합니다.
    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_input.IsEnabled || _pointer is not null || e.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
        var point = e.GetCurrentPoint(_input);
        if (!point.Properties.IsLeftButtonPressed || point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        TextBox? textBox = null;
        for (var source = e.OriginalSource as DependencyObject; source is not null && !ReferenceEquals(source, _input); source = VisualTreeHelper.GetParent(source))
        {
            if (source is ButtonBase) return;
            if (source is TextBox text) textBox = text;
        }
        _coordinateRoot = _input.XamlRoot.Content;
        _pressed = e.GetCurrentPoint(_coordinateRoot).Position;
        _pointer = e.Pointer;
        _textBox = textBox;
    }

    // 충분히 이동한 뒤에만 텍스트 선택에서 수치 조절로 전환하고 바깥 이동도 추적합니다.
    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_pointer?.PointerId != e.Pointer.PointerId) return;
        var point = e.GetCurrentPoint(_coordinateRoot);
        if (!point.Properties.IsLeftButtonPressed || !_input.IsEnabled) { Stop(); return; }
        if (!_state.IsDragging)
        {
            if (Math.Max(Math.Abs(point.Position.X - _pressed.X), Math.Abs(point.Position.Y - _pressed.Y)) < NumberBoxDragState.PixelsPerStep) return;
            if (!StartDrag()) { Stop(); return; }
        }
        if (_state.TryMove(point.Position.X, point.Position.Y, out var value))
        {
            _input.Value = value;
            e.Handled = true;
        }
    }

    // 미확정 텍스트는 NumberBox 자체 검증에 맡기고 텍스트 상자의 포인터 캡처를 넘겨받습니다.
    private bool StartDrag()
    {
        if (_textBox is not null) _input.Text = _textBox.Text;
        if (!_state.Begin(_input.Value, _input.Minimum, _input.Maximum, _input.SmallChange, _pressed.X, _pressed.Y)) return false;
        _capturing = true;
        try
        {
            _textBox?.ReleasePointerCaptures();
            return _pointer is not null && _input.CapturePointer(_pointer);
        }
        finally { _capturing = false; }
    }

    // 드래그는 마지막 값을 유지하며 종료하고 일반 클릭은 기존 텍스트 입력기에 맡깁니다.
    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_pointer?.PointerId != e.Pointer.PointerId) return;
        if (_state.IsDragging) e.Handled = true;
        Stop();
    }

    // 시스템 입력 취소에서는 마지막 유효값을 유지하고 포인터 상태를 정리합니다.
    private void OnCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (_pointer?.PointerId == e.Pointer.PointerId) Stop();
    }

    // 내부 텍스트 상자에서 캡처를 옮기는 순간을 제외하고 캡처 상실 시 조절을 종료합니다.
    private void OnCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_capturing && _pointer?.PointerId == e.Pointer.PointerId) Stop();
    }

    // Esc는 이번 드래그 시작값만 복원하고 텍스트 상자나 편집창의 취소로 전달하지 않습니다.
    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || !_state.IsDragging) return;
        var value = _state.InitialValue;
        Stop();
        _input.Value = Math.Clamp(value, _input.Minimum, _input.Maximum);
        e.Handled = true;
    }

    // 도구 전환이나 창 닫기로 입력칸이 제거되면 남은 캡처를 해제합니다.
    private void OnUnloaded(object sender, RoutedEventArgs e) => Stop();

    // 적용 중 비활성화된 입력칸은 이전 드래그를 계속 처리하지 않습니다.
    private void OnEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!_input.IsEnabled) Stop();
    }

    // 캡처 해제 이벤트가 다시 들어와도 같은 상태를 중복 처리하지 않도록 먼저 초기화합니다.
    private void Stop()
    {
        var pointer = _pointer;
        _pointer = null;
        _textBox = null;
        _coordinateRoot = null;
        _state.Reset();
        if (pointer is not null) _input.ReleasePointerCapture(pointer);
    }
}
