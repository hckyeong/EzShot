using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace EzShot.App.Views;

public sealed partial class VideoEditorWindow
{
    // RAM 입력 취소를 우선하고 버튼이나 목록이 키를 소비하기 전에 편집 단축키를 처리합니다.
    private void EditorRoot_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled) return;
        var modifiers = VirtualKeyModifiers.None;
        if (IsModifierDown(VirtualKey.Control)) modifiers |= VirtualKeyModifiers.Control;
        if (IsModifierDown(VirtualKey.Shift)) modifiers |= VirtualKeyModifiers.Shift;
        if (IsModifierDown(VirtualKey.Menu)) modifiers |= VirtualKeyModifiers.Menu;
        if (IsModifierDown(VirtualKey.LeftWindows) || IsModifierDown(VirtualKey.RightWindows)) modifiers |= VirtualKeyModifiers.Windows;
        var focused = FocusManager.GetFocusedElement(EditorRoot.XamlRoot) as DependencyObject ?? e.OriginalSource as DependencyObject;
        if (e.Key == VirtualKey.Escape && IsInside(focused, MemoryBudgetInput))
        { CancelMemoryBudgetInput(); e.Handled = true; return; }
        e.Handled = TryExecuteVideoShortcut(e.Key, modifiers, focused, e.KeyStatus.WasKeyDown);
    }

    // 목록과 캔버스의 선택 범위를 구분하고 입력칸·제스처 및 키 반복을 보호합니다.
    private bool TryExecuteVideoShortcut(VirtualKey key, VirtualKeyModifiers modifiers, DependencyObject? focused, bool isRepeat)
    {
        if (_dialogOpen || _closed || IsVideoShortcutInput(focused)) return false;
        if (key == VirtualKey.Escape && Timeline.IsInteracting) { Timeline.CancelInteraction(); return true; }
        if (key == VirtualKey.Escape && _effectEyedropper is not null) { CancelEffectEyedropper(); return true; }
        if (key == VirtualKey.Escape && (_effectGesture is not null || _effectTool is not null))
        { SelectEffectTool(null); return true; }
        if (key == VirtualKey.Escape && (_placementGesture is not null || _marqueeStart is not null || _panStart is not null))
        { CancelPlacementInteraction(); return true; }
        if (key == VirtualKey.Escape && _cropMode) { SetCropMode(false); return true; }
        if (key == VirtualKey.A && modifiers == VirtualKeyModifiers.Control)
        {
            if (IsInside(focused, VideoList))
            {
                if (_ready && !_closing && !_workspaceBusy && _draggedAsset is null) VideoList.SelectAll();
                return true;
            }
            if (Timeline.IsInteracting || _effectGesture is not null || _placementGesture is not null || _marqueeStart is not null || _panStart is not null || _placementReleasePending)
                return true;
            return _ready && !_workspaceBusy && (SelectAllTimelineItems(focused) || SelectAllPlacements(focused));
        }
        if (key == VirtualKey.Delete && modifiers == VirtualKeyModifiers.None && isRepeat) return true;
        var action = (key, modifiers) switch
        {
            (VirtualKey.Delete, VirtualKeyModifiers.None) when IsInside(focused, VideoList) => "delete-source",
            (VirtualKey.Space, VirtualKeyModifiers.None) => "play",
            (VirtualKey.C, VirtualKeyModifiers.None) => "razor",
            (VirtualKey.V, VirtualKeyModifiers.None) => "select",
            (VirtualKey.C, VirtualKeyModifiers.Control) when !IsInside(focused, VideoList) => "copy",
            (VirtualKey.X, VirtualKeyModifiers.Control) when !IsInside(focused, VideoList) => "cut",
            (VirtualKey.V, VirtualKeyModifiers.Control) when !IsInside(focused, VideoList) => "paste",
            (VirtualKey.K, VirtualKeyModifiers.Control) => "split",
            (VirtualKey.Z, VirtualKeyModifiers.Control) => "undo",
            (VirtualKey.Z, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift) => "redo",
            _ => null
        };
        if (action is null) return false;
        if (!_ready || _closing || _workspaceBusy || Timeline.IsInteracting || _placementGesture is not null || _effectGesture is not null ||
            _panStart is not null || _placementReleasePending) return true;
        if (isRepeat && action is not ("undo" or "redo")) return true;
        switch (action)
        {
            case "copy": case "cut": case "paste": _ = ExecuteTimelineClipboardAsync(action); break;
            case "delete-source": _ = DeleteSelectedAssetAsync(); break;
            case "play": Play_Click(this, new()); break;
            case "razor": SetRazor(true); break;
            case "select": SetRazor(false); break;
            case "split": Split_Click(this, new()); break;
            case "undo": Undo_Click(this, new()); break;
            case "redo": Redo_Click(this, new()); break;
        }
        return true;
    }

    // 입력 컨트롤의 내부 요소나 메뉴에 포커스가 있어도 자체 키 입력을 우선합니다.
    private static bool IsVideoShortcutInput(DependencyObject? element)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is TextBox or NumberBox or PasswordBox or RichEditBox or AutoSuggestBox or ComboBox or MenuFlyoutPresenter or MenuFlyoutItemBase)
                return true;
        }
        return false;
    }
}
