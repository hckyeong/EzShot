using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using SkiaSharp;
using Windows.System;

namespace EzShot.App.Views;

public sealed partial class ImageEditorWindow
{
    private SKPoint _modifierMoveOrigin;

    // 현재 Windows 보조키 상태를 읽어 활성 편집 세션에 전달합니다.
    private void SyncDrawingModifiers()
    {
        _session?.SetInputModifiers((GetAsyncKeyState(0x10) & KeyStatePressed) != 0, (GetAsyncKeyState(0x12) & KeyStatePressed) != 0);
    }

    // 마우스가 멈춰 있어도 보조키가 바뀌면 픽셀·도형 미리보기를 다시 계산합니다.
    private void EditorModifierKeyChanged(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Shift or VirtualKey.Menu or VirtualKey.LeftShift or VirtualKey.RightShift or VirtualKey.LeftMenu or VirtualKey.RightMenu)) return;
        SyncDrawingModifiers();
        if (_pixelSelecting || _pixelTransformDragging) { UpdatePixelPointer(_pixelPointerPoint); e.Handled = true; }
        if (_pointerActive) { _session?.PointerMoved(_lastPointerPoint); e.Handled = true; }
        if (_dropActive) { UpdateImageDrop(_dropViewportPoint); e.Handled = true; }
    }

    // 창이 비활성화되면 진행 중인 픽셀·객체 드래그와 보조키 상태를 정리합니다.
    private void EditorModifierActivationChanged(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState != WindowActivationState.Deactivated) return;
        if (_pixelSelecting || _pixelTransformDragging || _pointerActive || _dropActive) CancelPointerInteraction();
        _session?.SetInputModifiers(false, false);
    }
}
